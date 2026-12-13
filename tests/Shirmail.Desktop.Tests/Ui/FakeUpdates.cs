// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Updates;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A published version 0.9.0 and a copy of Shirmail 0.1.8 that may, or may not, install it itself.</summary>
internal sealed class FakeUpdates : IReleaseFeed, IUpdateTarget, IDisposable
{
    private static readonly byte[] Bytes = [.. Enumerable.Range(0, 4096).Select(i => (byte)i)];

    public FakeUpdates(bool canInstall)
    {
        CanInstall = canInstall;
        Directory.CreateDirectory(DownloadDirectory);
    }

    public bool CanInstall { get; }

    /// <summary>What the feed answers (null: nothing understood).</summary>
    public Version? Latest { get; set; } = new(0, 9, 0);

    public bool Offline { get; set; }

    /// <summary>The download waits for this before it ends (none: at once).</summary>
    public TaskCompletionSource? Gate { get; set; }

    public UpdateInstallResult InstallResult { get; set; } = UpdateInstallResult.Quit;

    public UpdateInstallStyle Style { get; set; } = UpdateInstallStyle.Restart;

    public List<string> Launched { get; } = [];

    public string DownloadDirectory { get; } = Path.Combine(Path.GetTempPath(), "shirmail-ui-updates-" + Guid.NewGuid().ToString("N"));

    public UpdateViewModel CreateViewModel(UiHarness harness) =>
        new(new AppUpdates(this, this, NullLogger<AppUpdates>.Instance), harness.Session, harness.Localizer, new Version(0, 1, 8), harness.Time);

    public string PackageName(Version version) => $"Shirmail-Setup-{version.ToString(3)}-win-x64.exe";

    public Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken)
    {
        Launched.Add(packagePath);
        return Task.FromResult(InstallResult);
    }

    public Task<AppRelease?> GetLatestAsync(CancellationToken cancellationToken)
    {
        if (Offline)
        {
            throw new HttpRequestException("offline");
        }

        if (Latest is not { } version)
        {
            return Task.FromResult<AppRelease?>(null);
        }

        var files = $"https://github.com/Lejiww/Shirmail/releases/download/v{version.ToString(3)}/";
        return Task.FromResult<AppRelease?>(new AppRelease(
            version,
            new Uri($"https://github.com/Lejiww/Shirmail/releases/tag/v{version.ToString(3)}"),
            [new ReleaseFile(PackageName(version), new Uri(files + PackageName(version)), Bytes.Length), new ReleaseFile(AppRelease.ChecksumsName, new Uri(files + AppRelease.ChecksumsName), 100)]));
    }

    public Task<string> ReadTextAsync(ReleaseFile file, CancellationToken cancellationToken) =>
        Task.FromResult($"{Convert.ToHexStringLower(SHA256.HashData(Bytes))}  {PackageName(Latest!)}\n");

    public async Task DownloadAsync(ReleaseFile file, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        await destination.WriteAsync(Bytes.AsMemory(0, 1024), cancellationToken);
        progress?.Report(1024);
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        await destination.WriteAsync(Bytes.AsMemory(1024), cancellationToken);
        progress?.Report(Bytes.Length);
    }

    public void Dispose()
    {
        if (Directory.Exists(DownloadDirectory))
        {
            Directory.Delete(DownloadDirectory, recursive: true);
        }
    }
}
