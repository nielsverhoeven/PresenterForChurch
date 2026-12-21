// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Pfc.Desktop.Services;

/// <summary>File pickers backed by the platform storage provider of a window.</summary>
public sealed class StorageFilePicker : IFilePicker
{
    private readonly TopLevel _owner;

    /// <summary>Creates the picker for a window.</summary>
    public StorageFilePicker(TopLevel owner) => _owner = owner;

    /// <inheritdoc />
    public async Task<string?> PickFileAsync(string title, IReadOnlyList<string> extensions)
    {
        IReadOnlyList<IStorageFile> files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(title) { Patterns = extensions }],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    /// <inheritdoc />
    public async Task<string?> PickFolderAsync(string title)
    {
        IReadOnlyList<IStorageFolder> folders = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    /// <inheritdoc />
    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension)
    {
        IStorageFile? file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
        });
        return file?.TryGetLocalPath();
    }
}
