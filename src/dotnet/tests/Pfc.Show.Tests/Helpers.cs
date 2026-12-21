// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Show.Tests;

internal static class Helpers
{
    public static CommandOrigin Op => CommandOrigin.Operator;

    public static CompiledServiceItem Item(string id, int slides, long? songId = null, string? ccli = null, string? title = null)
    {
        var list = Enumerable.Range(1, slides).Select(i => new Slide($"S{i}", $"{id} text {i}")).ToArray();
        return new CompiledServiceItem(id, songId is null ? ServiceItemKind.TextSlides : ServiceItemKind.Song, title ?? $"Item {id}", null, list, songId, ccli);
    }

    public static CompiledService Service(long id = 1, params CompiledServiceItem[] items) => new(id, "Test", items);

    /// <summary>A, B (2 slides), C (3 slides).</summary>
    public static CompiledService Abc() => Service(1, Item("A", 2), Item("B", 2), Item("C", 3));

    public static ShowController Loaded(CompiledService? svc = null, ShowOptions? options = null)
    {
        var c = new ShowController(options);
        Assert.True(c.Execute(new ServiceLoad(svc ?? Abc()), Op).Succeeded);
        return c;
    }

    public static string Live(this ShowController c) => c.State.Live is { } l ? $"{l.ItemId}:{l.Index}" : "-";

    public static CommandResult Do(this ShowController c, ShowCommand cmd) => c.Execute(cmd, Op);
}
