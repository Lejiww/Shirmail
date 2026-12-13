// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Shirmail.Application.Updates;

namespace Shirmail.Infrastructure.Platform.Updates;

/// <summary>
/// A copy installed by the package manager of a Linux system (deb, rpm, Arch): the verified package is handed
/// to that manager through <c>pkexec</c>, so the system asks for an administrator's password in its own window.
/// Once it is installed, Shirmail quits and starts again in the new version. A refused password changes nothing.
/// Without <c>pkexec</c> or the package manager, the copy is only told about the new version.
/// </summary>
public sealed class SystemPackageUpdateTarget : IUpdateTarget
{
    /// <summary>pkexec's exit codes when the authorization was refused or the dialog dismissed.</summary>
    private const int NotAuthorized = 126;
    private const int AuthenticationFailed = 127;

    private const string Pkexec = "/usr/bin/pkexec";

    private readonly InstallationKind _kind;
    private readonly int _processId;
    private readonly Architecture _architecture;
    private readonly Func<string, bool> _exists;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<int?>> _run;

    public SystemPackageUpdateTarget(InstallationKind kind, string downloadDirectory, int processId)
        : this(kind, downloadDirectory, processId, Environment.ProcessPath ?? "/usr/bin/shirmail", RuntimeInformation.ProcessArchitecture, File.Exists, RunAsync)
    {
    }

    internal SystemPackageUpdateTarget(InstallationKind kind, string downloadDirectory, int processId, string program, Architecture architecture, Func<string, bool> exists, Func<ProcessStartInfo, CancellationToken, Task<int?>> run)
    {
        if (kind is not (InstallationKind.Deb or InstallationKind.Rpm or InstallationKind.Arch))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a package of the system.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(downloadDirectory);
        _kind = kind;
        DownloadDirectory = downloadDirectory;
        _processId = processId;
        Program = program;
        _architecture = architecture;
        _exists = exists;
        _run = run;
    }

    public string Program { get; }

    public bool CanInstall => UpdateTargets.HasPackageFor(_kind, _architecture) && _exists(Pkexec) && InstallCommand("/x") is not null;

    public UpdateInstallStyle Style => UpdateInstallStyle.SystemPassword;

    public string DownloadDirectory { get; }

    public string PackageName(Version version) => UpdateTargets.PackageName(_kind, version, _architecture);

    /// <summary>The package manager and its arguments that install <paramref name="package"/> (null: none found).</summary>
    internal IReadOnlyList<string>? InstallCommand(string package) => _kind switch
    {
        InstallationKind.Deb when _exists("/usr/bin/apt-get") => ["/usr/bin/apt-get", "install", "-y", package],
        InstallationKind.Deb when _exists("/usr/bin/dpkg") => ["/usr/bin/dpkg", "-i", package],
        InstallationKind.Rpm when _exists("/usr/bin/dnf") => ["/usr/bin/dnf", "install", "-y", package],
        InstallationKind.Rpm when _exists("/usr/bin/zypper") => ["/usr/bin/zypper", "--non-interactive", "install", "--allow-unsigned-rpm", package],
        InstallationKind.Rpm when _exists("/usr/bin/rpm") => ["/usr/bin/rpm", "-U", package],
        InstallationKind.Arch when _exists("/usr/bin/pacman") => ["/usr/bin/pacman", "-U", "--noconfirm", package],
        _ => null,
    };

    public async Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken)
    {
        if (!CanInstall || InstallCommand(packagePath) is not { } command)
        {
            return UpdateInstallResult.Failed;
        }

        var install = new ProcessStartInfo(Pkexec) { UseShellExecute = false };
        foreach (var argument in command)
        {
            install.ArgumentList.Add(argument);
        }

        var exit = await _run(install, cancellationToken).ConfigureAwait(false);
        if (exit is NotAuthorized or AuthenticationFailed)
        {
            return UpdateInstallResult.Declined;
        }

        if (exit != 0)
        {
            return UpdateInstallResult.Failed;
        }

        // Installed: the new version starts once this one has ended.
        var relaunch = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (var argument in (string[])["-c", RelaunchScript, "shirmail-relaunch", _processId.ToString(CultureInfo.InvariantCulture), Program])
        {
            relaunch.ArgumentList.Add(argument);
        }

        await _run(relaunch, CancellationToken.None).ConfigureAwait(false);
        return UpdateInstallResult.Quit;
    }

    /// <summary>Waits (in the background) for the process to end, then starts the program. Arguments: process id, program.</summary>
    internal const string RelaunchScript =
        "trap '' HUP; (i=0; while kill -0 \"$1\" 2>/dev/null && [ \"$i\" -lt 600 ]; do sleep 0.2; i=$((i + 1)); done; exec \"$2\") >/dev/null 2>&1 &";

    /// <summary>Runs a command to its end and returns its exit code (null: it could not start).</summary>
    private static async Task<int?> RunAsync(ProcessStartInfo info, CancellationToken cancellationToken)
    {
        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
