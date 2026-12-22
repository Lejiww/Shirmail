// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.RegularExpressions;
using Shirmail.Domain.Accounts;

namespace Shirmail.Domain.Mail;

/// <summary>A file attached to an outgoing message.</summary>
public sealed record OutgoingAttachment(string FileName, string ContentType, byte[] Content)
{
    public long Size => Content.LongLength;
}

/// <summary>
/// The iCalendar part of a message: <paramref name="Method"/> is the iTIP method ("REQUEST", "REPLY", "CANCEL"),
/// <paramref name="Content"/> the iCalendar text.
/// </summary>
public sealed record CalendarPart(string Method, string Content);

/// <summary>A complete message ready to be turned into MIME and sent.</summary>
public sealed record OutgoingMessage(
    MailboxAddress From,
    IReadOnlyList<MailboxAddress> To,
    IReadOnlyList<MailboxAddress> Cc,
    IReadOnlyList<MailboxAddress> Bcc,
    string Subject,
    string Body,
    IReadOnlyList<OutgoingAttachment> Attachments,
    string MessageId,
    string? InReplyTo,
    IReadOnlyList<string> References,
    DateTimeOffset Date)
{
    /// <summary>
    /// Formatted body written in the HTML editor, or null for a plain-text message. When set, the
    /// message is sent as text and HTML alternatives; <see cref="Body"/> is the text alternative.
    /// </summary>
    public string? HtmlBody { get; init; }

    /// <summary>A calendar invitation, update, cancellation or answer carried by the message (iMIP, RFC 6047), or null.</summary>
    public CalendarPart? Calendar { get; init; }

    /// <summary>Every envelope recipient, including Bcc, without duplicates.</summary>
    public IReadOnlyList<MailboxAddress> AllRecipients =>
        [.. To.Concat(Cc).Concat(Bcc).DistinctBy(a => a.Address, StringComparer.OrdinalIgnoreCase)];
}

public sealed record RecipientParseResult(IReadOnlyList<MailboxAddress> Addresses, IReadOnlyList<string> Invalid)
{
    public bool IsValid => Invalid.Count == 0;
}

/// <summary>Pure helpers for addresses, subjects and quoting.</summary>
public static partial class ComposeRules
{
    public const long MaxAttachmentBytes = 25L * 1024 * 1024;

    /// <summary>
    /// Words that announce an attachment, in the languages people commonly write in (detection data,
    /// never shown): English, French, Spanish, Portuguese, German, Italian, Dutch.
    /// </summary>
    [GeneratedRegex(
        @"\b(attach\w*|enclosed|ci[- ]joint\w*|pi[eè]ces?[- ]jointes?|pj|en annexe|adjunt\w*|anexo\w*|anexad\w*|anhang|angeh[aä]ngt\w*|beigef[uü]gt\w*|allegat\w*|bijlage\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex AttachmentWords();

    /// <summary>
    /// The words the user wrote: what comes before the signature ("-- "), a forwarded message ("----------")
    /// or the quoted original (its "… wrote:" line included). Used to make a template from a message.
    /// </summary>
    public static string OwnText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var kept = new List<string>();
        var quote = false;
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line is "-- " or "--" || line.StartsWith("----------", StringComparison.Ordinal))
            {
                break;
            }

            if (line.StartsWith('>'))
            {
                quote = true;
                break;
            }

            kept.Add(line);
        }

        while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1]))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        if (quote && kept.Count > 0 && kept[^1].TrimEnd().EndsWith(':'))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return string.Join('\n', kept).Trim('\n', ' ');
    }

    /// <summary>Mail domains people use most, to recognize a typing slip in one of them ("gmial.com").</summary>
    private static readonly string[] CommonDomains =
    [
        "gmail.com", "googlemail.com", "outlook.com", "outlook.fr", "hotmail.com", "hotmail.fr", "live.com", "live.fr", "msn.com",
        "yahoo.com", "yahoo.fr", "ymail.com", "icloud.com", "me.com", "mac.com", "aol.com", "gmx.com", "gmx.fr", "gmx.de",
        "protonmail.com", "proton.me", "orange.fr", "wanadoo.fr", "free.fr", "sfr.fr", "neuf.fr", "laposte.net", "bbox.fr",
        "web.de", "t-online.de", "libero.it", "mail.com", "zoho.com", "yandex.com", "tutanota.com",
    ];

    /// <summary>
    /// The same address with its domain corrected, when the domain is one typing slip away from a common one
    /// (a letter missing, added, changed, or two letters swapped). Null when the domain is common, unknown, or
    /// too short to tell a slip from another real domain.
    /// </summary>
    public static string? SuggestAddressFix(string address)
    {
        var at = address?.LastIndexOf('@') ?? -1;
        if (at <= 0 || at == address!.Length - 1)
        {
            return null;
        }

        var domain = address[(at + 1)..].ToLowerInvariant();
        if (domain.Length < 6 || CommonDomains.Contains(domain, StringComparer.Ordinal))
        {
            return null;
        }

        var best = CommonDomains
            .Select(known => (Known: known, Distance: EditDistance(domain, known)))
            .Where(c => c.Distance == 1)
            .Select(c => c.Known)
            .ToList();
        return best.Count == 1 ? address[..(at + 1)] + best[0] : null;
    }

    /// <summary>Edits (insert, delete, replace, swap two neighbours) between two strings (optimal string alignment).</summary>
    private static int EditDistance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1)
        {
            return 2;
        }

        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }

    /// <summary>
    /// The text the user wrote mentions an attachment. Quoted lines ("&gt;"), a forwarded message
    /// ("----------" header) and the signature ("-- ") are not the user's words and are ignored.
    /// </summary>
    public static bool MentionsAttachment(string? ownText)
    {
        if (string.IsNullOrWhiteSpace(ownText))
        {
            return false;
        }

        foreach (var line in ownText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line == "-- " || line == "--" || line.StartsWith("----------", StringComparison.Ordinal))
            {
                break;
            }

            try
            {
                if (!line.StartsWith('>') && AttachmentWords().IsMatch(line))
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // A slow device: the reminder is lost, not the message being sent.
                return false;
            }
        }

        return false;
    }

    private static readonly string[] ReplyPrefixes = ["re", "aw", "sv", "réf", "ref", "antw", "rif", "vs"];
    private static readonly string[] ForwardPrefixes = ["fwd", "fw", "tr", "wg"];

    /// <summary>
    /// Parses "Ada &lt;ada@example.org&gt;, bob@example.org; …" into mailbox addresses. A display name holding
    /// a comma is quoted (RFC 5322), as <see cref="FormatRecipient"/> writes it.
    /// </summary>
    public static RecipientParseResult ParseRecipients(string? text)
    {
        var valid = new List<MailboxAddress>();
        var invalid = new List<string>();
        foreach (var item in SplitRecipientText(text))
        {
            if (TryParseRecipient(item, out var parsed))
            {
                if (!valid.Any(v => v.Address.Equals(parsed.Address, StringComparison.OrdinalIgnoreCase)))
                {
                    valid.Add(parsed);
                }
            }
            else
            {
                invalid.Add(item);
            }
        }

        return new RecipientParseResult(valid, invalid);
    }

    /// <summary>
    /// The recipients of a field, one text each, trimmed, empty ones left out: split on , ; and line breaks
    /// outside quotes and angle brackets.
    /// </summary>
    public static IReadOnlyList<string> SplitRecipientText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : [.. SplitRecipients(text).Select(p => p.Trim()).Where(p => p.Length > 0)];

    /// <summary>
    /// Recipients pasted or written elsewhere: as <see cref="SplitRecipientText"/>, but a name written without
    /// quotes yet holding a comma, as Outlook copies them ("Muller-Klein, Anna - ACME &lt;k@example.org&gt;"),
    /// is put back together: words with no address of their own, just before "name &lt;address&gt;", start its name.
    /// </summary>
    public static IReadOnlyList<string> SplitPastedRecipients(string? text)
    {
        var pieces = SplitRecipientText(text);
        var result = new List<string>(pieces.Count);
        for (var i = 0; i < pieces.Count; i++)
        {
            var end = i;
            while (end < pieces.Count && IsNameOnly(pieces[end]))
            {
                end++;
            }

            if (end > i && end < pieces.Count && IsUnquotedNamedAddress(pieces[end]))
            {
                result.Add(string.Join(", ", pieces.Skip(i).Take(end - i + 1)));
                i = end;
            }
            else
            {
                result.Add(pieces[i]);
            }
        }

        return result;
    }

    /// <summary>One recipient: "address", "Name &lt;address&gt;" or "\"Name, with a comma\" &lt;address&gt;".</summary>
    public static bool TryParseRecipient(string? text, out MailboxAddress address)
    {
        address = null!;
        var item = (text ?? string.Empty).Trim();
        string? name = null;
        var raw = item;
        var open = item.LastIndexOf('<');
        if (open >= 0 && item.EndsWith('>'))
        {
            name = Unquote(item[..open]);
            raw = item[(open + 1)..^1].Trim();
        }

        if (!EmailAddress.TryParse(raw, out var parsed))
        {
            return false;
        }

        address = new MailboxAddress(string.IsNullOrEmpty(name) ? null : name, parsed!.Value);
        return true;
    }

    public static string FormatRecipients(IEnumerable<MailboxAddress> addresses) =>
        string.Join(", ", addresses.Select(FormatRecipient));

    /// <summary>
    /// "Name &lt;address&gt;", the name quoted when it holds a character that would end it (a comma, a
    /// semicolon, a dot, brackets…, RFC 5322 "specials"), so that it reads back as one recipient.
    /// </summary>
    public static string FormatRecipient(MailboxAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (string.IsNullOrWhiteSpace(address.Name))
        {
            return address.Address;
        }

        var name = address.Name.Trim();
        return name.AsSpan().IndexOfAny(NameSpecials) >= 0
            ? $"\"{name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\" <{address.Address}>"
            : $"{name} <{address.Address}>";
    }

    private static readonly System.Buffers.SearchValues<char> NameSpecials = System.Buffers.SearchValues.Create("()<>[]:;@\\,.\"");

    private static readonly System.Buffers.SearchValues<char> AddressMarks = System.Buffers.SearchValues.Create("@<>\"");

    private static bool IsNameOnly(string piece) => piece.AsSpan().IndexOfAny(AddressMarks) < 0;

    private static bool IsUnquotedNamedAddress(string piece) =>
        !piece.StartsWith('"') && piece.EndsWith('>') && piece.IndexOf('<', StringComparison.Ordinal) > 0 && TryParseRecipient(piece, out _);

    /// <summary>A display name without its quotes and escapes.</summary>
    private static string Unquote(string text)
    {
        var name = text.Trim();
        if (name.Length >= 2 && name[0] == '"' && name[^1] == '"')
        {
            var builder = new StringBuilder(name.Length);
            for (var i = 1; i < name.Length - 1; i++)
            {
                if (name[i] == '\\' && i + 1 < name.Length - 1)
                {
                    i++;
                }

                builder.Append(name[i]);
            }

            return builder.ToString().Trim();
        }

        return name.Trim('"').Trim();
    }

    public static string ReplySubject(string subject) => Prefixed(subject, "Re: ", ReplyPrefixes);

    public static string ForwardSubject(string subject) => Prefixed(subject, "Fwd: ", ForwardPrefixes);

    /// <summary>Recipients of a reply: the sender, plus everyone else for "reply all", never ourselves.</summary>
    public static (IReadOnlyList<MailboxAddress> To, IReadOnlyList<MailboxAddress> Cc) ReplyRecipients(
        MailboxAddress? from,
        IReadOnlyList<MailboxAddress> to,
        IReadOnlyList<MailboxAddress> cc,
        string ownAddress,
        bool replyAll)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(cc);
        bool IsOwn(MailboxAddress a) => a.Address.Equals(ownAddress, StringComparison.OrdinalIgnoreCase);

        var primary = from is not null && !IsOwn(from) ? [from] : to.Where(a => !IsOwn(a)).Take(1).ToList();
        if (!replyAll)
        {
            return (primary, []);
        }

        var seen = new HashSet<string>(primary.Select(a => a.Address), StringComparer.OrdinalIgnoreCase);
        var others = to.Concat(cc).Where(a => !IsOwn(a) && seen.Add(a.Address)).ToList();
        return (primary, others);
    }

    /// <summary>Attribute marking the quoted original in a formatted body: the editor shows it as is, outside the editable text.</summary>
    public const string QuoteMarker = "data-shirmail-quote";

    /// <summary>
    /// Formatted quote of a message for a reply or a forward: an empty paragraph to write in, then the
    /// header line and the original HTML (already sanitized at reception) or its text, in a quote block
    /// marked with <see cref="QuoteMarker"/> so the editor keeps it intact.
    /// </summary>
    public static string QuoteHtml(string headerLine, string? originalHtml, string originalText)
    {
        ArgumentNullException.ThrowIfNull(headerLine);
        ArgumentNullException.ThrowIfNull(originalText);
        var quoted = string.IsNullOrWhiteSpace(originalHtml)
            ? string.Join(string.Empty, originalText.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n").Select(p => $"<p>{TextToHtml(p)}</p>"))
            : originalHtml;
        return $"<p></p><div {QuoteMarker}=\"\"><p>{TextToHtml(headerLine)}</p>"
            + $"<blockquote style=\"margin: 0 0 0 4px; padding-left: 12px; border-left: 2px solid #DADCE0\">{quoted}</blockquote></div>";
    }

    /// <summary>Marks the signature block in a formatted body.</summary>
    public const string SignatureMarker = "data-shirmail-signature";

    /// <summary>
    /// A signature for a plain-text body, after the "-- " separator line of RFC 3676, so that mail
    /// programs recognize it (and leave it out when quoting). Empty when there is none.
    /// </summary>
    public static string SignatureText(string? signature) =>
        string.IsNullOrWhiteSpace(signature) ? string.Empty : "\n\n-- \n" + signature.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n');

    /// <summary>The same signature for a formatted body: escaped text, line breaks kept. Empty when there is none.</summary>
    public static string SignatureHtml(string? signature) =>
        string.IsNullOrWhiteSpace(signature)
            ? string.Empty
            : $"<p></p><div {SignatureMarker}=\"\"><p>-- <br>{TextToHtml(signature.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n'))}</p></div>";

    /// <summary>
    /// The signature of a formatted body: the formatted one (<paramref name="html"/>, cleaned by
    /// <see cref="CleanSignatureHtml"/>) when there is one, else the text one. Empty when there is none.
    /// </summary>
    public static string SignatureHtml(string? text, string? html)
    {
        var formatted = CleanSignatureHtml(html);
        return formatted.Length == 0 ? SignatureHtml(text) : $"<p></p><div {SignatureMarker}=\"\">{formatted}</div>";
    }

    /// <summary>
    /// A formatted signature as kept and sent: no script, style, frame or form; no event handler or script link;
    /// images only inside the signature (data: PNG, JPEG, GIF or WebP, sent within the message), any other image
    /// left out. Empty when nothing visible remains.
    /// </summary>
    public static string CleanSignatureHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var cleaned = DangerousBlock().Replace(html, string.Empty);
        cleaned = DangerousTag().Replace(cleaned, string.Empty);
        cleaned = EventAttribute().Replace(cleaned, string.Empty);
        cleaned = ScriptLink().Replace(cleaned, "${name}=\"#\"");
        cleaned = ImageTag().Replace(cleaned, m => EmbeddedImage().IsMatch(m.Value) ? m.Value : string.Empty);
        var visible = HtmlTag().Replace(cleaned, " ").Replace("&nbsp;", " ", StringComparison.OrdinalIgnoreCase);
        return string.IsNullOrWhiteSpace(visible) && !cleaned.Contains("<img", StringComparison.OrdinalIgnoreCase) ? string.Empty : cleaned.Trim();
    }

    [GeneratedRegex(@"<(script|style|iframe|object|embed|form|template)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DangerousBlock();

    [GeneratedRegex(@"</?(script|style|iframe|object|embed|form|template|link|meta|base|input|button|textarea|select)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DangerousTag();

    [GeneratedRegex(@"\s+on[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex EventAttribute();

    [GeneratedRegex(@"(?<name>href|src|action|formaction)\s*=\s*(?<quote>[""']?)\s*(?:javascript|vbscript|data:text)[^""'>]*\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptLink();

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImageTag();

    [GeneratedRegex(@"\bsrc\s*=\s*([""'])data:image/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=\s]+\1", RegexOptions.IgnoreCase)]
    private static partial Regex EmbeddedImage();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTag();

    /// <summary>The words of some HTML, without tags, entities decoded, spaces collapsed (to recognise a block the editor rewrote).</summary>
    private static string VisibleText(string html) =>
        string.Join(' ', System.Net.WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Where the marked signature block (its whole div, nested divs included) is in a formatted body; null when absent.</summary>
    internal static (int Start, int Length)? SignatureBlock(string html)
    {
        var marker = html.IndexOf(SignatureMarker, StringComparison.OrdinalIgnoreCase);
        var start = marker < 0 ? -1 : html.LastIndexOf("<div", marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0 || html.IndexOf('>', start) is var open && (open < 0 || open < marker))
        {
            return null;
        }

        var depth = 0;
        foreach (Match tag in DivTag().Matches(html, start))
        {
            depth += tag.Value[1] == '/' ? -1 : 1;
            if (depth == 0)
            {
                return (start, tag.Index + tag.Length - start);
            }
        }

        return null;
    }

    [GeneratedRegex(@"</?div\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DivTag();

    /// <summary>
    /// The plain-text body once the message goes out from another account: the previous signature, when it is
    /// still in the body, gives way to the new one (<paramref name="newSignature"/> empty: it is removed);
    /// otherwise the new one is added once, below a new message (<paramref name="atEnd"/>) or above the quoted
    /// message of a reply or a forward. Signatures as <see cref="SignatureText"/> writes them.
    /// </summary>
    public static string SwapSignatureText(string body, string oldSignature, string newSignature, bool atEnd)
    {
        body ??= string.Empty;
        if (!string.IsNullOrEmpty(oldSignature) && body.Contains(oldSignature, StringComparison.Ordinal))
        {
            return body.Replace(oldSignature, newSignature, StringComparison.Ordinal);
        }

        return !string.IsNullOrEmpty(newSignature) && !body.Contains(newSignature, StringComparison.Ordinal)
            ? atEnd ? body.TrimEnd() + newSignature : newSignature + body
            : body;
    }

    /// <summary>
    /// <see cref="SwapSignatureText"/> for a formatted body, with signatures as <see cref="SignatureHtml"/> writes
    /// them; the body is returned unchanged (the same instance) when nothing had to change.
    /// </summary>
    public static string SwapSignatureHtml(string html, string oldSignature, string newSignature, bool atEnd)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (!string.IsNullOrEmpty(oldSignature) && html.Contains(oldSignature, StringComparison.Ordinal))
        {
            return html.Replace(oldSignature, newSignature, StringComparison.Ordinal);
        }

        // The editor rewrites the HTML it shows: the signature is then found by its marked block.
        if (!string.IsNullOrEmpty(oldSignature) && SignatureBlock(html) is { } block
            && string.Equals(VisibleText(html.Substring(block.Start, block.Length)), VisibleText(oldSignature), StringComparison.Ordinal)
            && (newSignature.Length == 0 || !html.Contains(newSignature, StringComparison.Ordinal)))
        {
            var replacement = newSignature.StartsWith("<p></p>", StringComparison.Ordinal) ? newSignature[7..] : newSignature;
            return string.Concat(html.AsSpan(0, block.Start), replacement, html.AsSpan(block.Start + block.Length));
        }

        return !string.IsNullOrEmpty(newSignature) && !html.Contains(newSignature, StringComparison.Ordinal)
            ? atEnd ? html + newSignature : newSignature + html
            : html;
    }

    /// <summary>
    /// A recipient field where the address <paramref name="typed"/> becomes <paramref name="fixedAddress"/>
    /// wherever it stands as a whole address (any case), never inside a longer one ("bob@gmial.com" is not
    /// touched in "jimbob@gmial.com" or "bob@gmial.com.au").
    /// </summary>
    public static string ReplaceAddress(string field, string typed, string fixedAddress)
    {
        ArgumentNullException.ThrowIfNull(fixedAddress);
        if (string.IsNullOrEmpty(field) || string.IsNullOrEmpty(typed))
        {
            return field ?? string.Empty;
        }

        return Regex.Replace(
            field,
            @"(?<![\w.+-])" + Regex.Escape(typed) + @"(?![\w.-])",
            fixedAddress.Replace("$", "$$", StringComparison.Ordinal),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(200));
    }

    /// <summary>Escapes text for HTML, keeping its line breaks.</summary>
    public static string TextToHtml(string text) =>
        System.Net.WebUtility.HtmlEncode(text ?? string.Empty).Replace("\n", "<br>", StringComparison.Ordinal);

    /// <summary>Quotes a message body with "&gt; " under a header line provided by the presentation.</summary>
    public static string Quote(string headerLine, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var builder = new StringBuilder().Append("\n\n").Append(headerLine).Append('\n');
        foreach (var line in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            builder.Append(line.StartsWith('>') ? ">" : "> ").Append(line).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// References header of a reply: the parent's references (oldest first) followed by the parent
    /// Message-ID, each once and written "&lt;id&gt;", whether or not they came with angle brackets.
    /// </summary>
    public static IReadOnlyList<string> ReplyReferences(IReadOnlyList<string> parentReferences, string? parentMessageId)
    {
        ArgumentNullException.ThrowIfNull(parentReferences);
        var result = new List<string>();
        foreach (var reference in parentReferences.Append(parentMessageId))
        {
            if (ConversationRules.NormalizeMessageId(reference) is { } id && !result.Contains($"<{id}>", StringComparer.Ordinal))
            {
                result.Add($"<{id}>");
            }
        }

        // Keep the header bounded (RFC 5322 recommends trimming long chains).
        return result.Count > 20 ? [result[0], .. result.TakeLast(19)] : result;
    }

    /// <summary>A globally unique Message-ID using the sender's domain.</summary>
    public static string NewMessageId(string senderAddress)
    {
        var domain = senderAddress?.Split('@').LastOrDefault();
        return $"<{Guid.NewGuid():N}@{(string.IsNullOrWhiteSpace(domain) ? "shirmail.invalid" : domain)}>";
    }

    /// <summary>
    /// The subject with <paramref name="prefix"/>, unless it already starts with one of <paramref name="known"/>,
    /// however written: any case, a space before the colon ("RE : ", "TR : "), a counter ("Re[2]:").
    /// </summary>
    private static string Prefixed(string subject, string prefix, string[] known)
    {
        var trimmed = (subject ?? string.Empty).Trim();
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && colon <= 12)
        {
            var head = trimmed[..colon].Trim();
            var counter = head.IndexOfAny(['[', '(']);
            if (counter > 0)
            {
                head = head[..counter].Trim();
            }

            if (known.Contains(head.ToLowerInvariant(), StringComparer.Ordinal))
            {
                return trimmed;
            }
        }

        return prefix + trimmed;
    }

    private static IEnumerable<string> SplitRecipients(string text)
    {
        // Split on , ; and line breaks outside quotes and angle brackets.
        var current = new StringBuilder();
        var inQuotes = false;
        var inAngle = false;
        var escaped = false;
        foreach (var c in text)
        {
            if (escaped)
            {
                escaped = false;
                current.Append(c);
                continue;
            }

            switch (c)
            {
                case '\\' when inQuotes:
                    escaped = true;
                    break;
                case '"':
                    inQuotes = !inQuotes;
                    break;
                case '<' when !inQuotes:
                    inAngle = true;
                    break;
                case '>' when !inQuotes:
                    inAngle = false;
                    break;
                case ',' or ';' or '\n' or '\r' when !inQuotes && !inAngle:
                    yield return current.ToString();
                    current.Clear();
                    continue;
            }

            current.Append(c);
        }

        yield return current.ToString();
    }
}
