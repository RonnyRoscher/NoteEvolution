using NoteEvolution.TestSupport;
using NoteEvolution.UI.Platform;

namespace NoteEvolution.UI.Tests;

/// <summary>Platform services without dialogs: the "picked" paths are set by the test.</summary>
public sealed class FakePlatformServices : IPlatformServices, IDisposable
{
    private readonly TempDir _userData = new();

    public string? FolderToPick { get; set; }

    public string? SaveFileToPick { get; set; }

    /// <summary>The path the image dialog "picks"; <c>null</c>: cancelled.</summary>
    public string? ImageFile { get; set; }

    /// <summary>The file name the last save dialog proposed.</summary>
    public string? LastSuggestedName { get; private set; }

    public List<string> OpenedUris { get; } = [];

    public string UserDataDirectory => _userData.Path;

    public Task<string?> PickFolderAsync() => Task.FromResult(FolderToPick);

    public Task<string?> PickSaveFileAsync(string suggestedName)
    {
        LastSuggestedName = suggestedName;
        return Task.FromResult(SaveFileToPick);
    }

    public Task<string?> PickImageFileAsync() => Task.FromResult(ImageFile);

    /// <summary>Thrown by <see cref="OpenExternal"/>, as when no program opens the file; <c>null</c>: it opens.</summary>
    public Exception? OpenFailure { get; set; }

    public void OpenExternal(string uri)
    {
        if (OpenFailure is { } failure)
        {
            throw failure;
        }

        OpenedUris.Add(uri);
    }

    public void Dispose() => _userData.Dispose();
}
