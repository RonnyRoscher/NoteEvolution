using System.Diagnostics;
using Microsoft.Extensions.Localization;
using NoteEvolution.UI.Platform;
using NoteEvolution.UI.Resources;
using Photino.NET;

namespace NoteEvolution.Desktop;

/// <summary>Platform services of the desktop shell: Photino's native dialogs and the system's URI handlers.</summary>
public sealed class PhotinoPlatformServices(IStringLocalizer<Strings> strings) : IPlatformServices
{
    /// <summary><c>%APPDATA%/NoteEvolution</c> on Windows, <c>~/.config/NoteEvolution</c> on Linux and macOS.</summary>
    public static string DefaultUserDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NoteEvolution");

    /// <summary>The main window, the owner of the dialogs; set once the app is built.</summary>
    public PhotinoWindow? Window { get; set; }

    public string UserDataDirectory => DefaultUserDataDirectory;

    public async Task<string?> PickFolderAsync()
    {
        var folders = await RequireWindow().ShowOpenFolderAsync(strings["PickVaultTitle"], null, false);
        return folders?.FirstOrDefault(f => !string.IsNullOrEmpty(f));
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName)
    {
        var extension = Path.GetExtension(suggestedName);
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var window = RequireWindow();
        if (OperatingSystem.IsWindows())
        {
            var chosen = await ShowWindowsSaveDialog(window, folder, suggestedName, extension);
            return string.IsNullOrEmpty(chosen) ? null : chosen;
        }

        (string Name, string[] Extensions)[] filters = string.IsNullOrEmpty(extension)
            ? []
            : [(extension.TrimStart('.').ToUpperInvariant(), ["*" + extension])];

        // Photino's dialog does not open for a default path that names a file which does not exist yet, so it gets
        // the suggested file only if there is one, and the folder otherwise.
        var suggested = Path.Combine(folder, suggestedName);
        var path = await window.ShowSaveFileAsync(strings["SaveFileTitle"], File.Exists(suggested) ? suggested : folder, filters);
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        return Path.HasExtension(path) ? path : path + extension;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private Task<string?> ShowWindowsSaveDialog(PhotinoWindow window, string folder, string suggestedName, string extension)
    {
        var owner = window.WindowHandle;
        var title = strings["SaveFileTitle"].Value;
        return OnDialogThread(() => WindowsSaveDialog.Show(owner, title, folder, suggestedName, extension));
    }

    /// <summary>
    /// Runs a modal system dialog on a thread of its own. On the window's thread its message loop would run inside
    /// the Blazor work item that asked for it, and the WebView's messages it pumps — render acknowledgements among
    /// them — would be handled out of order; Blazor then stops sending renders and the app looks frozen.
    /// </summary>
    private static Task<T> OnDialogThread<T>(Func<T> show)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(show());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        { IsBackground = true, Name = "System dialog" };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        return done.Task;
    }

    public async Task<string?> PickImageFileAsync()
    {
        (string Name, string[] Extensions)[] filters =
            [(strings["PickImageFilter"], ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp"])];
        var files = await RequireWindow().ShowOpenFileAsync(
            strings["PickImageTitle"], Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), false, filters);
        return files?.FirstOrDefault(f => !string.IsNullOrEmpty(f));
    }

    public void OpenExternal(string uri)
    {
        using var process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    private PhotinoWindow RequireWindow() =>
        Window ?? throw new InvalidOperationException("The main window is not created yet.");
}
