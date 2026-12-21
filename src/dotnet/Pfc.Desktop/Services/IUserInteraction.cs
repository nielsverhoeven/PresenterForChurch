// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.Services;

/// <summary>File and folder pickers (the real ones use the platform storage provider; tests use fakes).</summary>
public interface IFilePicker
{
    /// <summary>Asks for a file to open. <paramref name="extensions"/> are patterns such as <c>*.xml</c>.</summary>
    Task<string?> PickFileAsync(string title, IReadOnlyList<string> extensions);

    /// <summary>Asks for a folder.</summary>
    Task<string?> PickFolderAsync(string title);

    /// <summary>Asks for a file to save.</summary>
    Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension);
}

/// <summary>A picker that never returns anything.</summary>
public sealed class NoFilePicker : IFilePicker
{
    /// <inheritdoc />
    public Task<string?> PickFileAsync(string title, IReadOnlyList<string> extensions) => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension) => Task.FromResult<string?>(null);
}

/// <summary>Opens the secondary screens (song editor, themes, outputs, remote devices, settings) as non-modal windows.</summary>
public interface IScreenService
{
    /// <summary>Shows <paramref name="viewModel"/> in its own window (or brings the existing one to the front).</summary>
    void Show(object viewModel, string title);
}

/// <summary>A screen service that does nothing (tests).</summary>
public sealed class NoScreenService : IScreenService
{
    /// <summary>The view models that were asked to be shown, in order.</summary>
    public List<object> Shown { get; } = [];

    /// <inheritdoc />
    public void Show(object viewModel, string title) => Shown.Add(viewModel);
}
