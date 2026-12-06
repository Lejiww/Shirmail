// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Services;

/// <summary>A file chosen by the user, read into memory within the attachment size limit.</summary>
public sealed record PickedFile(string Name, string ContentType, byte[] Content);

/// <summary>A file just created on disk, open for writing.</summary>
public sealed record CreatedFile(string Path, Stream Content);

/// <summary>
/// Native open/save dialogs, and the files of an attachment being opened. Files are only
/// read or written after an explicit user choice.
/// </summary>
public interface IFileDialogs
{
    Task<IReadOnlyList<PickedFile>> PickFilesAsync(string title, CancellationToken cancellationToken);

    /// <summary>Asks where to save; returns a writable stream or null when cancelled.</summary>
    Task<Stream?> SaveFileAsync(string title, string suggestedName, CancellationToken cancellationToken);

    /// <summary>Asks where to save a file of one type (shown name and pattern such as "*.json"); null when cancelled.</summary>
    Task<Stream?> SaveFileAsync(string title, string suggestedName, SaveFileType type, CancellationToken cancellationToken) =>
        SaveFileAsync(title, suggestedName, cancellationToken);

    /// <summary>Asks for a folder; returns a function creating files inside it (never overwriting), or null when cancelled.</summary>
    Task<Func<string, Task<Stream?>>?> PickFolderAsync(string title, CancellationToken cancellationToken);

    /// <summary>Creates a file in the user's Downloads folder, never overwriting one; null when impossible.</summary>
    Task<CreatedFile?> CreateInDownloadsAsync(string fileName, CancellationToken cancellationToken);

    /// <summary>Creates the temporary copy shown by the attachment preview, in Shirmail's own temporary folder.</summary>
    Task<CreatedFile?> CreatePreviewFileAsync(string fileName, CancellationToken cancellationToken);

    /// <summary>Deletes a temporary copy made by <see cref="CreatePreviewFileAsync"/> (best effort).</summary>
    void DeletePreviewFile(string path);

    /// <summary>Opens a file with the system's default application, as a double-click in the file manager would.</summary>
    Task<bool> LaunchFileAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a file made by <see cref="CreateInDownloadsAsync"/> or <see cref="CreatePreviewFileAsync"/> whose writing
    /// failed (best effort: a file still in use stays, empty or partial). Nothing else is ever deleted.
    /// </summary>
    void DeleteIncompleteFile(CreatedFile file);
}

/// <summary>A file type offered by a save dialog: its translated name, its pattern ("*.json") and its extension ("json").</summary>
public sealed record SaveFileType(string Name, string Pattern, string Extension);

/// <summary><see cref="IFileDialogs"/> backed by Avalonia's storage provider of the main window.</summary>
public sealed class AvaloniaFileDialogs : IFileDialogs
{
    public async Task<IReadOnlyList<PickedFile>> PickFilesAsync(string title, CancellationToken cancellationToken)
    {
        if (StorageProvider() is not { } provider)
        {
            return [];
        }

        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = true });
        return await PickedFiles.ReadAsync(files, cancellationToken);
    }

    public async Task<Stream?> SaveFileAsync(string title, string suggestedName, CancellationToken cancellationToken)
    {
        if (StorageProvider() is not { } provider)
        {
            return null;
        }

        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName, ShowOverwritePrompt = true });
        return file is null ? null : await OpenMarkedAsync(file);
    }

    public async Task<Stream?> SaveFileAsync(string title, string suggestedName, SaveFileType type, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (StorageProvider() is not { } provider)
        {
            return null;
        }

        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = type.Extension,
            FileTypeChoices = [new FilePickerFileType(type.Name) { Patterns = [type.Pattern] }],
            ShowOverwritePrompt = true,
        });
        return file is null ? null : await OpenMarkedAsync(file);
    }

    /// <summary>A file saved from a message carries the mark of the Web, like a download.</summary>
    private static async Task<Stream> OpenMarkedAsync(IStorageFile file)
    {
        var stream = await file.OpenWriteAsync();
        if (file.TryGetLocalPath() is { } path)
        {
            MarkAsDownloaded(path);
        }

        return stream;
    }

    public async Task<Func<string, Task<Stream?>>?> PickFolderAsync(string title, CancellationToken cancellationToken)
    {
        if (StorageProvider() is not { } provider)
        {
            return null;
        }

        var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        if (folders.Count == 0)
        {
            return null;
        }

        var folder = folders[0];
        // A folder on disk: each file is created atomically, never replacing one (CreateNew), and marked.
        if (folder.TryGetLocalPath() is { } local)
        {
            return name =>
            {
                var created = CreateUnique(local, name);
                MarkAsDownloaded(created.Path);
                return Task.FromResult<Stream?>(created.Content);
            };
        }

        // Elsewhere (a portal, a remote folder): the names present are read once, then kept up to date.
        HashSet<string>? existing = null;
        return async name =>
        {
            if (existing is null)
            {
                existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await foreach (var item in folder.GetItemsAsync())
                {
                    existing.Add(item.Name);
                }
            }

            var unique = UniqueName(Path.GetFileName(name), existing);
            existing.Add(unique);
            var file = await folder.CreateFileAsync(unique);
            return file is null ? null : await OpenMarkedAsync(file);
        };
    }

    public async Task<CreatedFile?> CreateInDownloadsAsync(string fileName, CancellationToken cancellationToken)
    {
        var folder = await DownloadsFolderAsync();
        Directory.CreateDirectory(folder);
        var created = CreateUnique(folder, fileName);
        MarkAsDownloaded(created.Path);
        _created.TryAdd(created.Path, 0);
        return created;
    }

    // Files made here for an attachment: the only ones DeleteIncompleteFile may remove.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _created = new(StringComparer.Ordinal);

    public void DeleteIncompleteFile(CreatedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!_created.TryRemove(file.Path, out _))
        {
            return;
        }

        try
        {
            File.Delete(file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as is: an empty or partial file the user can delete.
        }
    }

    public Task<CreatedFile?> CreatePreviewFileAsync(string fileName, CancellationToken cancellationToken)
    {
        PrivateDirectory.Ensure(Path.GetDirectoryName(PreviewRoot)!);
        var root = PrivateDirectory.Ensure(PreviewRoot);

        // Removes preview folders older than one hour, left behind while the web view still held their file.
        foreach (var old in Directory.EnumerateDirectories(root).Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddHours(-1)))
        {
            DeletePreviewFile(Path.Combine(old, "_"));
        }

        // One folder per preview: the file keeps its own name.
        var folder = PrivateDirectory.Ensure(Path.Combine(root, Guid.NewGuid().ToString("N")));
        var created = CreateUnique(folder, fileName);
        _created.TryAdd(created.Path, 0);
        return Task.FromResult<CreatedFile?>(created);
    }

    public void DeletePreviewFile(string path)
    {
        // Only a folder of the preview area, never anything else.
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (folder is null || !string.Equals(Path.GetDirectoryName(folder), Path.GetFullPath(PreviewRoot), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still open by the web view: it stays in the system's temporary folder.
        }
    }

    public async Task<bool> LaunchFileAsync(string path, CancellationToken cancellationToken) =>
        CurrentTopLevel()?.Launcher is { } launcher
        && await launcher.LaunchFileInfoAsync(new FileInfo(path));

    private static string PreviewRoot => PreviewRootFor(
        OperatingSystem.IsWindows(),
        Path.GetTempPath(),
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
        Environment.GetEnvironmentVariable("XDG_CACHE_HOME"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>
    /// Where attachment previews are written. Windows: the user's own temporary folder. Elsewhere, never the
    /// shared <c>/tmp</c>: the user's runtime folder (<c>$XDG_RUNTIME_DIR</c>), or else the user's cache.
    /// </summary>
    internal static string PreviewRootFor(bool windows, string temp, string? runtime, string? cache, string home)
    {
        if (windows)
        {
            return Path.Combine(temp, "Shirmail", "preview");
        }

        if (!string.IsNullOrEmpty(runtime) && Path.IsPathRooted(runtime))
        {
            return Path.Combine(runtime, "shirmail", "preview");
        }

        var caches = !string.IsNullOrEmpty(cache) && Path.IsPathRooted(cache)
            ? cache
            : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Caches") : Path.Combine(home, ".cache");
        return Path.Combine(caches, "shirmail", "preview");
    }

    private static async Task<string> DownloadsFolderAsync()
    {
        if (StorageProvider() is { } provider
            && await provider.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads) is { } downloads
            && downloads.TryGetLocalPath() is { } path)
        {
            return path;
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>Creates <paramref name="name"/> in <paramref name="folder"/>, or "name (2)"…, never replacing a file.</summary>
    internal static CreatedFile CreateUnique(string folder, string name)
    {
        var leaf = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(leaf))
        {
            leaf = "attachment";
        }

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var candidate = UniqueName(leaf, taken);
            var path = Path.Combine(folder, candidate);
            try
            {
                return new CreatedFile(path, new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path))
            {
                taken.Add(candidate);
            }
        }
    }

    /// <summary>
    /// Windows: marks the file as coming from the Internet (mark of the Web), as browsers mark their
    /// downloads, so Office opens it in Protected View and SmartScreen checks a program. Best effort.
    /// </summary>
    internal static void MarkAsDownloaded(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // FAT32 or network drive without alternate streams: the file stays unmarked.
        }
    }

    internal static string UniqueName(string name, IReadOnlySet<string> existing)
    {
        if (!existing.Contains(name))
        {
            return name;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} ({i}){extension}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// The dialog belongs to the window the user is working in (a message being written, an opened
    /// message): owned by the main window, it would bring the main window to the front on close.
    /// </summary>
    private static IStorageProvider? StorageProvider() => CurrentTopLevel()?.StorageProvider;

    /// <summary>The window the user works in on a desktop; the single full-screen view on a phone.</summary>
    private static TopLevel? CurrentTopLevel() => Avalonia.Application.Current?.ApplicationLifetime switch
    {
        IClassicDesktopStyleApplicationLifetime lifetime when OwnerWindow(lifetime.Windows, lifetime.MainWindow) is { } window => TopLevel.GetTopLevel(window),
        ISingleViewApplicationLifetime single when single.MainView is { } view => TopLevel.GetTopLevel(view),
        _ => null,
    };

    internal static Window? OwnerWindow(IReadOnlyList<Window> windows, Window? main) =>
        windows.LastOrDefault(w => w.IsActive) ?? main;
}

/// <summary>Content type from a file extension. The type is a label for the recipient, never a safety decision.</summary>
public static class ContentTypes
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".zip"] = "application/zip",
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".odt"] = "application/vnd.oasis.opendocument.text",
        [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
        [".ics"] = "text/calendar",
    };

    public static string FromFileName(string? name) =>
        Known.TryGetValue(Path.GetExtension(name ?? string.Empty), out var type) ? type : "application/octet-stream";
}

/// <summary>Reads chosen or dropped files into memory, stopping before the attachment limit is exceeded.</summary>
public static class PickedFiles
{
    public static async Task<IReadOnlyList<PickedFile>> ReadAsync(IEnumerable<IStorageFile> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var result = new List<PickedFile>();
        long total = 0;
        foreach (var file in files)
        {
            await using var stream = await file.OpenReadAsync();
            if (stream.CanSeek && total + stream.Length > ComposeRules.MaxAttachmentBytes)
            {
                break;
            }

            if (await ReadWithinAsync(stream, ComposeRules.MaxAttachmentBytes - total, cancellationToken) is not { } content)
            {
                break;
            }

            total += content.Length;
            result.Add(new PickedFile(file.Name, ContentTypes.FromFileName(file.Name), content));
        }

        return result;
    }

    /// <summary>
    /// Reads <paramref name="stream"/> in blocks, giving up as soon as it holds more than <paramref name="limit"/>
    /// bytes (a stream that cannot tell its length is never read whole into memory); null when it does.
    /// </summary>
    internal static async Task<byte[]?> ReadWithinAsync(Stream stream, long limit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var block = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(block, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(block, 0, read);
        }

        return buffer.ToArray();
    }
}