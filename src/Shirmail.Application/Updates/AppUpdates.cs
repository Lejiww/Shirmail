// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Shirmail.Application.Updates;

/// <summary>A file published with a release.</summary>
public sealed record ReleaseFile(string Name, Uri Url, long Size);

/// <summary>A published version of Shirmail: its number, its page and its files.</summary>
public sealed record AppRelease(Version Version, Uri Page, IReadOnlyList<ReleaseFile> Files)
{
    /// <summary>The file listing the SHA-256 of every package of a release.</summary>
    public const string ChecksumsName = "SHA256SUMS.txt";

    public ReleaseFile? File(string name) => Files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The version of a tag such as "v0.1.8" (null: not a version).</summary>
    public static Version? ParseVersion(string? tag)
    {
        var text = (tag ?? string.Empty).Trim().TrimStart('v', 'V');
        var end = text.IndexOfAny(['-', '+', ' ']);
        return Version.TryParse(end < 0 ? text : text[..end], out var version) && version.Minor >= 0 ? Normalize(version) : null;
    }

    /// <summary>Three numbers, missing ones as zero, so that "0.2" and "0.2.0" are the same version.</summary>
    public static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));
}

/// <summary>Where the published versions are read from, and their files downloaded.</summary>
public interface IReleaseFeed
{
    /// <summary>The latest published version (null: the answer could not be understood).</summary>
    Task<AppRelease?> GetLatestAsync(CancellationToken cancellationToken);

    /// <summary>The text of a small file of a release (the list of checksums).</summary>
    Task<string> ReadTextAsync(ReleaseFile file, CancellationToken cancellationToken);

    /// <summary>Copies a file of a release to <paramref name="destination"/> (progress: bytes written).</summary>
    Task DownloadAsync(ReleaseFile file, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken);
}

/// <summary>What installing a new version looks like to the user.</summary>
public enum UpdateInstallStyle
{
    /// <summary>Shirmail closes, puts the new version in place and opens again.</summary>
    Restart,

    /// <summary>The system asks for an administrator's password, installs the package, then Shirmail opens again.</summary>
    SystemPassword,

    /// <summary>The system's own installer takes over and asks the user (a phone).</summary>
    SystemInstaller,
}

/// <summary>What became of a request to install a downloaded package.</summary>
public enum UpdateInstallResult
{
    /// <summary>The installation is under way and needs Shirmail closed: it quits, and is started again once updated.</summary>
    Quit,

    /// <summary>The system took the package over and asks the user itself (a phone): Shirmail stays open.</summary>
    HandedOver,

    /// <summary>The user refused the authorization the system asked for: nothing changed.</summary>
    Declined,
    Failed,
}

/// <summary>
/// How this copy of Shirmail replaces itself with a newer one: each way of installing it (installer, archive,
/// application bundle, AppImage, package of the system, phone) has its own package and its own way of putting
/// it in place. A copy that cannot (a build from the sources, a folder it may not write to) is only told
/// about the new version.
/// </summary>
public interface IUpdateTarget
{
    /// <summary>This copy can put the next version in place by itself.</summary>
    bool CanInstall { get; }

    /// <summary>What the user sees once they ask for the installation.</summary>
    UpdateInstallStyle Style => UpdateInstallStyle.Restart;

    /// <summary>The name of the package of <paramref name="version"/> for this copy.</summary>
    string PackageName(Version version);

    /// <summary>The folder downloaded packages are kept in.</summary>
    string DownloadDirectory { get; }

    /// <summary>Installs a verified package, or starts what will install it once Shirmail has quit.</summary>
    Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken);
}

public enum UpdateCheckStatus
{
    UpToDate,
    Available,

    /// <summary>The published versions could not be read (offline, or an answer not understood).</summary>
    Unreachable,
}

public sealed record UpdateCheck(UpdateCheckStatus Status, AppRelease? Release);

public enum UpdateDownloadStatus
{
    Ready,

    /// <summary>The release has no package for this copy, or no list of checksums.</summary>
    NoPackage,

    /// <summary>The file downloaded is not the one the release lists: it was deleted.</summary>
    ChecksumMismatch,
    Failed,
}

public sealed record UpdateDownload(UpdateDownloadStatus Status, string? PackagePath);

/// <summary>
/// Looks for a newer version of Shirmail, downloads its package and hands it to the installer. Nothing is
/// installed that does not carry the SHA-256 listed by its release, and nothing is installed without the
/// user asking for it.
/// </summary>
public sealed partial class AppUpdates
{
    /// <summary>No package of Shirmail comes near this size: a larger file is refused.</summary>
    public const long MaxPackageBytes = 400L * 1024 * 1024;

    private readonly IReleaseFeed _feed;
    private readonly IUpdateTarget? _target;
    private readonly ILogger<AppUpdates> _logger;

    public AppUpdates(IReleaseFeed feed, IUpdateTarget? target, ILogger<AppUpdates> logger)
    {
        _feed = feed;
        _target = target;
        _logger = logger;
    }

    /// <summary>This copy can download and install a new version by itself.</summary>
    public bool CanInstall => _target is { CanInstall: true };

    public async Task<UpdateCheck> CheckAsync(Version current, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(current);
        try
        {
            var latest = await _feed.GetLatestAsync(cancellationToken).ConfigureAwait(false);
            if (latest is null)
            {
                return new UpdateCheck(UpdateCheckStatus.Unreachable, null);
            }

            return latest.Version > AppRelease.Normalize(current)
                ? new UpdateCheck(UpdateCheckStatus.Available, latest)
                : new UpdateCheck(UpdateCheckStatus.UpToDate, latest);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(exception);
            return new UpdateCheck(UpdateCheckStatus.Unreachable, null);
        }
    }

    /// <summary>The package of <paramref name="release"/> for this copy, when it can be installed from here.</summary>
    public ReleaseFile? PackageOf(AppRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return CanInstall && release.File(AppRelease.ChecksumsName) is not null ? release.File(_target!.PackageName(release.Version)) : null;
    }

    /// <summary>
    /// Downloads the package of <paramref name="release"/> and checks it against the checksums of the release.
    /// A package already downloaded and still intact is not downloaded again.
    /// </summary>
    public async Task<UpdateDownload> DownloadAsync(AppRelease release, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (PackageOf(release) is not { } package || package.Size <= 0 || package.Size > MaxPackageBytes)
        {
            return new UpdateDownload(UpdateDownloadStatus.NoPackage, null);
        }

        var directory = _target!.DownloadDirectory;
        var path = Path.Combine(directory, package.Name);
        var partial = path + ".part";
        try
        {
            var sums = await _feed.ReadTextAsync(release.File(AppRelease.ChecksumsName)!, cancellationToken).ConfigureAwait(false);
            if (ExpectedHash(sums, package.Name) is not { } expected)
            {
                return new UpdateDownload(UpdateDownloadStatus.NoPackage, null);
            }

            Directory.CreateDirectory(directory);
            if (File.Exists(path) && string.Equals(await HashAsync(path, cancellationToken).ConfigureAwait(false), expected, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateDownload(UpdateDownloadStatus.Ready, path);
            }

            // Older packages are of no use any more.
            foreach (var old in Directory.EnumerateFiles(directory, "Shirmail-*"))
            {
                File.Delete(old);
            }

            var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (file.ConfigureAwait(false))
            {
                var bytes = progress is null ? null : new Progress<long>(written => progress.Report(Math.Min(1.0, (double)written / package.Size)));
                await _feed.DownloadAsync(package, file, bytes, cancellationToken).ConfigureAwait(false);
            }

            var actual = await HashAsync(partial, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                LogChecksumMismatch(release.Version);
                return new UpdateDownload(UpdateDownloadStatus.ChecksumMismatch, null);
            }

            File.Move(partial, path, overwrite: true);
            LogDownloaded(release.Version);
            return new UpdateDownload(UpdateDownloadStatus.Ready, path);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            LogDownloadFailed(exception);
            TryDelete(partial);
            return new UpdateDownload(UpdateDownloadStatus.Failed, null);
        }
        catch (OperationCanceledException)
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Installs a package this class downloaded and verified; on <see cref="UpdateInstallResult.Quit"/> the caller quits Shirmail.</summary>
    public async Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        if (!CanInstall || !File.Exists(packagePath) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(packagePath)), Path.GetFullPath(_target!.DownloadDirectory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return UpdateInstallResult.Failed;
        }

        UpdateInstallResult result;
        try
        {
            result = await _target.InstallAsync(packagePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            LogInstallFailed(exception);
            result = UpdateInstallResult.Failed;
        }

        LogInstall(result);
        return result;
    }

    /// <summary>What the user sees once they ask for the installation.</summary>
    public UpdateInstallStyle Style => _target is { CanInstall: true } target ? target.Style : UpdateInstallStyle.Restart;

    /// <summary>The SHA-256 of <paramref name="name"/> in a list of checksums ("hash  name" per line), in hexadecimal.</summary>
    public static string? ExpectedHash(string checksums, string name)
    {
        ArgumentNullException.ThrowIfNull(checksums);
        foreach (var line in checksums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            if (space != 64)
            {
                continue;
            }

            var file = line[space..].Trim().TrimStart('*');
            var hash = line[..space];
            if (string.Equals(file, name, StringComparison.OrdinalIgnoreCase) && hash.All(char.IsAsciiHexDigit))
            {
                return hash.ToLower(CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        await using var closing = file.ConfigureAwait(false);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left behind: the next download starts by clearing the folder.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Update check failed")]
    private partial void LogCheckFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Update {Version}: the package does not match its checksum, deleted")]
    private partial void LogChecksumMismatch(Version version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update {Version} downloaded and verified")]
    private partial void LogDownloaded(Version version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update download failed")]
    private partial void LogDownloadFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update installation: {Result}")]
    private partial void LogInstall(UpdateInstallResult result);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Update installation failed")]
    private partial void LogInstallFailed(Exception exception);
}
