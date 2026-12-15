// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Android.Content;
using Android.Webkit;
using AndroidX.Core.Content;
using Shirmail.Desktop.Services;

namespace Shirmail.Android.Platform;

/// <summary>
/// The phone's files: the dialogs are Avalonia's, but an attachment opened is copied into Shirmail's own cache and
/// handed to the application Android chooses for its type, through a content address readable by that application
/// only (a phone has no Downloads folder an application may fill and open by path).
/// </summary>
internal sealed class AndroidFileDialogs(IFileDialogs dialogs, Context context, Func<Context?> currentActivity) : IFileDialogs
{
    /// <summary>Declared in the manifest, with the folders it shares (Resources/xml/update_paths.xml).</summary>
    private const string Authority = "io.github.lejiww.shirmail.updates";

    /// <summary>Copies older than this are removed when another attachment is opened.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<string, byte> _created = new(StringComparer.Ordinal);

    private string Folder => Path.Combine(context.CacheDir!.AbsolutePath, "attachments");

    public Task<IReadOnlyList<PickedFile>> PickFilesAsync(string title, CancellationToken cancellationToken) => dialogs.PickFilesAsync(title, cancellationToken);

    public Task<Stream?> SaveFileAsync(string title, string suggestedName, CancellationToken cancellationToken) => dialogs.SaveFileAsync(title, suggestedName, cancellationToken);

    public Task<Stream?> SaveFileAsync(string title, string suggestedName, SaveFileType type, CancellationToken cancellationToken) => dialogs.SaveFileAsync(title, suggestedName, type, cancellationToken);

    public Task<Func<string, Task<Stream?>>?> PickFolderAsync(string title, CancellationToken cancellationToken) => dialogs.PickFolderAsync(title, cancellationToken);

    public Task<CreatedFile?> CreatePreviewFileAsync(string fileName, CancellationToken cancellationToken) => dialogs.CreatePreviewFileAsync(fileName, cancellationToken);

    public void DeletePreviewFile(string path) => dialogs.DeletePreviewFile(path);

    /// <summary>One folder per copy, in the cache: the file keeps its own name, the copies of the day before go.</summary>
    public Task<CreatedFile?> CreateInDownloadsAsync(string fileName, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Folder);
        foreach (var old in Directory.EnumerateDirectories(Folder).Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow - Kept))
        {
            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still read by the application that opened it: removed another time.
            }
        }

        var folder = Directory.CreateDirectory(Path.Combine(Folder, Guid.NewGuid().ToString("N"))).FullName;
        var created = AvaloniaFileDialogs.CreateUnique(folder, fileName);
        _created.TryAdd(created.Path, 0);
        return Task.FromResult<CreatedFile?>(created);
    }

    public void DeleteIncompleteFile(CreatedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!_created.TryRemove(file.Path, out _))
        {
            dialogs.DeleteIncompleteFile(file);
            return;
        }

        try
        {
            Directory.Delete(Path.GetDirectoryName(file.Path)!, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in the cache, removed with the old copies.
        }
    }

    /// <summary>A copy made here opens in the application Android picks for its type; any other file as Avalonia would.</summary>
    public async Task<bool> LaunchFileAsync(string path, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(Folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return await dialogs.LaunchFileAsync(path, cancellationToken);
        }

        var starter = currentActivity() ?? context;
        try
        {
            var uri = FileProvider.GetUriForFile(context, Authority, new Java.IO.File(full));
            var view = new Intent(Intent.ActionView);
            view.SetDataAndType(uri, TypeOf(full));
            view.AddFlags(ActivityFlags.GrantReadUriPermission | (starter is global::Android.App.Activity ? 0 : ActivityFlags.NewTask));
            starter.StartActivity(view);
            return true;
        }
        catch (Exception exception) when (exception is ActivityNotFoundException or Java.Lang.IllegalArgumentException or Java.Lang.SecurityException)
        {
            return false;
        }
    }

    /// <summary>The type Android knows for the extension; any type otherwise, so that the user still gets a choice.</summary>
    private static string TypeOf(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return extension.Length > 0 && MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension) is { Length: > 0 } type ? type : "*/*";
    }
}
