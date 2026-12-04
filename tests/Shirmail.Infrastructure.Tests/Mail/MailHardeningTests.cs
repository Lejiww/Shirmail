// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Links and parts of untrusted messages, and the end of an SMTP session.</summary>
public sealed class MailHardeningTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_click_unsubscribe_never_connects_to_this_computer_nor_through_a_proxy()
    {
        var handler = HttpOneClickUnsubscriber.CreateHandler();
        Assert.False(handler.UseProxy);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new HttpOneClickUnsubscriber();

            Assert.False(await client.PostAsync(new Uri($"https://127.0.0.1:{port}/unsubscribe"), Ct));
            Assert.False(await client.PostAsync(new Uri($"https://localhost:{port}/unsubscribe"), Ct));
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task One_click_unsubscribe_reads_the_status_only()
    {
        var body = new ThrowingStream();
        var handler = new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        using var client = new HttpOneClickUnsubscriber(handler);

        Assert.True(await client.PostAsync(new Uri("https://news.test/u"), Ct));
        Assert.False(body.WasRead);
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    /// <summary>A body that fails when read.</summary>
    private sealed class ThrowingStream : Stream
    {
        public bool WasRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            WasRead = true;
            throw new IOException("connection reset");
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_picture_whose_transfer_breaks_is_no_picture_rather_than_an_error()
    {
        var handler = new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ThrowingStream()) });
        using var source = new HttpAccountPictureSource(handler, NullLogger<HttpAccountPictureSource>.Instance);

        Assert.Null(await source.FetchDomainIconAsync("example.org", Ct));
    }

    [Theory]
    [InlineData("192.88.99.1")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("100::1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    public void Relay_translation_discard_and_teredo_ranges_are_not_public(string address) =>
        Assert.False(PublicInternet.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946")]
    [InlineData("2001:4860:4860::8888")]
    public void Ordinary_public_addresses_stay_public(string address) =>
        Assert.True(PublicInternet.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void A_colour_with_an_alpha_that_is_not_a_number_is_left_as_written()
    {
        Assert.Equal("color: rgba(1, 2, 3, 1..2)", HtmlMailSanitizer.ToHexColors("color: rgba(1, 2, 3, 1..2)"));
        Assert.Equal("color: #010203", HtmlMailSanitizer.ToHexColors("color: rgba(1, 2, 3, 0.5)"));
    }

    [Fact]
    public async Task Messages_sanitized_at_the_same_time_keep_their_own_images_and_counts()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() =>
        {
            var images = new Dictionary<string, string> { [$"logo{i}"] = $"data:image/png;base64,{i}" };
            var html = $"<img src=\"cid:logo{i}\">" + string.Concat(Enumerable.Repeat("<img src=\"https://cdn.test/x.png\">", i));
            return (Index: i, Result: HtmlMailSanitizer.Sanitize(html, images));
        }, Ct)));

        foreach (var (index, result) in results)
        {
            Assert.Equal(index, result.BlockedRemoteImages);
            Assert.Contains($"data:image/png;base64,{index}\"", result.Html, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("List-Unsubscribe=One-Click", "<https://news.test/u>", true)]
    [InlineData(" list-unsubscribe=one-click ", "<mailto:u@news.test>, <https://news.test/u>", true)]
    [InlineData("List-Unsubscribe=One-Click-Maybe", "<https://news.test/u>", false)]
    [InlineData("One-Click", "<https://news.test/u>", false)]
    [InlineData("List-Unsubscribe=One-Click", "<http://news.test/u>", false)]
    [InlineData("List-Unsubscribe=One-Click", "<mailto:u@news.test>", false)]
    [InlineData(null, "<https://news.test/u>", false)]
    public void One_click_is_offered_only_as_rfc_8058_defines_it(string? post, string unsubscribe, bool expected) =>
        Assert.Equal(expected, MailKitImapSession.IsOneClick(post, unsubscribe));

    [Fact]
    public void The_size_of_an_attachment_is_its_decoded_size()
    {
        var bytes = new byte[10_000];
        Random.Shared.NextBytes(bytes);
        var builder = new BodyBuilder { TextBody = "see attached" };
        builder.Attachments.Add("data.bin", bytes);
        var message = new MimeMessage { Body = builder.ToMessageBody() };

        Assert.Equal(10_000, Assert.Single(MailKitImapSession.AttachmentsOf(message)).Size);
    }

    [Fact]
    public void A_larger_transfer_is_given_more_time()
    {
        var options = new MailConnectionOptions();

        Assert.Equal(options.OperationTimeout, options.TransferTimeout(0));
        Assert.True(options.TransferTimeout(25 * 1024 * 1024) > options.OperationTimeout + TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task A_message_accepted_by_the_server_is_sent_even_if_the_session_does_not_end_cleanly()
    {
        using var certificate = LocalServer.CreateSelfSignedCertificate();
        var inData = false;
        await using var server = LocalServer.ScriptedTls(certificate, "220 test ESMTP\r\n", line =>
        {
            if (inData)
            {
                inData = line != ".";
                return inData ? null : "250 2.0.0 queued\r\n";
            }

            return line.ToUpperInvariant() switch
            {
                var l when l.StartsWith("EHLO", StringComparison.Ordinal) => "250-test\r\n250 AUTH PLAIN\r\n",
                var l when l.StartsWith("AUTH", StringComparison.Ordinal) => "235 2.7.0 ok\r\n",
                var l when l.StartsWith("MAIL", StringComparison.Ordinal) || l.StartsWith("RCPT", StringComparison.Ordinal) => "250 ok\r\n",
                "DATA" => Data(),
                var l when l.StartsWith("QUIT", StringComparison.Ordinal) => null, // never answered
                _ => "502 no\r\n",
            };

            string Data()
            {
                inData = true;
                return "354 go\r\n";
            }
        });
        var pin = SecureConnection.Sha256Fingerprint(certificate);
        var account = Account.Create(
            new ManualAccountSettings(
                "Ada",
                "ada@example.org",
                "ada",
                new ServerEndpoint("127.0.0.1", 1, TransportSecurity.SslOnConnect),
                new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.SslOnConnect, pin)),
            DateTimeOffset.UtcNow);
        var mime = Encoding.ASCII.GetBytes("From: ada@example.org\r\nTo: bob@example.org\r\nSubject: Hi\r\nMessage-ID: <1@example.org>\r\n\r\nHello\r\n");
        var sender = new MailKitSmtpSender(new MailConnectionOptions { ProbeTimeout = TimeSpan.FromSeconds(3) }, NullLogger<MailKitSmtpSender>.Instance);

        var outcome = await sender.SendAsync(account, new MailCredentials("ada", "pw"), "ada@example.org", ["bob@example.org"], mime, Ct);

        Assert.Equal(SendStatus.Sent, outcome.Status);
    }

    [Fact]
    public async Task An_invalid_envelope_address_is_refused_before_connecting()
    {
        var account = Account.Create(
            new ManualAccountSettings("Ada", "ada@example.org", "ada", new ServerEndpoint("127.0.0.1", 1, TransportSecurity.SslOnConnect), new ServerEndpoint("127.0.0.1", LocalServer.ClosedPort(), TransportSecurity.SslOnConnect)),
            DateTimeOffset.UtcNow);
        var sender = new MailKitSmtpSender(new MailConnectionOptions(), NullLogger<MailKitSmtpSender>.Instance);

        var outcome = await sender.SendAsync(account, new MailCredentials("ada", "pw"), "ada@example.org", ["not an address <"], [1], Ct);

        Assert.Equal(SendStatus.Rejected, outcome.Status);
    }
}
