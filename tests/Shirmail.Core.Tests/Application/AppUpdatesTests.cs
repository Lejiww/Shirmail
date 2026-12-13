// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Updates;

namespace Shirmail.Core.Tests.Application;

public sealed class AppUpdatesTests : IDisposable
{
    private const string Package = "Shirmail-Setup-0.2.0-win-x64.exe";
    private static readonly byte[] Content = [.. Enumerable.Range(0, 5000).Select(i => (byte)(i % 251))];
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "shirmail-updates-" + Guid.NewGuid().ToString("N"));
    private readonly FakeFeed _feed = new();
    private readonly FakeTarget _target;
    private readonly AppUpdates _updates;

    public AppUpdatesTests()
    {
        _target = new FakeTarget(_directory);
        _updates = new AppUpdates(_feed, _target, NullLogger<AppUpdates>.Instance);
        _feed.Latest = Release("0.2.0", Content, Convert.ToHexStringLower(SHA256.HashData(Content)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private AppRelease Release(string version, byte[] content, string hash)
    {
        _feed.Bytes = content;
        _feed.Checksums = $"{hash}  {Package}\n{new string('0', 64)}  Shirmail-0.2.0-linux-x64.tar.gz\n";
        return new AppRelease(
            Version.Parse(version),
            new Uri("https://github.com/Lejiww/Shirmail/releases/tag/v" + version),
            [
                new ReleaseFile(Package, new Uri("https://github.com/Lejiww/Shirmail/releases/download/v0.2.0/" + Package), content.Length),
                new ReleaseFile(AppRelease.ChecksumsName, new Uri("https://github.com/Lejiww/Shirmail/releases/download/v0.2.0/SHA256SUMS.txt"), 200),
            ]);
    }

    [Theory]
    [InlineData("v0.1.8", "0.1.8")]
    [InlineData("0.2", "0.2.0")]
    [InlineData("v1.4.2-beta", "1.4.2")]
    public void A_tag_gives_its_version(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), AppRelease.ParseVersion(tag));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v")]
    public void A_tag_without_a_version_is_not_a_release(string tag) => Assert.Null(AppRelease.ParseVersion(tag));

    [Theory]
    [InlineData("0.1.8", UpdateCheckStatus.Available)]
    [InlineData("0.2.0", UpdateCheckStatus.UpToDate)]
    [InlineData("0.2.0.0", UpdateCheckStatus.UpToDate)]
    [InlineData("0.3.0", UpdateCheckStatus.UpToDate)]
    public async Task Only_a_higher_version_is_an_update(string current, UpdateCheckStatus expected)
    {
        var check = await _updates.CheckAsync(Version.Parse(current), CancellationToken.None);
        Assert.Equal(expected, check.Status);
    }

    [Fact]
    public async Task A_feed_that_cannot_be_read_is_not_an_error_for_the_user()
    {
        _feed.Fails = true;
        Assert.Equal(UpdateCheckStatus.Unreachable, (await _updates.CheckAsync(new Version(0, 1, 8), CancellationToken.None)).Status);
        _feed.Fails = false;
        _feed.Latest = null;
        Assert.Equal(UpdateCheckStatus.Unreachable, (await _updates.CheckAsync(new Version(0, 1, 8), CancellationToken.None)).Status);
    }

    [Fact]
    public async Task The_package_is_downloaded_verified_and_kept()
    {
        var steps = new List<double>();
        var download = await _updates.DownloadAsync(_feed.Latest!, new Inline(steps.Add), CancellationToken.None);

        Assert.Equal(UpdateDownloadStatus.Ready, download.Status);
        Assert.Equal(Path.Combine(_directory, Package), download.PackagePath);
        Assert.Equal(Content, await File.ReadAllBytesAsync(download.PackagePath!, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(_directory, "*.part"));

        // Asked again, the intact package is not downloaded a second time.
        var again = await _updates.DownloadAsync(_feed.Latest!, null, CancellationToken.None);
        Assert.Equal(UpdateDownloadStatus.Ready, again.Status);
        Assert.Equal(1, _feed.Downloads);
    }

    [Fact]
    public async Task A_package_that_is_not_the_one_published_is_deleted_and_never_installed()
    {
        var release = Release("0.2.0", Content, new string('a', 64));

        var download = await _updates.DownloadAsync(release, null, CancellationToken.None);

        Assert.Equal(UpdateDownloadStatus.ChecksumMismatch, download.Status);
        Assert.Null(download.PackagePath);
        Assert.Empty(Directory.GetFiles(_directory));
        Assert.Empty(_target.Launched);
    }

    [Fact]
    public async Task A_release_without_checksums_or_without_this_package_is_not_downloaded()
    {
        var release = _feed.Latest!;
        var noSums = release with { Files = [release.Files[0]] };
        var noPackage = release with { Files = [release.Files[1]] };

        Assert.Equal(UpdateDownloadStatus.NoPackage, (await _updates.DownloadAsync(noSums, null, CancellationToken.None)).Status);
        Assert.Equal(UpdateDownloadStatus.NoPackage, (await _updates.DownloadAsync(noPackage, null, CancellationToken.None)).Status);
        _feed.Checksums = "not a list of checksums";
        Assert.Equal(UpdateDownloadStatus.NoPackage, (await _updates.DownloadAsync(release, null, CancellationToken.None)).Status);
        Assert.Equal(0, _feed.Downloads);
    }

    [Fact]
    public async Task A_copy_that_cannot_install_itself_downloads_nothing()
    {
        _target.CanInstall = false;

        Assert.False(_updates.CanInstall);
        Assert.Null(_updates.PackageOf(_feed.Latest!));
        Assert.Equal(UpdateDownloadStatus.NoPackage, (await _updates.DownloadAsync(_feed.Latest!, null, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task A_download_that_breaks_leaves_no_file_behind()
    {
        _feed.BreaksDownload = true;

        var download = await _updates.DownloadAsync(_feed.Latest!, null, CancellationToken.None);

        Assert.Equal(UpdateDownloadStatus.Failed, download.Status);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Only_a_package_of_the_download_folder_is_handed_to_the_installer()
    {
        var download = await _updates.DownloadAsync(_feed.Latest!, null, CancellationToken.None);
        var elsewhere = Path.Combine(Path.GetTempPath(), "shirmail-elsewhere-" + Guid.NewGuid().ToString("N") + ".exe");
        await File.WriteAllBytesAsync(elsewhere, Content, TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(UpdateInstallResult.Failed, await _updates.InstallAsync(elsewhere, CancellationToken.None));
            Assert.Equal(UpdateInstallResult.Failed, await _updates.InstallAsync(Path.Combine(_directory, "missing.exe"), CancellationToken.None));
            Assert.Empty(_target.Launched);

            Assert.Equal(UpdateInstallResult.Quit, await _updates.InstallAsync(download.PackagePath!, CancellationToken.None));
            Assert.Equal([download.PackagePath!], _target.Launched);

            // A target that throws is a failed installation, not a crash.
            _target.Throws = true;
            Assert.Equal(UpdateInstallResult.Failed, await _updates.InstallAsync(download.PackagePath!, CancellationToken.None));
        }
        finally
        {
            File.Delete(elsewhere);
        }
    }

    [Fact]
    public void The_checksum_of_a_file_is_read_from_the_list()
    {
        var hash = new string('A', 64);
        var list = $"{new string('b', 64)}  other.zip\r\n{hash} *{Package}\r\nshort  {Package}\r\n";

        Assert.Equal(hash.ToLowerInvariant(), AppUpdates.ExpectedHash(list, Package));
        Assert.Null(AppUpdates.ExpectedHash(list, "absent.exe"));
        Assert.Null(AppUpdates.ExpectedHash($"{new string('z', 64)}  {Package}", Package));
    }

    private sealed class Inline(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class FakeFeed : IReleaseFeed
    {
        public AppRelease? Latest { get; set; }

        public byte[] Bytes { get; set; } = [];

        public string Checksums { get; set; } = string.Empty;

        public bool Fails { get; set; }

        public bool BreaksDownload { get; set; }

        public int Downloads { get; private set; }

        public Task<AppRelease?> GetLatestAsync(CancellationToken cancellationToken) =>
            Fails ? throw new HttpRequestException("offline") : Task.FromResult(Latest);

        public Task<string> ReadTextAsync(ReleaseFile file, CancellationToken cancellationToken) => Task.FromResult(Checksums);

        public async Task DownloadAsync(ReleaseFile file, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken)
        {
            Downloads++;
            await destination.WriteAsync(Bytes.AsMemory(0, Bytes.Length / 2), cancellationToken);
            if (BreaksDownload)
            {
                throw new IOException("connection lost");
            }

            await destination.WriteAsync(Bytes.AsMemory(Bytes.Length / 2), cancellationToken);
            progress?.Report(Bytes.Length);
        }
    }

    private sealed class FakeTarget(string directory) : IUpdateTarget
    {
        public bool CanInstall { get; set; } = true;

        public string DownloadDirectory => directory;

        public List<string> Launched { get; } = [];

        public string PackageName(Version version) => $"Shirmail-Setup-{version.ToString(3)}-win-x64.exe";

        public bool Throws { get; set; }

        public Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken)
        {
            if (Throws)
            {
                throw new IOException("disk full");
            }

            Launched.Add(packagePath);
            return Task.FromResult(UpdateInstallResult.Quit);
        }
    }
}
