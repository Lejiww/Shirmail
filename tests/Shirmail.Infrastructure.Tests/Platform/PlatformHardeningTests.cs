// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Platform.Logging;
using Shirmail.Infrastructure.Platform.OAuth;
using Shirmail.Infrastructure.Platform.Secrets;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>Secrets of any length, helper processes, the log file, the sign-in redirect and files written at the same time.</summary>
public sealed class PlatformHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shirmail-platform-" + Guid.NewGuid().ToString("N"));

    public PlatformHardeningTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(2_555)]
    [InlineData(2_556)]
    [InlineData(20_000)]
    public void A_secret_is_cut_into_credentials_that_fit_and_read_back_whole(int length)
    {
        var secret = string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + (i % 26))));

        var parts = CredentialBlobs.Encode(secret);

        Assert.All(parts, p => Assert.InRange(p.Length, 1, CredentialBlobs.MaxBlobBytes));
        Assert.Equal(secret, CredentialBlobs.Decode(parts[0], i => (byte[])parts[i].Clone()));
    }

    [Fact]
    public void Non_ascii_secrets_are_kept_and_a_secret_of_an_earlier_version_is_read_as_utf16()
    {
        const string secret = "mot-de-passe-é-€-日本";
        var parts = CredentialBlobs.Encode(secret);
        Assert.Equal(secret, CredentialBlobs.Decode(parts[0], _ => null));

        Assert.Equal(secret, CredentialBlobs.Decode(Encoding.Unicode.GetBytes(secret), _ => null));
    }

    [Fact]
    public void A_secret_too_long_or_with_a_missing_part_is_a_vault_problem()
    {
        Assert.Throws<SecretVaultUnavailableException>(() => CredentialBlobs.Encode(new string('x', CredentialBlobs.MaxParts * CredentialBlobs.MaxBlobBytes)));

        var parts = CredentialBlobs.Encode(new string('x', 6_000));
        Assert.Throws<SecretVaultUnavailableException>(() => CredentialBlobs.Decode(parts[0], _ => null));
    }

    [Fact]
    public async Task The_windows_store_keeps_a_long_token_and_still_reads_a_secret_written_by_an_earlier_version()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows credential store only");
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var vault = new WindowsCredentialVault();
        var key = new SecretKey(AccountId.New(), SecretPurpose.RefreshToken);
        var token = string.Concat(Enumerable.Range(0, 7_000).Select(i => (char)('A' + (i % 26))));
        try
        {
            await vault.StoreAsync(key, token, Ct);
            Assert.Equal(token, await vault.GetAsync(key, Ct));

            await vault.StoreAsync(key, "short", Ct); // the parts of the long one go
            Assert.Equal("short", await vault.GetAsync(key, Ct));

            WindowsCredentialVault.Write(key.StoreName, Encoding.Unicode.GetBytes("legacy-é"));
            Assert.Equal("legacy-é", await vault.GetAsync(key, Ct));
        }
        finally
        {
            await vault.DeleteAsync(key, Ct);
        }

        Assert.Null(await vault.GetAsync(key, Ct));
    }

    [Fact]
    public async Task The_secret_tool_output_is_read_even_when_it_writes_much_on_its_error_output()
    {
        string tool;
        if (OperatingSystem.IsWindows())
        {
            tool = Path.Combine(_root, "secret-tool.cmd");
            await File.WriteAllTextAsync(tool, "@echo off\r\nfor /L %%i in (1,1,4000) do echo noise-noise-noise-noise-noise-noise-noise 1>&2\r\necho|set /p=the-secret\r\nexit /b 0\r\n", Ct);
        }
        else
        {
            tool = Path.Combine(_root, "secret-tool.sh");
            await File.WriteAllTextAsync(tool, "#!/bin/sh\ni=0; while [ $i -lt 4000 ]; do echo noise-noise-noise-noise-noise-noise-noise >&2; i=$((i+1)); done\nprintf the-secret\n", Ct);
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var vault = new LinuxSecretServiceVault(tool);
        var lookup = vault.GetAsync(new SecretKey(AccountId.New(), SecretPurpose.Password), Ct);

        Assert.Same(lookup, await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromSeconds(20), Ct)));
        Assert.Equal("the-secret", (await lookup)?.Trim());
    }

    [Fact]
    public async Task Log_lines_written_from_several_threads_are_all_in_the_file_once_disposed()
    {
        var logs = Path.Combine(_root, "logs");
        using (var provider = new FileLoggerProvider(logs))
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
            {
                var logger = provider.CreateLogger("Thread" + t);
                for (var i = 0; i < 200; i++)
                {
                    logger.LogInformation("one line");
                }
            }, Ct)));
        }

        var lines = File.ReadAllLines(Directory.GetFiles(logs).Single());
        Assert.Equal(1_600, lines.Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(logs));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Directory.GetFiles(logs).Single()));
        }
    }

    [Fact]
    public async Task A_silent_local_connection_does_not_hold_back_the_sign_in_redirect()
    {
        using var listener = LoopbackRedirectListener.Start();
        var redirect = listener.WaitForRedirectAsync("state-1", new OAuthBrowserPage("Shirmail", "Done", "Failed"), Ct);

        using var silent = new TcpClient();
        await silent.ConnectAsync(System.Net.IPAddress.Loopback, listener.Port, Ct);
        await Task.Delay(200, Ct);

        using var browser = new TcpClient();
        await browser.ConnectAsync(System.Net.IPAddress.Loopback, listener.Port, Ct);
        await browser.GetStream().WriteAsync("GET /?state=state-1&code=abc HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray(), Ct);

        Assert.Same(redirect, await Task.WhenAny(redirect, Task.Delay(TimeSpan.FromSeconds(5), Ct)));
        Assert.Equal("abc", (await redirect)["code"]);
    }

    [Fact]
    public async Task Preferences_and_pictures_saved_at_the_same_time_never_share_a_temporary_file()
    {
        var store = new JsonPreferencesStore(new AppDataPaths(_root), NullLogger<JsonPreferencesStore>.Instance);
        var pictures = new FileAccountPictureStore(Path.Combine(_root, "pictures"));

        await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(async () =>
        {
            await store.SaveAsync(new UserPreferences { TextScale = 1 + (i % 3 / 10.0) }, Ct);
            await pictures.WriteAsync("example.org", [(byte)i, 1, 2, 3], Ct);
        }, Ct)));

        Assert.NotNull(await store.LoadAsync(Ct));
        Assert.NotNull(await pictures.ReadAsync("example.org", Ct));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }
}
