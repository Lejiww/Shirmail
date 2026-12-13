// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.InteropServices;
using Shirmail.Application.Updates;

namespace Shirmail.Infrastructure.Platform.Updates;

/// <summary>How this copy of Shirmail was put on the computer, as its package states it.</summary>
public enum InstallationKind
{
    /// <summary>Built from the sources, or a package that does not say: updated by hand.</summary>
    Unknown,

    /// <summary>The Windows installer.</summary>
    WindowsSetup,

    /// <summary>The Windows archive, unpacked in a folder.</summary>
    WindowsZip,

    /// <summary>The Linux archive, put in the user's folder by its install script.</summary>
    LinuxTarball,
    AppImage,
    Deb,
    Rpm,
    Arch,

    /// <summary>The macOS application bundle.</summary>
    MacApp,
}

/// <summary>
/// Finds out how this copy was installed, and so how it is updated. Every package but the Windows installer
/// carries a file named <c>package-kind</c> beside the executable, holding one word (<c>zip</c>, <c>tarball</c>,
/// <c>appimage</c>, <c>deb</c>, <c>rpm</c>, <c>arch</c>, <c>macos</c>); the installer is known by the uninstaller
/// it leaves. The names of the packages of a release are a contract with every copy already installed.
/// </summary>
public static class UpdateTargets
{
    /// <summary>The file, beside the executable, that names the package this copy came from.</summary>
    public const string MarkerName = "package-kind";

    /// <summary>The update target of the copy running now.</summary>
    public static IUpdateTarget ForThisCopy(AppDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var directory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var kind = Detect(directory, CurrentSystem(), Environment.GetEnvironmentVariable("APPIMAGE"));
        var downloads = Path.Combine(paths.Root, "updates");
        return kind switch
        {
            InstallationKind.WindowsSetup => new InstallerUpdateTarget(paths),
            InstallationKind.Deb or InstallationKind.Rpm or InstallationKind.Arch => new SystemPackageUpdateTarget(kind, downloads, Environment.ProcessId),
            InstallationKind.Unknown => new NoUpdateTarget(downloads),
            _ => new ReplaceUpdateTarget(kind, downloads, ReplacedPath(kind, directory), Environment.ProcessPath ?? string.Empty, Environment.ProcessId),
        };
    }

    public static OSPlatform CurrentSystem() =>
        OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;

    /// <summary>
    /// The kind of the copy installed in <paramref name="directory"/> (the folder of the executable).
    /// <paramref name="appImage"/> is the path the AppImage runtime gives its program, when it runs one.
    /// </summary>
    public static InstallationKind Detect(string directory, OSPlatform system, string? appImage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (system == OSPlatform.Windows && File.Exists(Path.Combine(directory, InstallerUpdateTarget.UninstallerName)))
        {
            return InstallationKind.WindowsSetup;
        }

        var marker = ReadMarker(directory);
        if (system == OSPlatform.Windows)
        {
            return marker == "zip" ? InstallationKind.WindowsZip : InstallationKind.Unknown;
        }

        if (system == OSPlatform.OSX)
        {
            return marker == "macos" && IsBundleExecutableFolder(directory) ? InstallationKind.MacApp : InstallationKind.Unknown;
        }

        return marker switch
        {
            "appimage" when appImage is not null && appImage.StartsWith('/') => InstallationKind.AppImage,
            "tarball" => InstallationKind.LinuxTarball,
            "deb" => InstallationKind.Deb,
            "rpm" => InstallationKind.Rpm,
            "arch" => InstallationKind.Arch,
            _ => InstallationKind.Unknown,
        };
    }

    /// <summary>The name of the package of <paramref name="version"/> for a copy of <paramref name="kind"/>.</summary>
    public static string PackageName(InstallationKind kind, Version version, Architecture architecture)
    {
        ArgumentNullException.ThrowIfNull(version);
        var number = version.ToString(3);
        return kind switch
        {
            InstallationKind.WindowsSetup => $"Shirmail-Setup-{number}-win-x64.exe",
            InstallationKind.WindowsZip => $"Shirmail-{number}-win-x64.zip",
            InstallationKind.LinuxTarball => $"Shirmail-{number}-linux-x64.tar.gz",
            InstallationKind.AppImage => $"Shirmail-{number}-linux-x64.AppImage",
            InstallationKind.Deb => $"Shirmail-{number}-linux-x64.deb",
            InstallationKind.Rpm => $"Shirmail-{number}-linux-x64.rpm",
            InstallationKind.Arch => $"Shirmail-{number}-linux-x64.pkg.tar.zst",
            InstallationKind.MacApp => $"Shirmail-{number}-osx-{(architecture == Architecture.Arm64 ? "arm64" : "x64")}.zip",
            _ => string.Empty,
        };
    }

    /// <summary>Only x64 packages are published for Windows and Linux; macOS has both processors.</summary>
    public static bool HasPackageFor(InstallationKind kind, Architecture architecture) =>
        kind == InstallationKind.MacApp ? architecture is Architecture.Arm64 or Architecture.X64 : architecture == Architecture.X64;

    /// <summary>What the update replaces: the folder of the program, the application bundle or the AppImage file.</summary>
    private static string ReplacedPath(InstallationKind kind, string directory) => kind switch
    {
        InstallationKind.MacApp => Path.GetFullPath(Path.Combine(directory, "..", "..")),
        InstallationKind.AppImage => Environment.GetEnvironmentVariable("APPIMAGE")!,
        _ => directory,
    };

    private static bool IsBundleExecutableFolder(string directory)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var contents = Path.GetDirectoryName(full);
        var bundle = contents is null ? null : Path.GetDirectoryName(contents);
        return Path.GetFileName(full) == "MacOS" && Path.GetFileName(contents) == "Contents"
            && bundle is not null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadMarker(string directory)
    {
        var path = Path.Combine(directory, MarkerName);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64)
            {
                return null;
            }

            return File.ReadAllText(path).Trim().ToLowerInvariant();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>A copy that is not updated from inside Shirmail: it is only told about a new version.</summary>
public sealed class NoUpdateTarget(string downloadDirectory) : IUpdateTarget
{
    public bool CanInstall => false;

    public string DownloadDirectory { get; } = downloadDirectory;

    public string PackageName(Version version) => string.Empty;

    public Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken) =>
        Task.FromResult(UpdateInstallResult.Failed);
}
