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

/// <summary>The counters of the folders, asked in one question when the server can answer it (LIST-STATUS).</summary>
public sealed class FolderCountsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Folders = ["Clients", "Bills", "Trips"];

    private sealed class FolderServer : IAsyncDisposable
    {
        private readonly LocalServer _server;
        private readonly string _pin;
        private readonly string _capabilities;

        public FolderServer(bool listStatus)
        {
            _capabilities = "IMAP4rev1 SASL-IR AUTH=PLAIN" + (listStatus ? " LIST-EXTENDED LIST-STATUS" : string.Empty);
            var certificate = LocalServer.CreateSelfSignedCertificate();
            _pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
            _server = LocalServer.ScriptedTls(certificate, $"* OK [CAPABILITY {_capabilities}] ready\r\n", Reply);
        }

        /// <summary>Listed, but its counters left out of the answer.</summary>
        public string? Silent { get; init; }

        /// <summary>The server announces LIST-STATUS and refuses it.</summary>
        public bool Refuses { get; init; }

        public ConcurrentQueue<string> Received { get; } = [];

        public Task<IImapSession> OpenAsync() =>
            new MailKitImapSessionFactory(new MailConnectionOptions(), NullLogger<MailKitImapSessionFactory>.Instance).OpenAsync(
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

        private static string Status(string folder) => $"* STATUS {folder} (MESSAGES {folder.Length} UNSEEN {folder.Length - 4} UIDVALIDITY 7)\r\n";

        private string? Reply(string line)
        {
            var parts = line.Split(' ', 3);
            var (tag, command) = (parts[0], parts.Length > 1 ? parts[1].ToUpperInvariant() : string.Empty);
            Received.Enqueue(line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..]);
            switch (command)
            {
                case "CAPABILITY":
                    return $"* CAPABILITY {_capabilities}\r\n{tag} OK done\r\n";
                case "AUTHENTICATE":
                    return $"{tag} OK [CAPABILITY {_capabilities}] signed in\r\n";
                case "LIST" when line.Contains("STATUS", StringComparison.OrdinalIgnoreCase) && Refuses:
                    return $"{tag} NO not today\r\n";
                case "LIST" when line.Contains('*', StringComparison.Ordinal):
                    var counted = line.Contains("STATUS", StringComparison.OrdinalIgnoreCase);
                    return string.Concat(Folders.Select(f => $"* LIST (\\HasNoChildren) \"/\" {f}\r\n" + (counted && f != Silent ? Status(f) : string.Empty))) + $"{tag} OK done\r\n";
                case "LIST" when line.Contains("INBOX", StringComparison.OrdinalIgnoreCase):
                    return $"* LIST (\\HasNoChildren) \"/\" INBOX\r\n{tag} OK done\r\n";
                case "LIST" when Folders.FirstOrDefault(f => line.Contains(f, StringComparison.Ordinal)) is { } one:
                    return $"* LIST (\\HasNoChildren) \"/\" {one}\r\n{tag} OK done\r\n";
                case "LIST":
                    return $"* LIST (\\Noselect) \"/\" \"\"\r\n{tag} OK done\r\n";
                case "STATUS":
                    return Status(Folders.First(f => line.Contains(f, StringComparison.Ordinal))) + $"{tag} OK done\r\n";
                default:
                    return $"{tag} OK done\r\n";
            }
        }
    }

    private static readonly Dictionary<string, FolderCounts> Expected = new()
    {
        ["Clients"] = new FolderCounts(7, 3),
        ["Bills"] = new FolderCounts(5, 1),
        ["Trips"] = new FolderCounts(5, 1),
    };

    [Fact]
    public async Task One_question_brings_the_counters_of_every_folder()
    {
        await using var server = new FolderServer(listStatus: true);
        await using var session = await server.OpenAsync();
        server.Received.Clear();

        var counts = await session.GetCountsAsync(Folders, Ct);

        Assert.Equal(Expected, counts);
        Assert.StartsWith("LIST", Assert.Single(server.Received), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_left_out_of_the_answer_is_asked_for_alone()
    {
        await using var server = new FolderServer(listStatus: true) { Silent = "Bills" };
        await using var session = await server.OpenAsync();
        server.Received.Clear();

        Assert.Equal(Expected, await session.GetCountsAsync(Folders, Ct));
        Assert.Contains("Bills", Assert.Single(server.Received, line => line.StartsWith("STATUS", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task A_server_without_it_or_that_refuses_it_is_asked_folder_by_folder(bool listStatus, bool refuses)
    {
        await using var server = new FolderServer(listStatus) { Refuses = refuses };
        await using var session = await server.OpenAsync();
        server.Received.Clear();

        Assert.Equal(Expected, await session.GetCountsAsync(Folders, Ct));
        Assert.Equal(3, server.Received.Count(line => line.StartsWith("STATUS", StringComparison.Ordinal)));
    }
}
