// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>The wait for new mail (IMAP IDLE) as a server sees it, line by line.</summary>
public sealed class InboxWaitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A server whose INBOX has <see cref="UidNext"/>; <see cref="AnswersDone"/> false: the network lost it during the wait.</summary>
    private sealed class IdleServer : IAsyncDisposable
    {
        private const string Capabilities = "IMAP4rev1 SASL-IR AUTH=PLAIN IDLE";
        private readonly LocalServer _server;
        private readonly string _pin;
        private string _idle = string.Empty;

        public IdleServer()
        {
            var certificate = LocalServer.CreateSelfSignedCertificate();
            _pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
            _server = LocalServer.ScriptedTls(certificate, $"* OK [CAPABILITY {Capabilities}] ready\r\n", Reply);
        }

        public uint UidNext { get; set; } = 5;

        public bool AnswersDone { get; init; } = true;

        /// <summary>Said as soon as a wait begins.</summary>
        public string Announces { get; init; } = string.Empty;

        public ConcurrentQueue<string> Received { get; } = [];

        public Task<IImapSession> OpenAsync(TimeSpan answer) =>
            new MailKitImapSessionFactory(new MailConnectionOptions { IdleAnswerTimeout = answer }, NullLogger<MailKitImapSessionFactory>.Instance).OpenAsync(
                Account.Create(
                    new ManualAccountSettings(
                        "Ada",
                        "ada@example.org",
                        "ada",
                        new ServerEndpoint("127.0.0.1", _server.Port, TransportSecurity.SslOnConnect, _pin),
                        new ServerEndpoint("127.0.0.1", _server.Port, TransportSecurity.SslOnConnect, _pin)),
                    DateTimeOffset.UtcNow),
                new MailCredentials("ada", "pw"),
                Ct);

        public ValueTask DisposeAsync() => _server.DisposeAsync();

        private string? Reply(string line)
        {
            var parts = line.Split(' ', 3);
            var command = parts.Length > 1 ? parts[1].ToUpperInvariant() : parts[0].ToUpperInvariant();
            Received.Enqueue(command);
            var tag = parts[0];
            switch (command)
            {
                case "CAPABILITY":
                    return $"* CAPABILITY {Capabilities}\r\n{tag} OK done\r\n";
                case "AUTHENTICATE":
                    return $"{tag} OK [CAPABILITY {Capabilities}] signed in\r\n";
                case "LIST":
                    return $"* LIST (\\HasNoChildren) \"/\" INBOX\r\n{tag} OK done\r\n";
                case "EXAMINE":
                case "SELECT":
                    return $"* FLAGS (\\Seen)\r\n* 4 EXISTS\r\n* 0 RECENT\r\n* OK [UIDVALIDITY 1] valid\r\n* OK [UIDNEXT {UidNext}] next\r\n{tag} OK [READ-ONLY] done\r\n";
                case "IDLE":
                    _idle = tag;
                    return "+ idling\r\n" + Announces;
                case "DONE":
                    return AnswersDone ? $"{_idle} OK IDLE ended\r\n" : null;
                default:
                    return $"{tag} OK done\r\n";
            }
        }
    }

    [Fact]
    public async Task A_message_that_arrived_before_the_wait_is_a_change_at_once()
    {
        await using var server = new IdleServer { UidNext = 7 };
        await using var session = await server.OpenAsync(TimeSpan.FromSeconds(5));

        var wait = await session.WaitForInboxChangeAsync(new InboxWatch(TimeSpan.FromMinutes(5), new InboxMark(1, 5)), Ct);

        Assert.Equal(new InboxWait(InboxChange.Changed, new InboxMark(1, 7)), wait);
        Assert.DoesNotContain("IDLE", server.Received);
    }

    [Fact]
    public async Task What_the_server_announces_ends_the_wait()
    {
        await using var server = new IdleServer { Announces = "* 5 EXISTS\r\n" };
        await using var session = await server.OpenAsync(TimeSpan.FromSeconds(5));
        var steps = new ConcurrentQueue<string>();

        var wait = await session.WaitForInboxChangeAsync(
            new InboxWatch(TimeSpan.FromMinutes(5), new InboxMark(1, 5)) { Waiting = () => steps.Enqueue("waiting"), Woken = () => steps.Enqueue("woken") },
            Ct);

        Assert.Equal(new InboxWait(InboxChange.Changed, new InboxMark(1, 5)), wait);
        Assert.Equal(["waiting", "woken"], steps);
        Assert.Contains("DONE", server.Received);
    }

    [Fact]
    public async Task A_wait_renewed_reads_the_inbox_again_on_the_same_connection()
    {
        await using var server = new IdleServer();
        await using var session = await server.OpenAsync(TimeSpan.FromSeconds(5));
        using var renew = new CancellationTokenSource();
        var known = new InboxMark(1, 5);

        var wait = await session.WaitForInboxChangeAsync(new InboxWatch(TimeSpan.FromMinutes(5), known) { Renew = renew.Token, Waiting = () => renew.CancelAfter(300) }, Ct);
        Assert.Equal(new InboxWait(InboxChange.None, known), wait);

        // Nobody was told of this one: it arrived between the two waits.
        server.UidNext = 6;
        wait = await session.WaitForInboxChangeAsync(new InboxWatch(TimeSpan.FromMinutes(5), known), Ct);
        Assert.Equal(new InboxWait(InboxChange.Changed, new InboxMark(1, 6)), wait);
    }

    [Fact]
    public async Task A_server_that_no_longer_answers_is_noticed_when_the_wait_is_renewed()
    {
        await using var server = new IdleServer { AnswersDone = false };
        await using var session = await server.OpenAsync(TimeSpan.FromSeconds(1));

        var failure = await Assert.ThrowsAsync<MailServerException>(() => session.WaitForInboxChangeAsync(new InboxWatch(TimeSpan.FromMilliseconds(500), new InboxMark(1, 5)), Ct));

        Assert.Equal(ProbeOutcome.Timeout, failure.Outcome);
    }
}
