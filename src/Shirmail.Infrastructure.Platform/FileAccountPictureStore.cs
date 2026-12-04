// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Platform;

/// <summary>
/// Pictures of the accounts as files of one folder. Keys are reduced to letters, digits, dots
/// and dashes, so that a domain name can never escape the folder. A picture is written to a temporary file of
/// its own, then moved in place; one that cannot be read is no picture.
/// </summary>
public sealed class FileAccountPictureStore(string directory) : IAccountPictureStore, IDisposable
{
    /// <summary>Writes follow each other: Windows refuses to replace a file that another move is replacing.</summary>
    private readonly SemaphoreSlim _writing = new(1, 1);

    public async Task<StoredPicture?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return new StoredPicture(image, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task WriteAsync(string key, byte[] image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        Directory.CreateDirectory(directory);
        var path = PathOf(key);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.WriteAllBytesAsync(temporary, image, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        finally
        {
            File.Delete(temporary);
            _writing.Release();
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private string PathOf(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var name = new string([.. key.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_')]).Trim('.');
        if (name.Length is 0 or > 200)
        {
            throw new ArgumentException("Invalid picture key.", nameof(key));
        }

        return Path.Combine(directory, name + ".img");
    }

    public void Dispose() => _writing.Dispose();
}
