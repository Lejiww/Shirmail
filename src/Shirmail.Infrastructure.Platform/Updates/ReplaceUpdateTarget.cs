// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Shirmail.Application.Updates;

namespace Shirmail.Infrastructure.Platform.Updates;

/// <summary>
/// A copy that the user owns and may overwrite: the Windows archive unpacked in a folder, the Linux archive
/// installed in the user's folder, the macOS application bundle, an AppImage. Once Shirmail has quit, a small
/// script written next to the downloaded package unpacks it, puts it in place of the old files (the old bundle
/// is kept until the new one is in place) and starts Shirmail again. A package that cannot be unpacked leaves the
/// old copy as it was, and Shirmail starts again anyway. A copy in a folder the user may not write to is only told about the
/// new version.
/// </summary>
public sealed class ReplaceUpdateTarget : IUpdateTarget
{
    internal const string WindowsScriptName = "apply-update.ps1";
    internal const string UnixScriptName = "apply-update.sh";

    private readonly InstallationKind _kind;
    private readonly string _replaced;
    private readonly string _program;
    private readonly int _processId;
    private readonly Architecture _architecture;
    private readonly Func<ProcessStartInfo, bool> _start;
    private readonly Lazy<bool> _writable;

    public ReplaceUpdateTarget(InstallationKind kind, string downloadDirectory, string replaced, string program, int processId)
        : this(kind, downloadDirectory, replaced, program, processId, RuntimeInformation.ProcessArchitecture, Start)
    {
    }

    internal ReplaceUpdateTarget(InstallationKind kind, string downloadDirectory, string replaced, string program, int processId, Architecture architecture, Func<ProcessStartInfo, bool> start)
    {
        if (kind is not (InstallationKind.WindowsZip or InstallationKind.LinuxTarball or InstallationKind.AppImage or InstallationKind.MacApp))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a copy replaced in place.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(downloadDirectory);
        _kind = kind;
        DownloadDirectory = downloadDirectory;
        _replaced = replaced;
        _program = program;
        _processId = processId;
        _architecture = architecture;
        _start = start;
        _writable = new Lazy<bool>(() => CanWrite(WrittenFolder()));
    }

    public InstallationKind Kind => _kind;

    public bool CanInstall => !string.IsNullOrWhiteSpace(_replaced) && UpdateTargets.HasPackageFor(_kind, _architecture) && _writable.Value;

    public string DownloadDirectory { get; }

    public string PackageName(Version version) => UpdateTargets.PackageName(_kind, version, _architecture);

    public async Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken)
    {
        if (!CanInstall)
        {
            return UpdateInstallResult.Failed;
        }

        Directory.CreateDirectory(DownloadDirectory);
        var windows = _kind == InstallationKind.WindowsZip;
        var script = Path.Combine(DownloadDirectory, windows ? WindowsScriptName : UnixScriptName);
        await File.WriteAllTextAsync(script, windows ? WindowsScript : UnixScript.Replace("\r\n", "\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        return _start(StartInfo(script, packagePath)) ? UpdateInstallResult.Quit : UpdateInstallResult.Failed;
    }

    /// <summary>The command that applies the package once this process has ended. Paths travel as arguments, never inside a command line to parse.</summary>
    internal ProcessStartInfo StartInfo(string script, string packagePath)
    {
        ProcessStartInfo info;
        if (_kind == InstallationKind.WindowsZip)
        {
            info = new ProcessStartInfo("powershell.exe") { CreateNoWindow = true };
            foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script,
                         "-Package", packagePath, "-Target", _replaced, "-ProcessId", _processId.ToString(System.Globalization.CultureInfo.InvariantCulture), "-Program", _program])
            {
                info.ArgumentList.Add(argument);
            }
        }
        else
        {
            info = new ProcessStartInfo("/bin/sh");
            var kind = _kind switch
            {
                InstallationKind.MacApp => "macos",
                InstallationKind.AppImage => "appimage",
                _ => "tarball",
            };
            foreach (var argument in (string[])[script, kind, packagePath, _replaced, _processId.ToString(System.Globalization.CultureInfo.InvariantCulture), _program])
            {
                info.ArgumentList.Add(argument);
            }
        }

        info.UseShellExecute = false;
        return info;
    }

    /// <summary>The folder the update writes in: the program's own, or the one holding the bundle or the AppImage.</summary>
    private string WrittenFolder() => _kind is InstallationKind.MacApp or InstallationKind.AppImage
        ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_replaced)) ?? _replaced
        : _replaced;

    private static bool CanWrite(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return false;
        }

        var probe = Path.Combine(folder, ".shirmail-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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

    /// <summary>Waits for Shirmail to end, copies the unpacked archive over its folder, then starts it again.</summary>
    internal const string WindowsScript = """
        param([string]$Package, [string]$Target, [int]$ProcessId, [string]$Program)
        $ErrorActionPreference = 'Stop'
        try { Wait-Process -Id $ProcessId -Timeout 120 -ErrorAction SilentlyContinue } catch { }
        $staging = Join-Path (Split-Path -Parent $Package) 'staging'
        try {
            if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
            Expand-Archive -LiteralPath $Package -DestinationPath $staging -Force
            $source = Join-Path $staging 'Shirmail'
            if (-not (Test-Path -LiteralPath (Join-Path $source 'Shirmail.exe'))) { throw 'Not a package of Shirmail.' }
            for ($attempt = 1; ; $attempt++) {
                try { Copy-Item -Path (Join-Path $source '*') -Destination $Target -Recurse -Force; break }
                catch { if ($attempt -ge 20) { throw }; Start-Sleep -Milliseconds 500 }
            }
        }
        catch { }
        finally {
            Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
            Start-Process -FilePath $Program
        }

        """;

    /// <summary>
    /// Waits for Shirmail to end, puts the new copy in place (archive unpacked over the folder, new bundle
    /// swapped with the old one, new AppImage moved over the old file), then starts it again.
    /// Arguments: kind, package, replaced path, process id, program.
    /// </summary>
    internal const string UnixScript = """
        #!/bin/sh
        kind=$1; package=$2; target=$3; pid=$4; program=$5
        trap '' HUP
        i=0
        while kill -0 "$pid" 2>/dev/null && [ "$i" -lt 600 ]; do sleep 0.2; i=$((i + 1)); done
        staging="$(dirname "$package")/staging"
        rm -rf "$staging"
        mkdir -p "$staging"
        case "$kind" in
          tarball)
            if tar -xzf "$package" -C "$staging" && [ -f "$staging/shirmail/app/Shirmail" ]; then
              cp -Rf "$staging/shirmail/app/." "$target/" && chmod +x "$target/Shirmail"
            fi ;;
          appimage)
            if cp "$package" "$target.new" && chmod +x "$target.new"; then mv -f "$target.new" "$target"; else rm -f "$target.new"; fi ;;
          macos)
            if ditto -x -k "$package" "$staging" && [ -d "$staging/Shirmail.app" ]; then
              rm -rf "$target.new" "$target.old"
              if ditto "$staging/Shirmail.app" "$target.new" && mv "$target" "$target.old"; then
                if mv "$target.new" "$target"; then rm -rf "$target.old"; else mv "$target.old" "$target"; fi
              fi
              rm -rf "$target.new"
            fi ;;
        esac
        rm -rf "$staging"
        case "$kind" in
          macos) open "$target" ;;
          appimage) nohup "$target" >/dev/null 2>&1 & ;;
          *) nohup "$program" >/dev/null 2>&1 & ;;
        esac

        """;
}
