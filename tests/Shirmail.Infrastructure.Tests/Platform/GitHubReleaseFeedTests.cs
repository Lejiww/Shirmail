// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using System.Net;
using System.Text;
using Shirmail.Application.Updates;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Platform.Updates;

namespace Shirmail.Infrastructure.Tests.Platform;

public sealed class GitHubReleaseFeedTests
{
    private const string Files = "https://github.com/Lejiww/Shirmail/releases/download/v0.2.0/";

    private static string Json(string tag = "v0.2.0", string flags = "", string extraAsset = "") => $$"""
        {
          "tag_name": "{{tag}}", "html_url": "https://github.com/Lejiww/Shirmail/releases/tag/{{tag}}", {{flags}}
          "assets": [
            { "name": "Shirmail-Setup-0.2.0-win-x64.exe", "size": 12, "browser_download_url": "{{Files}}Shirmail-Setup-0.2.0-win-x64.exe" },
            { "name": "SHA256SUMS.txt", "size": 80, "browser_download_url": "{{Files}}SHA256SUMS.txt" }{{extraAsset}}
          ]
        }
        """;

    private static GitHubReleaseFeed Feed(Func<HttpRequestMessage, HttpResponseMessage> respond, List<HttpRequestMessage>? seen = null) =>
        new(new HttpClient(new Scripted(request =>
        {
            seen?.Add(request);
            return respond(request);
        })));

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };

    [Fact]
    public async Task The_latest_release_is_read_without_any_identifier()
    {
        var seen = new List<HttpRequestMessage>();
        var release = await Feed(_ => Ok(Json()), seen).GetLatestAsync(CancellationToken.None);

        Assert.NotNull(release);
        Assert.Equal(new Version(0, 2, 0), release.Version);
        Assert.Equal(2, release.Files.Count);
        Assert.Equal(12, release.File("shirmail-setup-0.2.0-win-x64.exe")!.Size);
        var request = Assert.Single(seen);
        Assert.Equal("https://api.github.com/repos/Lejiww/Shirmail/releases/latest", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Shirmail", request.Headers.UserAgent.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.False(request.Headers.Contains("Cookie"));
    }

    [Theory]
    [InlineData("\"draft\": true,")]
    [InlineData("\"prerelease\": true,")]
    public async Task A_draft_or_a_preview_is_not_offered(string flags) =>
        Assert.Null(await Feed(_ => Ok(Json(flags: flags))).GetLatestAsync(CancellationToken.None));

    [Fact]
    public async Task An_answer_that_is_not_a_release_gives_nothing()
    {
        Assert.Null(await Feed(_ => Ok("<html>rate limited</html>")).GetLatestAsync(CancellationToken.None));
        Assert.Null(await Feed(_ => Ok(Json(tag: "nightly"))).GetLatestAsync(CancellationToken.None));
        Assert.Null(await Feed(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)).GetLatestAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_file_hosted_elsewhere_or_with_a_path_in_its_name_is_ignored()
    {
        var extra = """
            ,
            { "name": "Shirmail-0.2.0-linux-x64.tar.gz", "size": 5, "browser_download_url": "https://example.org/Shirmail-0.2.0-linux-x64.tar.gz" },
            { "name": "..\\evil.exe", "size": 5, "browser_download_url": "https://github.com/Lejiww/Shirmail/releases/download/v0.2.0/evil.exe" }
            """;
        var release = await Feed(_ => Ok(Json(extraAsset: extra))).GetLatestAsync(CancellationToken.None);

        Assert.Equal(2, release!.Files.Count);
    }

    [Fact]
    public async Task A_file_longer_than_announced_is_refused()
    {
        var file = new ReleaseFile("Shirmail-Setup-0.2.0-win-x64.exe", new Uri(Files + "Shirmail-Setup-0.2.0-win-x64.exe"), 4);
        var feed = Feed(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[10]) });

        using var destination = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.DownloadAsync(file, destination, null, CancellationToken.None));

        var elsewhere = file with { Url = new Uri("https://example.org/setup.exe") };
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.DownloadAsync(elsewhere, destination, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_file_is_downloaded_with_its_progress()
    {
        var bytes = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();
        var file = new ReleaseFile("Shirmail-Setup-0.2.0-win-x64.exe", new Uri(Files + "Shirmail-Setup-0.2.0-win-x64.exe"), bytes.Length);
        var feed = Feed(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        long last = 0;

        using var destination = new MemoryStream();
        await feed.DownloadAsync(file, destination, new Inline(n => last = n), CancellationToken.None);

        Assert.Equal(bytes, destination.ToArray());
        Assert.Equal(bytes.Length, last);
        Assert.Equal("abc", await Feed(_ => Ok("abc")).ReadTextAsync(file, CancellationToken.None));
    }

    [Fact]
    public async Task Only_a_copy_put_in_place_by_the_windows_installer_runs_the_setup()
    {
        var root = Path.Combine(Path.GetTempPath(), "shirmail-target-" + Guid.NewGuid().ToString("N"));
        var app = Path.Combine(root, "app");
        Directory.CreateDirectory(app);
        try
        {
            var started = new List<ProcessStartInfo>();
            InstallerUpdateTarget Target(bool windows) => new(new AppDataPaths(root), app, windows, info =>
            {
                started.Add(info);
                return true;
            });

            // Unpacked from the archive: no uninstaller beside the application.
            Assert.False(Target(windows: true).CanInstall);
            Assert.Equal(UpdateInstallResult.Failed, await Target(windows: true).InstallAsync(Path.Combine(root, "updates", "setup.exe"), CancellationToken.None));

            File.WriteAllText(Path.Combine(app, InstallerUpdateTarget.UninstallerName), string.Empty);
            Assert.False(Target(windows: false).CanInstall);
            var target = Target(windows: true);
            Assert.True(target.CanInstall);
            Assert.Equal("Shirmail-Setup-0.2.0-win-x64.exe", target.PackageName(new Version(0, 2, 0)));
            Assert.Equal(Path.Combine(root, "updates"), target.DownloadDirectory);

            Assert.Equal(UpdateInstallResult.Quit, await target.InstallAsync(Path.Combine(root, "updates", "setup.exe"), CancellationToken.None));
            var info = Assert.Single(started);
            Assert.Contains("/SILENT", info.Arguments, StringComparison.Ordinal);
            Assert.Contains("/RELAUNCH=1", info.Arguments, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Inline(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private sealed class Scripted(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }
}
