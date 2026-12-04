// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>What the report says about the message itself, besides its headers.</summary>
public sealed record MessageDetailsSubject(string Subject, DateTimeOffset Date, DateTimeOffset GeneratedAt, string Generator);

/// <summary>
/// The complete "Message details" report as JSON (format <c>shirmail.message-details</c>, version 1):
/// verdict, SPF / DKIM / DMARC, points of attention, identity, route and every header field (name,
/// unfolded value, raw text as received), plus the raw header section. Values are codes and data,
/// never interface text, so that the file reads the same in every language and can be processed by
/// tools. Absent values are written as null rather than left out: the shape never changes.
/// </summary>
public static class MessageDetailsJson
{
    public const string Format = "shirmail.message-details";
    public const int Version = 1;

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,

        // Readable accents and symbols in a file meant to be read; the file is never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task WriteAsync(Stream destination, MessageDetailsSubject subject, OriginReport report, IReadOnlyList<HeaderField> headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(headers);
        var json = new Utf8JsonWriter(destination, Options);
        await using (json.ConfigureAwait(false))
        {
            Write(json, subject, report, headers);
            await json.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public static string ToJson(MessageDetailsSubject subject, OriginReport report, IReadOnlyList<HeaderField> headers)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            Write(json, subject, report, headers);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Write(Utf8JsonWriter json, MessageDetailsSubject subject, OriginReport report, IReadOnlyList<HeaderField> headers)
    {
        json.WriteStartObject();
        json.WriteString("format", Format);
        json.WriteNumber("version", Version);
        json.WriteString("generator", subject.Generator);
        json.WriteString("generatedAt", Iso(subject.GeneratedAt));

        json.WriteStartObject("message");
        json.WriteString("subject", subject.Subject);
        json.WriteString("date", Iso(subject.Date));
        json.WriteEndObject();

        json.WriteStartObject("verdict");
        json.WriteString("result", Code(report.Verdict.ToString()));
        json.WriteString("fromDomain", report.FromDomain);
        json.WriteString("checkedBy", report.AuthServer);
        json.WriteEndObject();

        json.WriteStartObject("authentication");
        json.WritePropertyName("dmarc");
        Check(json, report.Dmarc);
        json.WritePropertyName("spf");
        Check(json, report.Spf);
        json.WriteStartArray("dkim");
        foreach (var dkim in report.Dkim)
        {
            Check(json, dkim);
        }

        json.WriteEndArray();
        json.WriteEndObject();

        json.WriteStartArray("warnings");
        foreach (var warning in report.Warnings)
        {
            json.WriteStringValue(Code(warning.ToString()));
        }

        json.WriteEndArray();

        json.WriteStartObject("identity");
        json.WriteString("from", report.From);
        json.WriteString("replyTo", report.ReplyTo);
        json.WriteString("returnPath", report.ReturnPath);
        json.WriteString("sender", report.Sender);
        json.WriteString("messageId", report.MessageId);
        json.WriteString("mailer", report.Mailer);
        json.WriteString("originIp", report.OriginIp);
        json.WriteString("originHost", report.OriginHost);
        Seconds(json, "transitSeconds", report.TotalDelay);
        json.WriteEndObject();

        json.WriteStartArray("route");
        for (var i = 0; i < report.Route.Count; i++)
        {
            var hop = report.Route[i];
            json.WriteStartObject();
            json.WriteNumber("step", i + 1);
            json.WriteString("fromHost", hop.FromHost);
            json.WriteString("fromReverseName", hop.FromReverseName);
            json.WriteString("fromIp", hop.FromIp);
            json.WriteBoolean("fromIpIsPublic", hop.IsPublicIp);
            json.WriteString("byHost", hop.ByHost);
            json.WriteString("protocol", hop.Protocol);
            if (hop.Encrypted is { } encrypted)
            {
                json.WriteBoolean("encrypted", encrypted);
            }
            else
            {
                json.WriteNull("encrypted");
            }

            json.WriteString("date", hop.Date is { } date ? Iso(date) : null);
            Seconds(json, "delaySeconds", hop.Delay);
            json.WriteString("raw", hop.Raw);
            json.WriteEndObject();
        }

        json.WriteEndArray();

        json.WriteStartArray("headers");
        foreach (var header in headers)
        {
            json.WriteStartObject();
            json.WriteString("name", header.Name);
            json.WriteString("value", header.Value);
            json.WriteString("raw", header.Raw);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteString("rawHeaders", RawText(headers));
        json.WriteEndObject();
    }

    /// <summary>The header section as received, one field after the other (folding kept, CRLF line ends).</summary>
    public static string RawText(IReadOnlyList<HeaderField> headers) =>
        string.Join("\r\n", headers.Select(h => h.Raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal)));

    private static void Check(Utf8JsonWriter json, AuthCheck check)
    {
        json.WriteStartObject();
        json.WriteString("result", Code(check.Verdict.ToString()));
        json.WriteString("domain", check.Domain);
        if (check.Method == AuthMethod.Dkim)
        {
            json.WriteString("selector", check.Selector);
        }

        json.WriteBoolean("alignedWithFrom", check.IsAligned);
        json.WriteString("comment", check.Comment);
        json.WriteEndObject();
    }

    private static void Seconds(Utf8JsonWriter json, string name, TimeSpan? span)
    {
        if (span is { } value)
        {
            json.WriteNumber(name, Math.Round(value.TotalSeconds, 3));
        }
        else
        {
            json.WriteNull(name);
        }
    }

    private static string Iso(DateTimeOffset date) => date.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>An enumeration name as a JSON code: "SoftFail" → "softFail".</summary>
    private static string Code(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
