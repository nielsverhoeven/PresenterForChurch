// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Pfc.Desktop.Controls;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Desktop.Views.Slides;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>
/// Work package UX3 of <c>design/07-ui-refresh.md</c>: the slide tiles with their section bar, the three views, the title
/// strip and the arrangement bar. Each acceptance criterion of the package has its test here.
/// </summary>
public class SlidesViewTests(ITestOutputHelper output)
{
    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new Xunit.Sdk.XunitException($"No {typeof(T).Name} named {name}");

    private static Rect BoundsIn(Visual control, Visual root) =>
        new(control.TranslatePoint(default, root) ?? throw new Xunit.Sdk.XunitException("Not in the same tree"), control.Bounds.Size);

    private static SlideThumbnail[] Thumbnails(MainWindow window) => [.. window.Slides.GetVisualDescendants().OfType<SlideThumbnail>()];

    /// <summary>The pixels of a frame as (red, green, blue), row by row.</summary>
    private static (byte R, byte G, byte B)[,] Pixels(WriteableBitmap frame)
    {
        using ILockedFramebuffer fb = frame.Lock();
        var pixels = new (byte, byte, byte)[fb.Size.Height, fb.Size.Width];
        byte[] row = new byte[fb.Size.Width * 4];
        bool bgra = fb.Format == PixelFormat.Bgra8888;
        for (int y = 0; y < fb.Size.Height; y++)
        {
            Marshal.Copy(fb.Address + (y * fb.RowBytes), row, 0, row.Length);
            for (int x = 0; x < fb.Size.Width; x++)
            {
                byte a = row[x * 4], g = row[(x * 4) + 1], c = row[(x * 4) + 2];
                pixels[y, x] = bgra ? (c, g, a) : (a, g, c);
            }
        }

        return pixels;
    }

    private static double Grey((byte R, byte G, byte B) p) => (0.299 * p.R) + (0.587 * p.G) + (0.114 * p.B);

    private static double Contrast(double greyA, double greyB)
    {
        static double Lum(double g)
        {
            double x = g / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        double a = Lum(greyA), b = Lum(greyB);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void SaveGrey((byte R, byte G, byte B)[,] pixels, string name)
    {
        if (Shots.ShotsDir() is not { } dir)
        {
            return;
        }

        int height = pixels.GetLength(0), width = pixels.GetLength(1);
        using var grey = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (ILockedFramebuffer fb = grey.Lock())
        {
            byte[] row = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    byte g = (byte)Math.Round(Grey(pixels[y, x]));
                    row[x * 4] = row[(x * 4) + 1] = row[(x * 4) + 2] = g;
                    row[(x * 4) + 3] = 255;
                }

                Marshal.Copy(row, 0, fb.Address + (y * fb.RowBytes), row.Length);
            }
        }

        grey.Save(Path.Join(dir, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static async Task<string> AddTextItemAsync(TestEnv env, int slides)
    {
        var item = new TextSlidesItem("Many slides", [.. Enumerable.Range(1, slides).Select(i => "Invented slide " + i + "\nsecond line")]);
        await env.Main.Workspace.AddItemAsync(item);
        env.Show.Execute(new ItemSelect(item.Id), CommandOrigin.Operator);
        await TestEnv.WaitForAsync(() =>
        {
            Shots.Settle();
            return env.Main.Grid.Tiles.Count == slides;
        });
        return item.Id;
    }

    // ------------------------------------------------------------------ accept: live recognisable without colour

    /// <summary>Accept: the live slide is recognisable in a greyscale screenshot (a ring and the word, never colour alone).</summary>
    [AvaloniaTheory]
    [InlineData(SlideViews.Grid)]
    [InlineData(SlideViews.Text)]
    [InlineData(SlideViews.List)]
    public async Task The_live_slide_is_recognisable_in_a_greyscale_screenshot(string view)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.SlideView = view;
            Shots.Settle();
            // Slide 2 (chorus) is live; slide 4 is the same chorus, not live: only the live marks differ.
            Assert.True(env.Main.Grid.Tiles[1].IsLive);
            (byte R, byte G, byte B)[,] pixels = Pixels(Shots.Shot(window, "slides-live-" + view + "-en"));
            SaveGrey(pixels, "slides-live-" + view + "-grey-en");

            Control[] rows = [.. window.Slides.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is SlideTileViewModel)];
            Assert.Equal(6, rows.Length);
            Rect live = BoundsIn(rows[1], window), other = BoundsIn(rows[3], window);
            double background = Grey(pixels[(int)live.Y - 3, (int)live.X + 20]);

            // The ring: on the top edge, three quarters along. In grey it stands 3:1 off the work area; the other slide has no ring.
            double ring = Grey(pixels[(int)live.Y + 1, (int)(live.X + (live.Width * 0.75))]);
            double noRing = Grey(pixels[(int)other.Y + 1, (int)(other.X + (other.Width * 0.75))]);
            Assert.True(Contrast(ring, background) >= 3, $"ring {ring:F0} on {background:F0}");
            Assert.True(Contrast(noRing, background) < 1.5, $"no ring {noRing:F0} on {background:F0}");

            // The word LIVE on its white plate: many near-white pixels where the other tile has none.
            int Plate(Rect r)
            {
                int count = 0;
                for (int y = (int)r.Y + 3; y < (int)r.Bottom - 3; y++)
                {
                    for (int x = (int)r.Right - 60; x < (int)r.Right - 3; x++)
                    {
                        if (Grey(pixels[y, x]) > 245)
                        {
                            count++;
                        }
                    }
                }

                return count;
            }

            output.WriteLine($"{view}: ring contrast {Contrast(ring, background):F1}:1, plate pixels live {Plate(live)}, other {Plate(other)}");
            Assert.True(Plate(live) >= 150, "plate pixels on the live slide: " + Plate(live));
            Assert.True(Plate(other) <= 60, "plate pixels on another slide: " + Plate(other));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Next_and_preview_have_their_own_outline_and_word()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.PreviewMode = true;
            string song = env.Show.State.Service!.Items[1].ItemId;
            env.Main.Grid.Tiles[4].ActivateCommand.Execute(null);
            Shots.Settle();
            SlideTileViewModel[] tiles = [.. env.Main.Grid.Tiles];
            Assert.True(tiles[1].IsLive && tiles[2].IsNext && tiles[4].IsPreview);
            Assert.Equal(song, env.Show.State.Preview!.ItemId);
            SlideThumbnail[] thumbs = Thumbnails(window);
            Assert.Equal("Next", thumbs[2].NextText);
            Assert.Equal("Preview", thumbs[4].PreviewText);
            (byte R, byte G, byte B)[,] pixels = Pixels(Shots.Shot(window, "slides-next-preview-en"));
            Rect preview = BoundsIn(thumbs[4], window);
            (byte r, byte g, byte b) = pixels[(int)(preview.Y + (preview.Height / 2)), (int)preview.X + 1];
            // Amber, the colour of the preview: red and green high, blue low.
            Assert.True(r > 200 && g > 120 && b < 110, $"preview ring is {r},{g},{b}");
            window.Close();
        }
    }

    // ------------------------------------------------------------------ accept: the live slide scrolls into view

    /// <summary>Accept: the live slide scrolls into view when a phone pages on.</summary>
    [AvaloniaTheory]
    [InlineData(SlideViews.Grid)]
    [InlineData(SlideViews.Text)]
    [InlineData(SlideViews.List)]
    public async Task The_live_slide_scrolls_into_view_when_a_phone_pages_on(string view)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", Shots.Narrow.Width, Shots.Narrow.Height);
        await using (env)
        {
            env.Prefs.SlideView = view;
            string item = await AddTextItemAsync(env, 60);
            ScrollViewer scroll = Named<ScrollViewer>(window.Slides, "SlideScroll");
            ItemsControl items = Named<ItemsControl>(window.Slides, "SlideItems");
            env.Show.Execute(new SlideGoto(item, 0), CommandOrigin.Remote("phone"));
            Shots.Settle();

            bool InSight(int index)
            {
                Rect r = BoundsIn(items.ContainerFromIndex(index)!, scroll);
                return r.Y >= -1 && r.Y + Math.Min(r.Height, 40) <= scroll.Bounds.Height + 1;
            }

            Assert.True(InSight(0));
            Assert.False(InSight(55));
            env.Show.Execute(new SlideGoto(item, 54), CommandOrigin.Remote("phone"));
            Shots.Settle();
            env.Show.Execute(new SlideNext(), CommandOrigin.Remote("phone"));
            Shots.Settle();
            Assert.True(env.Main.Grid.Tiles[55].IsLive);
            Assert.True(InSight(55), "The live slide is not in sight in the " + view + " view");
            Assert.False(InSight(0));

            // While the live slide stays where it is, the operator can scroll away to look ahead: nothing pulls the view back.
            scroll.Offset = default;
            Shots.Settle();
            env.Show.Execute(new OutputBlank(true), CommandOrigin.Operator);
            Shots.Settle();
            Assert.True(InSight(0));
            window.Close();
        }
    }

    // ------------------------------------------------------------------ accept: section colours from the preferences

    /// <summary>Accept: section colours come from the preferences (tiles, text rows and chips), with readable text on a light colour.</summary>
    [AvaloniaFact]
    public async Task Section_colours_come_from_the_preferences()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            SlideThumbnail[] thumbs = Thumbnails(window);
            Assert.Equal(SectionColorKind.Verse, thumbs[0].Section);
            Assert.Equal(SectionColorKind.Chorus, thumbs[3].Section);
            Assert.Equal(SectionColorKind.Bridge, thumbs[4].Section);

            (byte, byte, byte) Bar(WriteableBitmap frame, int tile)
            {
                Rect r = BoundsIn(thumbs[tile], window);
                // Just left of the short label, above the baseline of the text: only the fill.
                return Pixels(frame)[(int)r.Bottom - 3, (int)(r.X + (r.Width * 0.6))];
            }

            Color chorus = Tokens.Color("SectionChorus"), verse = Tokens.Color("SectionVerse");
            WriteableBitmap before = Shots.Shot(window, "slides-colours-default-en");
            Assert.Equal((chorus.R, chorus.G, chorus.B), Bar(before, 3));
            Assert.Equal((verse.R, verse.G, verse.B), Bar(before, 0));

            env.Prefs.SectionColorOverrides = SectionColors.WithOverride(string.Empty, SectionColorKind.Chorus, "#F2D74A");
            Shots.Settle();
            WriteableBitmap after = Shots.Shot(window, "slides-colours-own-en");
            Assert.Equal(((byte)0xF2, (byte)0xD7, (byte)0x4A), Bar(after, 3));
            Assert.Equal((verse.R, verse.G, verse.B), Bar(after, 0));

            // The chips of the arrangement bar follow, and white text gives way to dark text on the light colour.
            ListBox sequence = Named<ListBox>(window.Slides, "SequenceList");
            Border[] chips = [.. sequence.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("chip"))];
            Assert.Equal(6, chips.Length);
            Assert.Equal(Color.Parse("#F2D74A"), ((ISolidColorBrush)chips[1].Background!).Color);
            Assert.Equal(verse, ((ISolidColorBrush)chips[0].Background!).Color);
            Assert.Equal(Tokens.Color("Ink"), ((ISolidColorBrush)chips[1].GetVisualDescendants().OfType<TextBlock>().Single().Foreground!).Color);
            Assert.Equal(Tokens.Color("TextOnColor"), ((ISolidColorBrush)chips[0].GetVisualDescendants().OfType<TextBlock>().Single().Foreground!).Color);
            Assert.Same(Tokens.Brush("TextOnColor"), SectionBrushes.TextOn(SectionColorKind.Verse, "Verse=#101060"));
            window.Close();
        }
    }

    // ------------------------------------------------------------------ accept: 200 slides without a visible delay

    /// <summary>Accept: 200 slides render without a visible delay. The limit is wide for a build server; the measured time is printed.</summary>
    [AvaloniaTheory]
    [InlineData(SlideViews.Grid)]
    [InlineData(SlideViews.Text)]
    [InlineData(SlideViews.List)]
    public async Task Two_hundred_slides_render_without_a_visible_delay(string view)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            env.Prefs.SlideView = view;
            var small = new TextSlidesItem("One slide", ["Invented slide"]);
            var item = new TextSlidesItem("Many slides", [.. Enumerable.Range(1, 200).Select(i => "Invented slide " + i + "\nsecond line of the slide")]);
            await env.Main.Workspace.AddItemAsync(small);
            await env.Main.Workspace.AddItemAsync(item);
            Shots.Settle();

            // Best of three: selecting the item builds the 200 tiles, lays them out and draws the frame.
            double best = double.MaxValue;
            for (int run = 0; run < 3; run++)
            {
                env.Show.Execute(new ItemSelect(small.Id), CommandOrigin.Operator);
                Shots.Settle();
                Assert.Single(env.Main.Grid.Tiles);
                var watch = Stopwatch.StartNew();
                env.Show.Execute(new ItemSelect(item.Id), CommandOrigin.Operator);
                Shots.Settle();
                Assert.NotNull(window.CaptureRenderedFrame());
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                Assert.Equal(200, env.Main.Grid.Tiles.Count);
            }

            // Paging on with 200 slides in the item: the work on the UI thread (state of every tile, scrolling, layout), without
            // the drawing of the frame, which in this test is done in software for the whole window whatever the number of slides.
            var times = new List<double>();
            for (int i = 0; i < 40; i++)
            {
                var page = Stopwatch.StartNew();
                env.Show.Execute(new SlideGoto(item.Id, i * 5), CommandOrigin.Remote("phone"));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                times.Add(page.Elapsed.TotalMilliseconds);
                Shots.Settle();
                Assert.True(env.Main.Grid.Tiles[i * 5].IsLive);
            }

            times.Sort();
            double p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
            output.WriteLine($"{view}: 200 slides built and drawn in {best:F0} ms; paging p95 {p95:F1} ms, median {times[times.Count / 2]:F1} ms");
            Assert.True(best < 1000, $"200 slides took {best:F0} ms in the {view} view");
            Assert.True(p95 <= 50, $"paging took {p95:F1} ms (p95) in the {view} view");
            window.Close();
        }
    }

    // ------------------------------------------------------------------ accept: the arrangement leaves the live slide alone

    /// <summary>Accept: changing the arrangement (pick, add, drag, remove, save) leaves the live slide alone.</summary>
    [AvaloniaFact]
    public async Task Changing_the_arrangement_leaves_the_live_slide_alone()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            string song = env.Show.State.Service!.Items[1].ItemId;
            SlideRef before = env.Show.State.Live!;
            Assert.Equal("R", before.Label);

            async Task<ArrangementEditorViewModel> EditorAsync(Func<ArrangementEditorViewModel, bool> ready)
            {
                await TestEnv.WaitForAsync(() =>
                {
                    Shots.Settle();
                    return env.Main.Grid.Arrangement is { } a && ready(a);
                });
                return env.Main.Grid.Arrangement!;
            }

            void StillLive()
            {
                SlideRef now = env.Show.State.Live!;
                Assert.Equal(before.ItemId, now.ItemId);
                Assert.Equal(before.Label, now.Label);
                Assert.Equal(before.Text, now.Text);
                Assert.False(env.Show.State.Blank);
            }

            // Pick the natural order: four slides instead of six.
            ArrangementEditorViewModel editor = await EditorAsync(a => a.SelectedArrangement == "Standard");
            editor.SelectArrangementCommand.Execute(ArrangementEditorViewModel.NaturalOrder);
            editor = await EditorAsync(a => a.SelectedArrangement == ArrangementEditorViewModel.NaturalOrder && env.Main.Grid.Tiles.Count == 4);
            Assert.Equal("V1 R V2 B", editor.SequenceText);
            Assert.False(editor.IsModified);
            StillLive();

            // Add, drag the first chip behind the second with the mouse, remove the last: nothing is live-relevant until it is saved.
            editor.AddSectionCommand.Execute("R");
            Shots.Settle();
            ListBox sequence = Named<ListBox>(window.Slides, "SequenceList");
            Rect first = BoundsIn(sequence.ContainerFromIndex(0)!, window), second = BoundsIn(sequence.ContainerFromIndex(1)!, window);
            window.MouseDown(first.Center, MouseButton.Left);
            window.MouseMove(first.Center + new Vector(10, 0));
            Shots.Settle();
            Assert.True(Named<Border>(window.Slides, "DropMark").IsVisible);
            window.MouseMove(new Point(second.Right - 3, second.Center.Y));
            window.MouseUp(new Point(second.Right - 3, second.Center.Y), MouseButton.Left);
            Shots.Settle();
            Assert.False(Named<Border>(window.Slides, "DropMark").IsVisible);
            Assert.Equal("R V1 V2 B R", editor.SequenceText);
            Assert.Equal(1, editor.SelectedIndex);
            editor.SelectedIndex = 4;
            editor.RemoveEntryCommand.Execute(null);
            Assert.Equal("R V1 V2 B", editor.SequenceText);
            Assert.True(editor.IsModified);
            Assert.Equal(4, env.Main.Grid.Tiles.Count);
            StillLive();

            // Save under a name: the item uses it, the slides follow, the live slide stays.
            editor.NewName = "Chorus first";
            await editor.SaveCommand.ExecuteAsync(null);
            editor = await EditorAsync(a => a.SelectedArrangement == "Chorus first");
            Assert.False(editor.IsModified);
            Assert.Equal(["R", "V1", "V2", "B"], env.Main.Grid.Tiles.Select(t => t.Label));
            Assert.Equal("Chorus first", env.Main.Workspace.Current!.Items.OfType<SongItem>().First(i => i.Id == song).Arrangement);
            Assert.Contains((await env.Db.Songs.GetAsync(env.Song1))!.Arrangements, a => a.Name == "Chorus first" && a.SectionLabels.SequenceEqual(["R", "V1", "V2", "B"]));
            StillLive();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_arrangement_can_be_changed_with_the_keyboard_and_the_chip_menu()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            ArrangementEditorViewModel editor = env.Main.Grid.Arrangement!;
            ListBox sequence = Named<ListBox>(window.Slides, "SequenceList");
            SlideRef before = env.Show.State.Live!;

            void Press(Key key, KeyModifiers modifiers) =>
                sequence.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = sequence });

            Assert.Equal("V1 R V2 R B R", editor.SequenceText);
            Assert.False(editor.RemoveEntryCommand.CanExecute(null));
            Press(Key.Right, KeyModifiers.Control);
            Press(Key.Right, KeyModifiers.Control);
            Assert.Equal(1, editor.SelectedIndex);
            Press(Key.Left, KeyModifiers.Alt);
            Assert.Equal("R V1 V2 R B R", editor.SequenceText);
            Assert.Equal(0, editor.SelectedIndex);
            Assert.False(editor.MoveLeftCommand.CanExecute(null));
            Press(Key.Delete, KeyModifiers.None);
            Assert.Equal("V1 V2 R B R", editor.SequenceText);
            Assert.True(editor.IsModified);

            // The menu of a chip offers the same three commands.
            MenuItem[] menu = [.. sequence.ContextMenu!.Items.OfType<MenuItem>()];
            Assert.Equal(3, menu.Length);
            sequence.ContextMenu.Open(sequence);
            Shots.Settle();
            Assert.Same(editor.MoveLeftCommand, menu[0].Command);
            Assert.Same(editor.MoveRightCommand, menu[1].Command);
            Assert.Same(editor.RemoveEntryCommand, menu[2].Command);
            sequence.ContextMenu.Close();

            // The plain arrows keep paging the slides while the chips have the focus.
            sequence.Focus();
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = window });
            Shots.Settle();
            Assert.NotEqual(before.Index, env.Show.State.Live!.Index);

            // Undo the changes: back to the arrangement that is in use.
            editor.RevertCommand.Execute(null);
            Assert.Equal("V1 R V2 R B R", editor.SequenceText);
            Assert.False(editor.IsModified);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_menus_of_the_arrangement_bar_list_the_arrangements_and_the_sections()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            ArrangementEditorViewModel editor = env.Main.Grid.Arrangement!;
            Button picker = Named<Button>(window.Slides, "ArrangementPicker");
            var pickerMenu = (MenuFlyout)picker.Flyout!;
            pickerMenu.ShowAt(picker);
            Shots.Settle();
            MenuItem[] items = [.. pickerMenu.Items.OfType<MenuItem>()];
            Assert.Equal([ArrangementEditorViewModel.NaturalOrder, "Standard", "Save as…"], items.Select(i => ((TextBlock)i.Header!).Text));
            Assert.True(items[1].IsChecked);
            Assert.False(items[0].IsChecked);
            Assert.Same(editor.SelectArrangementCommand, items[0].Command);
            pickerMenu.Hide();

            Button add = Named<Button>(window.Slides, "AddButton");
            var addMenu = (MenuFlyout)add.Flyout!;
            addMenu.ShowAt(add);
            Shots.Settle();
            MenuItem[] sections = [.. addMenu.Items.OfType<MenuItem>()];
            Assert.Equal(["Verse 1  (V1)", "Chorus  (R)", "Verse 2  (V2)", "Bridge  (B)"], sections.Select(i => ((TextBlock)i.Header!).Text));
            sections[3].Command!.Execute(sections[3].CommandParameter);
            addMenu.Hide();
            Assert.Equal("V1 R V2 R B R B", editor.SequenceText);
            Assert.True(editor.IsModified);

            // A changed order offers to undo the changes, and the Save button turns into the primary button.
            pickerMenu.ShowAt(picker);
            Shots.Settle();
            Assert.Contains(pickerMenu.Items.OfType<MenuItem>(), i => ReferenceEquals(i.Command, editor.RevertCommand));
            pickerMenu.Hide();
            Shots.Settle();
            Assert.Contains("primary", Named<Button>(window.Slides, "SaveButton").Classes);
            Shots.Shot(window, "slides-arrangement-changed-en");
            window.Close();
        }
    }

    /// <summary>The leftover of the foundation: the Save button of the arrangement bar was cut off below about 900 px.</summary>
    [AvaloniaTheory]
    [InlineData(760, "en")]
    [InlineData(760, "de")]
    [InlineData(900, "nl")]
    [InlineData(900, "fr")]
    [InlineData(1000, "de")]
    [InlineData(1179, "fr")]
    [InlineData(1180, "de")]
    [InlineData(1600, "en")]
    public async Task The_arrangement_bar_is_one_row_and_fits_at_every_width(int width, string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, width, 700);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            // The worst case: a long name, a long order and unsaved changes (the "not saved" mark shows).
            ArrangementEditorViewModel editor = env.Main.Grid.Arrangement!;
            for (int i = 0; i < 12; i++)
            {
                editor.AddSectionCommand.Execute(i % 2 == 0 ? "V2" : "R");
            }

            Shots.Settle();
            Shots.Shot(window, $"slides-arrangement-{width}-{language}");
            Border bar = Named<Border>(window.Slides, "ArrangementBar");
            Assert.True(bar.Bounds.Height <= 40, "The arrangement bar is " + bar.Bounds.Height + " px high");
            foreach (string name in new[] { "ArrangementPicker", "AddButton", "SaveButton" })
            {
                Button button = Named<Button>(window.Slides, name);
                Rect r = BoundsIn(button, window.Slides);
                Assert.True(r.X >= 0 && r.Right <= window.Slides.Bounds.Width + 0.5, $"{name} runs from {r.X} to {r.Right} in {window.Slides.Bounds.Width}");
                Assert.True(r.Width >= 24, $"{name} is {r.Width} wide");
            }

            // The title strip keeps its tools inside as well.
            Rect size = BoundsIn(Named<Slider>(window.Slides, "TileSize"), window.Slides);
            Assert.True(size.Right <= window.Slides.Bounds.Width + 0.5);
            window.Close();
        }
    }

    // ------------------------------------------------------------------ tiles, views, title strip

    [AvaloniaTheory]
    [InlineData("en", "Verse 1", "Chorus", "Bridge")]
    [InlineData("nl", "Couplet 1", "Refrein", "Brug")]
    [InlineData("de", "Strophe 1", "Refrain", "Bridge")]
    [InlineData("fr", "Couplet 1", "Refrain", "Pont")]
    public async Task A_tile_shows_number_full_section_name_and_short_label(string language, string verse, string chorus, string bridge)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            SlideThumbnail[] thumbs = Thumbnails(window);
            Assert.Equal(["1", "2", "3", "4", "5", "6"], thumbs.Select(t => t.Number));
            Assert.Equal(Loc.Get("Section.Bridge"), bridge);
            Assert.Equal([verse, chorus, Loc.Get("Section.Verse") + " 2", chorus, bridge, chorus], thumbs.Select(t => t.SectionName));
            Assert.Equal(["V1", "R", "V2", "R", "B", "R"], thumbs.Select(t => t.Label));
            Assert.All(thumbs, t => Assert.True(t.ShowBar));
            Assert.All(thumbs, t => Assert.Equal(env.Main.Grid.TileHeight, t.Bounds.Height));
            Assert.Equal(Loc.Get("Slides.Live"), thumbs[1].LiveText);
            Assert.Equal("Placeholder 12  ·  " + Loc.Format("Service.SlideCount", 6), env.Main.Grid.ItemSubtitle);
            Shots.Shot(window, "slides-" + language);

            // Other items: a Bible passage shows its reference, a text item only the number.
            env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[2].ItemId), CommandOrigin.Operator);
            Shots.Settle();
            Assert.All(env.Main.Grid.Tiles, t => Assert.Equal(t.Label, t.SectionName));
            Assert.All(env.Main.Grid.Tiles, t => Assert.Equal(string.Empty, t.ShortLabel));
            env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[0].ItemId), CommandOrigin.Operator);
            Shots.Settle();
            Assert.All(env.Main.Grid.Tiles, t => Assert.Equal(string.Empty, t.SectionName));
            Assert.Equal(SectionColorKind.Other, env.Main.Grid.Tiles[0].ColorKind);
            Assert.False(Named<Button>(window.Slides, "EditButton").IsVisible);
            Assert.False(Named<ToggleButton>(window.Slides, "ArrangementToggle").IsVisible);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_slides_can_be_shown_as_a_grid_as_text_and_as_a_list()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            ToggleButton grid = Named<ToggleButton>(window.Slides, "ViewGrid"), text = Named<ToggleButton>(window.Slides, "ViewText"), list = Named<ToggleButton>(window.Slides, "ViewList");
            Slider size = Named<Slider>(window.Slides, "TileSize");
            ItemsControl items = Named<ItemsControl>(window.Slides, "SlideItems");
            Assert.True(grid.IsChecked == true && text.IsChecked == false && list.IsChecked == false);

            // Grid: tiles side by side.
            Assert.Equal(6, Thumbnails(window).Length);
            Assert.Equal(BoundsIn(items.ContainerFromIndex(0)!, window).Y, BoundsIn(items.ContainerFromIndex(1)!, window).Y);

            // Text only: no pictures, one row per slide with its whole text, below each other.
            text.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Shots.Settle();
            Assert.Equal(SlideViews.Text, env.Prefs.SlideView);
            Assert.True(text.IsChecked == true && grid.IsChecked == false);
            Assert.Empty(Thumbnails(window));
            Assert.Equal(6, window.Slides.GetVisualDescendants().OfType<SlideStateRing>().Count());
            string[] shown = [.. items.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("slidetext")).Select(t => t.Text!)];
            Assert.Equal(env.Main.Grid.Tiles.Select(t => t.Text), shown);
            Assert.True(BoundsIn(items.ContainerFromIndex(1)!, window).Y > BoundsIn(items.ContainerFromIndex(0)!, window).Y);
            Assert.False(size.IsEnabled);
            Shots.Shot(window, "slides-text-en");

            // A click on a row puts the slide live, like a click on a tile.
            Button row = items.GetVisualDescendants().OfType<Button>().ElementAt(4);
            row.Command!.Execute(null);
            Shots.Settle();
            Assert.Equal(4, env.Show.State.Live!.Index);

            // List: a small slide with the text beside it.
            env.Main.Grid.SetSlideViewCommand.Execute(SlideViews.List);
            Shots.Settle();
            Assert.True(list.IsChecked == true && text.IsChecked == false);
            SlideThumbnail[] small = Thumbnails(window);
            Assert.Equal(6, small.Length);
            Assert.All(small, t => Assert.Equal(160, t.Bounds.Width));
            Assert.Equal(6, items.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Classes.Contains("slidetext")));
            Shots.Shot(window, "slides-list-en");

            // Back to the grid; the slider and the two commands size the tiles.
            grid.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Shots.Settle();
            Assert.Equal(SlideViews.Grid, env.Prefs.SlideView);
            Assert.True(size.IsEnabled);
            Assert.False(size.Focusable);
            Assert.Equal((UiPreferences.MinTileWidth, UiPreferences.MaxTileWidth), ((int)size.Minimum, (int)size.Maximum));
            size.Value = 333.4;
            Shots.Settle();
            Assert.Equal(333, env.Prefs.TileWidth);
            Assert.All(Thumbnails(window), t => Assert.Equal(333, t.Bounds.Width));
            env.Main.Grid.LargerSlidesCommand.Execute(null);
            Assert.Equal(333 + SlideGridViewModel.TileWidthStep, env.Prefs.TileWidth);
            env.Prefs.TileWidth = UiPreferences.MinTileWidth + 10;
            env.Main.Grid.SmallerSlidesCommand.Execute(null);
            Assert.Equal(UiPreferences.MinTileWidth, env.Prefs.TileWidth);
            Assert.False(env.Main.Grid.SmallerSlidesCommand.CanExecute(null));
            Shots.Settle();
            Assert.Equal(UiPreferences.MinTileWidth, size.Value);
            Shots.Shot(window, "slides-smallest-tiles-en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_title_strip_switches_the_arrangement_bar_and_opens_the_song()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            ToggleButton toggle = Named<ToggleButton>(window.Slides, "ArrangementToggle");
            Border bar = Named<Border>(window.Slides, "ArrangementBar");
            Assert.True(toggle.IsVisible && toggle.IsChecked == true && bar.IsEffectivelyVisible);
            toggle.IsChecked = false;
            Shots.Settle();
            Assert.False(env.Prefs.ArrangementBarVisible);
            Assert.False(bar.IsEffectivelyVisible);
            env.Main.Grid.ToggleArrangementBarCommand.Execute(null);
            Shots.Settle();
            Assert.True(toggle.IsChecked == true && bar.IsEffectivelyVisible);
            Assert.Same(env.Main.EditSelectedSongCommand, Named<Button>(window.Slides, "EditButton").Command);
            window.Close();
        }
    }

    // ------------------------------------------------------------------ slide menu

    [AvaloniaFact]
    public async Task The_slide_menu_puts_live_previews_edits_the_section_and_copies_the_text()
    {
        Loc.SetLanguage("en");
        var window = new MainWindow { Width = 1600, Height = 900 };
        await using TestEnv env = await TestEnv.CreateAsync(factory: (host, prefs, screens, picker) => new MainViewModel(host, prefs, new AvaloniaUiDispatcher(), screens, picker));
        window.DataContext = env.Main;
        window.Show();
        await Shots.BuildDemoServiceAsync(env);
        SlidesView view = window.Slides;
        ItemsControl items = Named<ItemsControl>(view, "SlideItems");
        Assert.Equal(5, items.ContextMenu!.Items.Count);
        string? copied = null;
        view.CopyTextOverride = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };

        static string Header(MenuItem item) => ((TextBlock)item.Header!).Text!;
        static void Click(MenuItem item) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        // A song slide outside preview mode: put live, edit this section, copy text.
        SlideTileViewModel bridge = env.Main.Grid.Tiles[4];
        IReadOnlyList<MenuItem> menu = view.PrepareSlideMenu(bridge);
        Assert.Equal(["Put live", "Edit this section", "Copy text"], menu.Select(Header));
        Click(menu[0]);
        Assert.Equal(4, env.Show.State.Live!.Index);
        Click(menu[2]);
        Assert.Equal("bridge line one", copied);
        Click(menu[1]);
        await TestEnv.WaitForAsync(() =>
        {
            Shots.Settle();
            return env.Screens.Shown.OfType<SongEditorViewModel>().Any();
        });
        Assert.Equal("B", env.Main.Grid.SectionToEdit);

        // Preview mode: a click previews, the menu still puts live at once, and "Put in the preview" appears.
        env.Prefs.PreviewMode = true;
        menu = view.PrepareSlideMenu(env.Main.Grid.Tiles[0]);
        Assert.Equal(["Put live", "Put in the preview", "Edit this section", "Copy text"], menu.Select(Header));
        Click(menu[1]);
        Assert.Equal(0, env.Show.State.Preview!.Index);
        Assert.Equal(4, env.Show.State.Live!.Index);
        Click(menu[0]);
        Assert.Equal(0, env.Show.State.Live!.Index);

        // A text item has no section to edit.
        env.Prefs.PreviewMode = false;
        env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[0].ItemId), CommandOrigin.Operator);
        Shots.Settle();
        menu = view.PrepareSlideMenu(env.Main.Grid.Tiles[1]);
        Assert.Equal(["Put live", "Copy text"], menu.Select(Header));

        // The real menu opens on a slide with the right button.
        Rect tile = BoundsIn(Thumbnails(window)[1], window);
        window.MouseDown(tile.Center, MouseButton.Right);
        window.MouseUp(tile.Center, MouseButton.Right);
        Shots.Settle();
        Assert.True(items.ContextMenu.IsOpen);
        Shots.Shot(window, "slides-menu-en");
        items.ContextMenu.Close();
        // A right click put nothing live.
        Assert.Equal(0, env.Show.State.Live!.Index);
        Assert.NotEqual(env.Show.State.Service!.Items[0].ItemId, env.Show.State.Live.ItemId);
        window.Close();
    }
}
