// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Tiny loopback servers that reproduce network failure modes without real accounts.</summary>
internal sealed class LocalServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    private LocalServer(Func<TcpClient, CancellationToken, Task> handler)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception) when (_stop.IsCancellationRequested)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            await handler(client, _stop.Token);
                        }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or System.Security.Authentication.AuthenticationException)
                        {
                        }
                    }
                });
            }
        });
    }

    /// <summary>Answer of a scripted server that closes the connection without a word.</summary>
    public const string HangUp = "\0hang-up";

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Accepts connections and never says a word.</summary>
    public static LocalServer Silent() => new(async (_, ct) => await Task.Delay(Timeout.Infinite, ct));

    /// <summary>Speaks TLS immediately with a self-signed certificate (untrusted by design).</summary>
    public static LocalServer SelfSignedTls(X509Certificate2 certificate) => new(async (client, ct) =>
    {
        await using var tls = new SslStream(client.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, ct);
        await Task.Delay(Timeout.Infinite, ct);
    });

    /// <summary>Plain-text server replaying scripted lines; used for servers without STARTTLS.</summary>
    public static LocalServer Scripted(string greeting, Func<string, string?> reply) =>
        new(async (client, ct) => await ConverseAsync(client.GetStream(), greeting, reply, ct));

    /// <summary>Scripted server behind TLS with a self-signed certificate (to be pinned by the test).</summary>
    public static LocalServer ScriptedTls(X509Certificate2 certificate, string greeting, Func<string, string?> reply) => new(async (client, ct) =>
    {
        await using var tls = new SslStream(client.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, ct);
        await ConverseAsync(tls, greeting, reply, ct);
    });

    private static async Task ConverseAsync(Stream stream, string greeting, Func<string, string?> reply, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteAsync(greeting);
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                return;
            }

            var answer = reply(line);
            if (answer == HangUp)
            {
                return;
            }

            if (answer is not null)
            {
                await writer.WriteAsync(answer);
            }
        }
    }

    /// <summary>A port on which nothing listens.</summary>
    public static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        // Re-import so the private key is usable by SslStream on every OS.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
    }
}
