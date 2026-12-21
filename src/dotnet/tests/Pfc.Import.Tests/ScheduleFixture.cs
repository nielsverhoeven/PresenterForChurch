// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace Pfc.Import.Tests;

/// <summary>A text box on a fixture slide.</summary>
internal sealed record FixtureText(string Text, int Style, bool Hidden = false);

/// <summary>An image on a fixture slide; the bytes go into the archive's media folder.</summary>
internal sealed record FixtureImage(string FileName, byte[] Bytes, double Width = 1, double Height = 1);

/// <summary>One fixture slide.</summary>
internal sealed record FixtureSlide(FixtureText[] Texts, FixtureImage[]? Images = null);

/// <summary>One fixture schedule item (a presentation of the legacy layout database).</summary>
internal sealed record FixtureItem(int Type, string Title, FixtureSlide[] Slides, string? Uid = null, int GroupLevel = 0);

/// <summary>
/// Builds synthetic legacy schedule files: a zip archive with <c>main.db</c> (presentation, slide, element, property and
/// resource tables, only the columns the importer reads plus a few more) and a <c>media\</c> folder written with backslashes,
/// as the legacy system does. No real content.
/// </summary>
internal static class ScheduleFixture
{
    public static string Create(string path, params FixtureItem[] items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string db = path + ".main.db";
        var media = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            c.Open();
            c.CreateCollation("UTF8_U_CI", (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
            Exec(c, """
                CREATE TABLE info(rowid integer PRIMARY KEY, version text, version_min text);
                INSERT INTO info(version, version_min) VALUES('7.0.0.0', '6.0.0.0');
                CREATE TABLE presentation(rowid integer PRIMARY KEY AUTOINCREMENT, presentation_uid text, presentation_type int8, group_level integer,
                  order_index integer, title text COLLATE UTF8_U_CI, author text COLLATE UTF8_U_CI);
                CREATE TABLE slide(rowid integer PRIMARY KEY AUTOINCREMENT, presentation_id integer NOT NULL, title text, order_index integer, theme_id integer);
                CREATE TABLE element(rowid integer PRIMARY KEY, slide_id integer, element_type int8, element_style_type int8, order_index integer,
                  x double, y double, width double, height double, background_resource_id integer, foreground_resource_id integer, shape_resource_id integer);
                CREATE TABLE element_property_group(rowid integer PRIMARY KEY, link_id integer, group_name text);
                CREATE TABLE element_property(rowid integer PRIMARY KEY, group_id integer, value_type byte, "key" text, value text);
                CREATE TABLE resource(rowid integer PRIMARY KEY, resource_hash integer, resource_uid text, resource_type int8, title text COLLATE UTF8_U_CI);
                CREATE TABLE resource_text(rowid integer PRIMARY KEY, resource_id integer, rtf rtf);
                CREATE TABLE resource_image(rowid integer PRIMARY KEY, resource_id integer, file_id integer, original_filename text, width integer, height integer);
                CREATE TABLE file(rowid integer PRIMARY KEY, file_hash text, filename text, shared_filename text);
                """);

            // A theme and the schedule defaults sit at higher group levels, as in real schedules.
            var all = new List<FixtureItem>
            {
                new(13, "Theme placeholder", [new FixtureSlide([new FixtureText("theme sample text", 4)])], GroupLevel: 1),
                new(11, "Defaults placeholder", [new FixtureSlide([new FixtureText("default sample text", 3)])], GroupLevel: 2),
            };
            all.AddRange(items);
            int order = 0;
            foreach (FixtureItem item in all)
            {
                long pid = Insert(c, "INSERT INTO presentation(presentation_uid, presentation_type, group_level, order_index, title) VALUES($u, $t, $g, $o, $ti)",
                    ("$u", item.Uid ?? "{P-" + Guid.NewGuid().ToString("N") + "}"), ("$t", item.Type), ("$g", item.GroupLevel), ("$o", item.GroupLevel == 0 ? order++ : 0), ("$ti", item.Title));
                int slideOrder = 0;
                foreach (FixtureSlide slide in item.Slides)
                {
                    long sid = Insert(c, "INSERT INTO slide(presentation_id, order_index) VALUES($p, $o)", ("$p", pid), ("$o", slideOrder++));
                    int layer = 0;
                    // Every real slide has a background element (type 0) and a slide-level element (type 5) without content.
                    Insert(c, "INSERT INTO element(slide_id, element_type, element_style_type, order_index, x, y, width, height) VALUES($s, 0, 0, $o, 0, 0, 1, 1)", ("$s", sid), ("$o", layer++));
                    Insert(c, "INSERT INTO element(slide_id, element_type, element_style_type, order_index, x, y, width, height) VALUES($s, 5, 0, $o, 0, 0, 1, 1)", ("$s", sid), ("$o", layer++));
                    foreach (FixtureImage img in slide.Images ?? [])
                    {
                        long fid = Insert(c, "INSERT INTO file(file_hash, filename) VALUES('h', $f)", ("$f", img.FileName));
                        long rid = Insert(c, "INSERT INTO resource(resource_type) VALUES(2)");
                        Insert(c, "INSERT INTO resource_image(resource_id, file_id, width, height) VALUES($r, $f, 1920, 1080)", ("$r", rid), ("$f", fid));
                        Insert(c, "INSERT INTO element(slide_id, element_type, element_style_type, order_index, x, y, width, height, foreground_resource_id) VALUES($s, 2, 0, $o, 0, 0, $w, $h, $r)",
                            ("$s", sid), ("$o", layer++), ("$w", img.Width), ("$h", img.Height), ("$r", rid));
                        media[img.FileName] = img.Bytes;
                    }

                    foreach (FixtureText text in slide.Texts)
                    {
                        long rid = Insert(c, "INSERT INTO resource(resource_type) VALUES(6)");
                        Insert(c, "INSERT INTO resource_text(resource_id, rtf) VALUES($r, $t)", ("$r", rid), ("$t", Rtf.Make(text.Text.Split('\n'))));
                        long eid = Insert(c, "INSERT INTO element(slide_id, element_type, element_style_type, order_index, x, y, width, height, foreground_resource_id) VALUES($s, 6, $st, $o, 0, 0, 1, 1, $r)",
                            ("$s", sid), ("$st", text.Style), ("$o", layer++), ("$r", rid));
                        long gid = Insert(c, "INSERT INTO element_property_group(link_id, group_name) VALUES($e, 'Element')", ("$e", eid));
                        Insert(c, "INSERT INTO element_property(group_id, value_type, \"key\", value) VALUES($g, 5, '@changed', '1')", ("$g", gid));
                        if (text.Hidden)
                        {
                            Insert(c, "INSERT INTO element_property(group_id, value_type, \"key\", value) VALUES($g, 5, 'Hidden', '1')", ("$g", gid));
                        }
                    }
                }
            }
        }

        SqliteConnection.ClearAllPools();
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(db, "main.db");
            zip.CreateEntry("media\\");
            foreach ((string name, byte[] bytes) in media)
            {
                using Stream s = zip.CreateEntry("media\\" + name).Open();
                s.Write(bytes);
            }
        }

        File.Delete(db);
        return path;
    }

    private static long Insert(SqliteConnection c, string sql, params (string Name, object Value)[] args)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = sql + "; SELECT last_insert_rowid();";
        foreach ((string n, object v) in args)
        {
            cmd.Parameters.AddWithValue(n, v);
        }

        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
