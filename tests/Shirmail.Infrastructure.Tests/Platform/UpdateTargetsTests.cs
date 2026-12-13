// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using System.Runtime.InteropServices;
using Shirmail.Application.Updates;
using Shirmail.Infrastructure.Platform.Updates;

namespace Shirmail.Infrastructure.Tests.Platform;

public sealed class UpdateTargetsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shirmail-targets-" + Guid.NewGuid().ToString("N"));

    public UpdateTargetsTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string relative, string? marker = null)
    {
        var folder = Path.Combine(_root, relative);
        Directory.CreateDirectory(folder);
        if (marker is not null)
        {
            File.WriteAllText(Path.Combine(folder, UpdateTargets.MarkerName), marker + "\n");
        }

        return folder;
    }

    [Fact]
    public void The_kind_of_a_copy_is_read_from_its_package()
    {
        Assert.Equal(InstallationKind.Unknown, UpdateTargets.Detect(Folder("dev"), OSPlatform.Windows, null));
        Assert.Equal(InstallationKind.WindowsZip, UpdateTargets.Detect(Folder("zip", "zip"), OSPlatform.Windows, null));
        var setup = Folder("setup");
        File.WriteAllText(Path.Combine(setup, InstallerUpdateTarget.UninstallerName), string.Empty);
        Assert.Equal(InstallationKind.WindowsSetup, UpdateTargets.Detect(setup, OSPlatform.Windows, null));

        Assert.Equal(InstallationKind.LinuxTarball, UpdateTargets.Detect(Folder("tar", "tarball"), OSPlatform.Linux, null));
        Assert.Equal(InstallationKind.Deb, UpdateTargets.Detect(Folder("deb", "deb"), OSPlatform.Linux, null));
        Assert.Equal(InstallationKind.Rpm, UpdateTargets.Detect(Folder("rpm", " RPM "), OSPlatform.Linux, null));
        Assert.Equal(InstallationKind.Arch, UpdateTargets.Detect(Folder("arch", "arch"), OSPlatform.Linux, null));
        Assert.Equal(InstallationKind.Unknown, UpdateTargets.Detect(Folder("other", "flatpak"), OSPlatform.Linux, null));

        // An AppImage is one only when its runtime says where the file is.
        var appImage = Folder("appimage", "appimage");
        Assert.Equal(InstallationKind.Unknown, UpdateTargets.Detect(appImage, OSPlatform.Linux, null));
        Assert.Equal(InstallationKind.AppImage, UpdateTargets.Detect(appImage, OSPlatform.Linux, "/home/u/Shirmail.AppImage"));

        // The macOS marker counts only inside an application bundle.
        Assert.Equal(InstallationKind.MacApp, UpdateTargets.Detect(Folder(Path.Combine("Shirmail.app", "Contents", "MacOS"), "macos"), OSPlatform.OSX, null));
        Assert.Equal(InstallationKind.Unknown, UpdateTargets.Detect(Folder("loose", "macos"), OSPlatform.OSX, null));

        // A marker of another system means nothing here.
        Assert.Equal(InstallationKind.Unknown, UpdateTargets.Detect(Folder("debwin", "deb"), OSPlatform.Windows, null));
    }

    [Fact]
    public void Each_kind_downloads_the_package_published_for_it()
    {
        var version = new Version(1, 2, 3);
        Assert.Equal("Shirmail-Setup-1.2.3-win-x64.exe", UpdateTargets.PackageName(InstallationKind.WindowsSetup, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-win-x64.zip", UpdateTargets.PackageName(InstallationKind.WindowsZip, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-linux-x64.tar.gz", UpdateTargets.PackageName(InstallationKind.LinuxTarball, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-linux-x64.AppImage", UpdateTargets.PackageName(InstallationKind.AppImage, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-linux-x64.deb", UpdateTargets.PackageName(InstallationKind.Deb, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-linux-x64.rpm", UpdateTargets.PackageName(InstallationKind.Rpm, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-linux-x64.pkg.tar.zst", UpdateTargets.PackageName(InstallationKind.Arch, version, Architecture.X64));
        Assert.Equal("Shirmail-1.2.3-osx-arm64.zip", UpdateTargets.PackageName(InstallationKind.MacApp, version, Architecture.Arm64));
        Assert.Equal("Shirmail-1.2.3-osx-x64.zip", UpdateTargets.PackageName(InstallationKind.MacApp, version, Architecture.X64));

        Assert.False(UpdateTargets.HasPackageFor(InstallationKind.Deb, Architecture.Arm64));
        Assert.True(UpdateTargets.HasPackageFor(InstallationKind.MacApp, Architecture.Arm64));
    }

    [Fact]
    public async Task A_copy_replaced_in_place_starts_its_script_with_the_paths_as_arguments_then_quits()
    {
        var app = Folder("portable", "zip");
        var downloads = Path.Combine(_root, "updates");
        var started = new List<ProcessStartInfo>();
        var target = new ReplaceUpdateTarget(InstallationKind.WindowsZip, downloads, app, Path.Combine(app, "Shirmail.exe"), 4242, Architecture.X64, info =>
        {
            started.Add(info);
            return true;
        });

        Assert.True(target.CanInstall);
        Assert.Equal("Shirmail-0.3.0-win-x64.zip", target.PackageName(new Version(0, 3, 0)));
        var package = Path.Combine(downloads, "Shirmail-0.3.0-win-x64.zip");
        Assert.Equal(UpdateInstallResult.Quit, await target.InstallAsync(package, CancellationToken.None));

        var info = Assert.Single(started);
        Assert.Equal("powershell.exe", info.FileName);
        Assert.Contains(package, info.ArgumentList);
        Assert.Contains(app, info.ArgumentList);
        Assert.Contains("4242", info.ArgumentList);
        Assert.True(File.Exists(Path.Combine(downloads, ReplaceUpdateTarget.WindowsScriptName)));

        // The Unix script receives the kind first, and is written with Unix line endings.
        var bundle = Folder("Shirmail.app");
        var mac = new ReplaceUpdateTarget(InstallationKind.MacApp, downloads, bundle, Path.Combine(bundle, "Contents", "MacOS", "Shirmail"), 7, Architecture.Arm64, info =>
        {
            started.Add(info);
            return true;
        });
        Assert.Equal(UpdateInstallResult.Quit, await mac.InstallAsync(Path.Combine(downloads, "Shirmail-0.3.0-osx-arm64.zip"), CancellationToken.None));
        Assert.Equal("/bin/sh", started[^1].FileName);
        Assert.Equal("macos", started[^1].ArgumentList[1]);
        Assert.DoesNotContain("\r", await File.ReadAllTextAsync(Path.Combine(downloads, ReplaceUpdateTarget.UnixScriptName), TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // A script that cannot start is a failure: Shirmail stays open.
        var broken = new ReplaceUpdateTarget(InstallationKind.WindowsZip, downloads, app, Path.Combine(app, "Shirmail.exe"), 1, Architecture.X64, _ => false);
        Assert.Equal(UpdateInstallResult.Failed, await broken.InstallAsync(package, CancellationToken.None));
    }

    [Fact]
    public void A_copy_in_a_folder_that_does_not_exist_or_without_its_package_is_only_told()
    {
        var downloads = Path.Combine(_root, "updates");
        Assert.False(new ReplaceUpdateTarget(InstallationKind.LinuxTarball, downloads, Path.Combine(_root, "missing"), "x", 1, Architecture.X64, _ => true).CanInstall);
        Assert.False(new ReplaceUpdateTarget(InstallationKind.LinuxTarball, downloads, Folder("arm"), "x", 1, Architecture.Arm64, _ => true).CanInstall);
        Assert.False(new NoUpdateTarget(downloads).CanInstall);
    }

    [Fact]
    public async Task A_system_package_goes_through_pkexec_and_a_refused_password_changes_nothing()
    {
        var existing = new HashSet<string>(StringComparer.Ordinal) { "/usr/bin/pkexec", "/usr/bin/apt-get", "/usr/bin/dpkg" };
        var runs = new List<ProcessStartInfo>();
        var exit = 0;
        SystemPackageUpdateTarget Target(InstallationKind kind) => new(kind, Path.Combine(_root, "updates"), 99, "/opt/shirmail/Shirmail", Architecture.X64, existing.Contains, (info, _) =>
        {
            runs.Add(info);
            return Task.FromResult<int?>(info.FileName == "/usr/bin/pkexec" ? exit : 0);
        });

        var deb = Target(InstallationKind.Deb);
        Assert.True(deb.CanInstall);
        Assert.Equal(UpdateInstallStyle.SystemPassword, deb.Style);
        Assert.Equal(["/usr/bin/apt-get", "install", "-y", "/p.deb"], deb.InstallCommand("/p.deb"));

        // Installed: the new version is started once this one has ended.
        Assert.Equal(UpdateInstallResult.Quit, await deb.InstallAsync("/p.deb", CancellationToken.None));
        Assert.Equal("/usr/bin/pkexec", runs[0].FileName);
        Assert.Equal(["/usr/bin/apt-get", "install", "-y", "/p.deb"], runs[0].ArgumentList);
        Assert.Equal("/bin/sh", runs[1].FileName);
        Assert.Equal(["-c", SystemPackageUpdateTarget.RelaunchScript, "shirmail-relaunch", "99", "/opt/shirmail/Shirmail"], runs[1].ArgumentList);

        runs.Clear();
        exit = 126;
        Assert.Equal(UpdateInstallResult.Declined, await deb.InstallAsync("/p.deb", CancellationToken.None));
        exit = 1;
        Assert.Equal(UpdateInstallResult.Failed, await deb.InstallAsync("/p.deb", CancellationToken.None));
        Assert.All(runs, run => Assert.Equal("/usr/bin/pkexec", run.FileName));

        existing.Remove("/usr/bin/apt-get");
        Assert.Equal(["/usr/bin/dpkg", "-i", "/p.deb"], deb.InstallCommand("/p.deb"));

        existing.Add("/usr/bin/zypper");
        Assert.Equal(["/usr/bin/zypper", "--non-interactive", "install", "--allow-unsigned-rpm", "/p.rpm"], Target(InstallationKind.Rpm).InstallCommand("/p.rpm"));
        existing.Add("/usr/bin/dnf");
        Assert.Equal(["/usr/bin/dnf", "install", "-y", "/p.rpm"], Target(InstallationKind.Rpm).InstallCommand("/p.rpm"));
        Assert.False(Target(InstallationKind.Arch).CanInstall);
        existing.Add("/usr/bin/pacman");
        Assert.Equal(["/usr/bin/pacman", "-U", "--noconfirm", "/p.zst"], Target(InstallationKind.Arch).InstallCommand("/p.zst"));

        // Without pkexec the system cannot ask for the password: the copy is only told.
        existing.Remove("/usr/bin/pkexec");
        Assert.False(Target(InstallationKind.Arch).CanInstall);
    }
}
