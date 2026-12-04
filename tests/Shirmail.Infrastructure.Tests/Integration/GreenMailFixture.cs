// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;

namespace Shirmail.Infrastructure.Tests.Integration;

/// <summary>
/// Starts a throw-away GreenMail server (IMAP/SMTP test server, Apache-2.0) in Docker.
/// Tests are skipped when Docker or Linux containers are not available.
/// </summary>
public sealed class GreenMailFixture : IAsyncLifetime
{
    public const string Image = "greenmail/standalone:2.1.14";
    public const string User = "ada";
    public const string Password = "integration-only-password";
    public const string Address = "ada@example.org";

    private string? _containerId;

    public string? UnavailableReason { get; private set; }

    public int ImapsPort { get; private set; }

    public int SmtpsPort { get; private set; }

    public int PlainSmtpPort { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("SHIRMAIL_SKIP_DOCKER") == "1")
        {
            UnavailableReason = "SHIRMAIL_SKIP_DOCKER=1";
            return;
        }

        var opts = $"-Dgreenmail.setup.test.all -Dgreenmail.hostname=0.0.0.0 -Dgreenmail.users={User}:{Password}@example.org -Dgreenmail.users.login=local_part";
        var (exit, output) = await DockerAsync(["run", "-d", "--rm", "-e", $"GREENMAIL_OPTS={opts}", "-p", "127.0.0.1::3993", "-p", "127.0.0.1::3465", "-p", "127.0.0.1::3025", Image]);
        if (exit != 0)
        {
            UnavailableReason = "Docker is not available: " + output.Trim();
            return;
        }

        _containerId = output.Trim();
        ImapsPort = await MappedPortAsync(3993);
        SmtpsPort = await MappedPortAsync(3465);
        PlainSmtpPort = await MappedPortAsync(3025);
        if (!await WaitForTlsAsync(ImapsPort, TimeSpan.FromSeconds(90)))
        {
            UnavailableReason = "GreenMail did not start in time.";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_containerId is not null)
        {
            await DockerAsync(["rm", "-f", _containerId]);
        }
    }

    private static async Task<bool> WaitForTlsAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync("127.0.0.1", port);
#pragma warning disable CA5359 // Readiness check only: no credential or data is exchanged on this connection.
                await using var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
#pragma warning restore CA5359
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, cts.Token);
                var buffer = new byte[64];
                if (await tls.ReadAsync(buffer, cts.Token) > 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
            {
            }

            await Task.Delay(500);
        }

        return false;
    }

    private async Task<int> MappedPortAsync(int containerPort)
    {
        var (_, output) = await DockerAsync(["port", _containerId!, containerPort.ToString(CultureInfo.InvariantCulture)]);
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).First();
        return int.Parse(line[(line.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture);
    }

    private static async Task<(int ExitCode, string Output)> DockerAsync(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await process.WaitForExitAsync(cts.Token);
            return (process.ExitCode, process.ExitCode == 0 ? await stdout : await stderr);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return (-1, ex.Message);
        }
    }
}
