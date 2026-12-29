// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Pfc.Desktop.Services;
using Pfc.Desktop.Views;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>Pictures dragged in from a folder: onto the items of the service, onto a service in the source list and onto the slides.</summary>
public class DropPicturesTests
{
    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static Point In(Visual control, MainWindow window, double y = 0.5) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height * y), window)!.Value;

    private static DataTransfer Files(params string[] paths)
    {
        var data = new DataTransfer();
        foreach (string path in paths)
        {
            // The type that the platforms hand over for local files; Avalonia lets nobody else implement the interface.
            Type type = typeof(IStorageFile).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile", throwOnError: true)!;
            data.Add(DataTransferItem.CreateFile((IStorageItem)Activator.CreateInstance(type, new FileInfo(path))!));
        }

        return data;
    }

    private static void Over(MainWindow window, Point at, IDataTransfer data)
    {
        window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        Shots.Settle();
    }

    private static void Drop(MainWindow window, Point at, IDataTransfer data)
    {
        window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy);
        Shots.Settle();
    }

    private static string Picture(TestEnv env, string name, byte content = 1)
    {
        string folder = Path.Combine(env.Dir, "usb-stick");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, [content, 2, 3]);
        return path;
    }

    private static async Task UntilAsync(Func<bool> condition) => await TestEnv.WaitForAsync(() =>
    {
        Shots.Settle();
        return condition();
    });

    [AvaloniaFact]
    public async Task Pictures_land_between_the_items_where_the_line_is_and_what_is_live_stays()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Main.Sources.ShowOpenServiceCommand.Execute(null);
            await UntilAsync(() => env.Main.Sources.IsServiceChosen && env.Main.ServicePanel.Items.Count > 1);
            int before = env.Main.ServicePanel.Items.Count;
            string? live = env.Show.State.Live?.ToString();
            string? selected = env.Main.ServicePanel.SelectedRow?.ItemId;
            Assert.NotNull(selected);
            ListBox items = Named<ListBox>(window.Sources, "ServiceList");
            Point second = In(items.ContainerFromIndex(1)!, window, 0.2);
            DataTransfer files = Files(Picture(env, "slide 10.PNG", 10), Picture(env, "slide 2.jpg", 2));

            Over(window, second, files);
            Border line = Named<Border>(window.Sources, "DropLine");
            Assert.True(line.IsVisible);
            Assert.StartsWith("Add to", Named<TextBlock>(window.Sources, "DragBadgeText").Text, StringComparison.Ordinal);
            Shots.Shot(window, "drop-pictures-service-en");
            Drop(window, second, files);
            Assert.False(line.IsVisible);
            Assert.False(Named<Border>(window.Sources, "DragBadge").IsVisible);

            await UntilAsync(() => env.Main.ServicePanel.Items.Count == before + 2);
            Assert.Equal(["slide 2.jpg", "slide 10.PNG"], env.Show.State.Service!.Items.Skip(1).Take(2).Select(i => i.Title));
            Assert.Equal(live, env.Show.State.Live?.ToString());
            Assert.Equal(selected, env.Main.ServicePanel.SelectedRow?.ItemId); // the section keys stay with the running song

            // The service keeps its pictures when the stick is gone.
            Directory.Delete(Path.Combine(env.Dir, "usb-stick"), true);
            Assert.All(env.Main.Workspace.Current!.Items.OfType<ImageItem>(), i =>
            {
                Assert.True(File.Exists(i.Path));
                Assert.StartsWith(MediaLibrary.FolderOf(env.Db.Path), i.Path, StringComparison.Ordinal);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Pictures_dropped_on_another_service_go_there_without_opening_it()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            long open = env.Main.Workspace.Current!.Id;
            long other = await env.Db.Services.SaveAsync(new Service { Name = "Evening" });
            await env.Main.ServicePanel.RefreshServicesAsync();
            await UntilAsync(() => env.Main.ServicePanel.ServiceRows.Any(r => r.ServiceId == other));
            ListBox services = Named<ListBox>(window.Sources, "ServiceSourceList");
            int row = env.Main.ServicePanel.ServiceRows.ToList().FindIndex(r => r.ServiceId == other);
            Control target = services.ContainerFromIndex(row)!;
            DataTransfer files = Files(Picture(env, "a.webp"));

            Over(window, In(target, window), files);
            Assert.Contains("drop", target.Classes);
            Assert.Equal("Add to “Evening”", Named<TextBlock>(window.Sources, "DragBadgeText").Text);
            Drop(window, In(target, window), files);
            Assert.DoesNotContain("drop", target.Classes);

            for (int i = 0; i < 200 && (await env.Db.Services.GetAsync(other))!.Items.Count == 0; i++)
            {
                await Task.Delay(20);
            }

            Assert.IsType<ImageItem>(Assert.Single((await env.Db.Services.GetAsync(other))!.Items));
            Assert.Equal(open, env.Main.Workspace.Current!.Id);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task On_the_slides_pictures_are_added_and_other_files_are_named()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            await UntilAsync(() => env.Main.ServicePanel.Items.Count == 5);
            int before = env.Main.ServicePanel.Items.Count;
            Point at = In(window.Slides, window);
            string folder = Path.Combine(env.Dir, "holiday.png");
            Directory.CreateDirectory(folder);
            DataTransfer files = Files(Picture(env, "photo.jpeg"), Picture(env, "film.mp4"), folder, Path.Combine(env.Dir, "gone.png"));

            Over(window, at, files);
            Border hint = Named<Border>(window.Slides, "DropHint");
            Assert.True(hint.IsVisible);
            Shots.Shot(window, "drop-pictures-slides-en");
            window.DragDrop(at, RawDragEventType.DragLeave, files, DragDropEffects.Copy);
            Assert.False(hint.IsVisible);

            Over(window, at, files);
            Drop(window, at, files);
            Assert.False(hint.IsVisible);
            await UntilAsync(() => env.Main.ServicePanel.Items.Count == before + 1 && env.Main.ErrorMessage is not null);
            Assert.Equal("photo.jpeg", env.Show.State.Service!.Items[^1].Title);
            Assert.Contains("Not added: film.mp4, holiday.png.", env.Main.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("gone.png", env.Main.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Text_that_is_dragged_over_the_window_is_not_taken()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            var text = new DataTransfer();
            text.Add(DataTransferItem.CreateText("some text"));
            Over(window, In(window.Slides, window), text);
            Assert.False(Named<Border>(window.Slides, "DropHint").IsVisible);
            Over(window, In(window.Sources, window), text);
            Assert.False(Named<Border>(window.Sources, "DragBadge").IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task Pictures_for_a_service_that_is_gone_or_changed_during_the_copy()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, _) = await env.BuildServiceAsync();
        long id = env.Main.Workspace.Current!.Id;

        // The place is an item, not a number: it holds when the order changes, and becomes the end when the item is gone.
        await env.Main.Workspace.MoveItemsToAsync([song], 3);
        await env.Main.Library.AddPicturesAsync([Picture(env, "one.png")], passage);
        Assert.Equal("one.png", env.Show.State.Service!.Items[0].Title);
        await env.Main.Workspace.RemoveItemAsync(passage);
        await env.Main.Library.AddPicturesAsync([Picture(env, "two.png")], passage);
        Assert.Equal("two.png", env.Show.State.Service!.Items[^1].Title);

        await env.Main.Workspace.CreateAsync("Other");
        await env.Main.Library.AddPicturesAsync([Picture(env, "three.png")], serviceId: id);
        Assert.Empty(env.Main.Workspace.Current!.Items);
        await env.Main.Workspace.DeleteServiceAsync(id, "New");
        await env.Main.Library.AddPicturesAsync([Picture(env, "four.png")], serviceId: id);
        Assert.Contains("no longer exists", env.Main.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_picture_is_kept_once_and_two_with_one_name_both()
    {
        string dir = Directory.CreateTempSubdirectory("pfc-media-").FullName;
        try
        {
            string library = Path.Combine(dir, "library.db");
            string name = new string('a', OperatingSystem.IsWindows() ? 60 : 240) + ".png";
            string one = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "1")).FullName, name);
            string two = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "2")).FullName, name);
            await File.WriteAllBytesAsync(one, [1]);
            await File.WriteAllBytesAsync(two, [2]);

            string kept = await MediaLibrary.KeepAsync(library, one);
            Assert.Equal(kept, await MediaLibrary.KeepAsync(library, one));
            Assert.Equal(kept, await MediaLibrary.KeepAsync(library, kept));
            string other = await MediaLibrary.KeepAsync(library, two);
            Assert.NotEqual(kept, other);
            Assert.Equal([1], await File.ReadAllBytesAsync(kept));
            Assert.Equal([2], await File.ReadAllBytesAsync(other));
            Assert.Equal(2, Directory.GetFiles(MediaLibrary.FolderOf(library), "*", SearchOption.AllDirectories).Length);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
