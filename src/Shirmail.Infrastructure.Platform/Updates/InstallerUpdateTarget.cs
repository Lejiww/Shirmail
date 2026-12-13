// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;
using Shirmail.Application.Updates;

namespace Shirmail.Infrastructure.Platform.Updates;

/// <summary>
/// A copy of Shirmail put in place by its Windows installer: the installer of the next version runs over it
/// without questions, closes Shirmail and starts it again. A copy unpacked from the archive has no
/// uninstaller beside it: <see cref="ReplaceUpdateTarget"/> updates it.
/// </summary>
public sealed class InstallerUpdateTarget : IUpdateTarget
{
    /// <summary>The uninstaller the Windows installer leaves beside the application.</summary>
    internal const string UninstallerName = "unins000.exe";

    /// <summary>Asks the installer to start Shirmail again once it is done.</summary>
    public const string InstallerArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1";

    private readonly string? _applicationDirectory;
    private readonly bool _isWindows;
    private readonly Func<ProcessStartInfo, bool> _start;

    public InstallerUpdateTarget(AppDataPaths paths)
        : this(paths, Path.GetDirectoryName(Environment.ProcessPath), OperatingSystem.IsWindows(), Start)
    {
    }

    internal InstallerUpdateTarget(AppDataPaths paths, string? applicationDirectory, bool isWindows, Func<ProcessStartInfo, bool> start)
    {
        ArgumentNullException.ThrowIfNull(paths);
        DownloadDirectory = Path.Combine(paths.Root, "updates");
        _applicationDirectory = applicationDirectory;
        _isWindows = isWindows;
        _start = start;
    }

    public bool CanInstall =>
        _isWindows && !string.IsNullOrEmpty(_applicationDirectory) && File.Exists(Path.Combine(_applicationDirectory, UninstallerName));

    public string DownloadDirectory { get; }

    public string PackageName(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return $"Shirmail-Setup-{version.ToString(3)}-win-x64.exe";
    }

    public Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken) =>
        Task.FromResult(CanInstall && _start(new ProcessStartInfo(packagePath, InstallerArguments) { UseShellExecute = false })
            ? UpdateInstallResult.Quit
            : UpdateInstallResult.Failed);

    private static bool Start(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
