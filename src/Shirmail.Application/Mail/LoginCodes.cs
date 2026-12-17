// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Shirmail.Application.Mail;

/// <summary>
/// Finds the sign-in or verification code of the message being read, from its subject and visible text only: local,
/// deterministic, no network. A code is 4 to 8 digits (leading zeros kept), possibly in two groups split by a space or a
/// hyphen, with an explicit word of verification or sign-in near it, in any of the languages Shirmail ships. A number
/// alone is never enough; links, quoted and forwarded parts, signatures, dates, times, amounts, phone numbers, order or
/// tracking numbers are left out; two different codes give none. When in doubt, nothing is found.
/// </summary>
public static partial class LoginCodes
{
    /// <summary>Longer texts are read up to here: a sign-in code is near the top of its message.</summary>
    public const int MaxTextLength = 20_000;

    // How far (in characters, on the same line or the lines just before) a word of sign-in can be from its code.
    private const int Reach = 80;

    // Words that say "this number signs you in", by language. Matched without case or accents, on word boundaries.
    private static readonly string[] Keywords =
    [
        // English
        "verification code", "security code", "login code", "log-in code", "sign-in code", "sign in code", "signin code",
        "one-time code", "one time code", "one-time password", "one time password", "one-time passcode", "passcode",
        "authentication code", "confirmation code", "access code", "2fa code", "two-factor code", "otp", "2fa", "mfa code",
        "code to sign in", "code to log in", "code to verify",

        // French
        "code de verification", "code de connexion", "code de securite", "code d'authentification", "code de confirmation",
        "code a usage unique", "mot de passe a usage unique", "code d'acces", "code de validation", "code d'identification",

        // German
        "bestatigungscode", "verifizierungscode", "verifikationscode", "anmeldecode", "sicherheitscode", "einmalcode",
        "einmalpasswort", "einmal-code", "authentifizierungscode", "zugangscode", "login-code", "anmelde-code",

        // Spanish
        "codigo de verificacion", "codigo de seguridad", "codigo de inicio de sesion", "codigo de acceso",
        "codigo de confirmacion", "codigo de un solo uso", "contrasena de un solo uso", "codigo de autenticacion",

        // Italian
        "codice di verifica", "codice di sicurezza", "codice di accesso", "codice di conferma", "codice monouso",
        "password monouso", "codice di autenticazione", "codice otp", "codice di login",

        // Portuguese
        "codigo de verificacao", "codigo de seguranca", "codigo de login", "codigo de confirmacao",
        "codigo de autenticacao", "senha de uso unico", "codigo de uso unico",

        // Dutch
        "verificatiecode", "beveiligingscode", "inlogcode", "aanmeldcode", "bevestigingscode", "toegangscode",
        "eenmalige code", "authenticatiecode",

        // Polish
        "kod weryfikacyjny", "kod bezpieczenstwa", "kod logowania", "kod dostepu", "kod potwierdzajacy",
        "kod jednorazowy", "haslo jednorazowe", "kod uwierzytelniajacy",
    ];

    // Words that make a nearby number something else: an offer, an order, an invoice, a parcel, a phone, an amount.
    private static readonly string[] NotCodes =
    [
        "promo", "coupon", "discount", "voucher", "gift card", "order", "invoice", "tracking", "parcel", "package",
        "reference", "ref", "phone", "tel", "fax", "total", "amount", "price", "account number", "customer number",
        "code promo", "reduction", "commande", "facture", "colis", "suivi", "telephone", "montant", "prix", "numero de client",
        "gutschein", "rabatt", "bestellung", "rechnung", "paket", "sendung", "telefon", "betrag", "preis", "kundennummer",
        "descuento", "cupon", "pedido", "factura", "paquete", "seguimiento", "telefono", "importe", "precio",
        "sconto", "buono", "ordine", "fattura", "pacco", "spedizione", "importo", "prezzo",
        "desconto", "cupom", "encomenda", "fatura", "pacote", "rastreamento", "valor", "preco",
        "korting", "kortingscode", "bestelling", "factuur", "pakket", "bedrag", "prijs",
        "rabat", "kupon", "zamowienie", "faktura", "paczka", "przesylka", "telefon", "kwota", "cena",
    ];

    // Lines from here on are an earlier message (quoted, forwarded) or a signature: not read.
    private static readonly string[] EndMarkers =
    [
        "-----original message-----", "---------- forwarded message", "begin forwarded message", "-------- message d'origine",
        "-------- message transfere", "debut du message reexpedie", "-------- weitergeleitete nachricht", "-------- urspruengliche nachricht",
        "-------- mensaje original", "-------- mensaje reenviado", "-------- messaggio originale", "-------- messaggio inoltrato",
        "-------- mensagem original", "-------- mensagem encaminhada", "-------- oorspronkelijk bericht", "-------- doorgestuurd bericht",
        "-------- oryginalna wiadomosc", "-------- przekazana wiadomosc",
    ];

    /// <summary>
    /// The code of this message, digits only (leading zeros kept), or null. <paramref name="html"/> is used only when there
    /// is no text: its visible text is read, hidden elements and attributes left out.
    /// </summary>
    public static string? Find(string? subject, string? text, string? html = null)
    {
        var body = string.IsNullOrWhiteSpace(text) && !string.IsNullOrEmpty(html) ? VisibleText(html) : text ?? string.Empty;
        if (body.Length > MaxTextLength)
        {
            body = body[..MaxTextLength];
        }

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(subject))
        {
            lines.Add(subject.Trim());
        }

        lines.AddRange(ReadableLines(body));
        var folded = lines.ConvertAll(Fold);
        var titled = folded.ConvertAll(f => FindKeywords(f).Count > 0);
        var subjectHasKeyword = !string.IsNullOrWhiteSpace(subject) && titled[0];

        var found = new HashSet<string>(StringComparer.Ordinal);
        var previous = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var alone = lines[i].Trim();
            foreach (var (code, index, length) in Candidates(lines[i]))
            {
                // The word is beside the code, or the code stands alone under a line that names it, or under a subject that does.
                var named = Near(folded[i], index, length, Keywords, Reach)
                    || (previous >= 0 && titled[previous] && alone.Length <= length + 12)
                    || (subjectHasKeyword && i > 0 && alone.Length == length);
                if (named && !NearAfter(folded[i], index, length, NotCodes, 30))
                {
                    found.Add(code);
                }
            }

            if (alone.Length > 0)
            {
                previous = i;
            }
        }

        // One code (said once or several times): that one. Two different ones: none, rather than the wrong one.
        return found.Count == 1 ? found.First() : null;
    }

    /// <summary>The lines of the message's own text: up to an earlier message, a forward or a signature; quotes, links and addresses removed.</summary>
    private static IEnumerable<string> ReadableLines(string body)
    {
        foreach (var raw in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            var folded = Fold(line).Trim();
            if (line == "--" || line == "-- " || EndMarkers.Any(m => folded.StartsWith(m, StringComparison.Ordinal)) || IsReplyHeader(folded))
            {
                yield break;
            }

            if (line.TrimStart().StartsWith('>'))
            {
                continue;
            }

            yield return Links().Replace(line, " ");
        }
    }

    // "On Monday, Ada wrote:", "Le 3 mars, Ada a écrit :", "Am … schrieb …:", "El … escribió:", "Il … ha scritto:", "Em … escreveu:", "Op … schreef …:", "W dniu … napisał:".
    private static bool IsReplyHeader(string folded) =>
        folded.EndsWith(':') && (folded.Contains(" wrote", StringComparison.Ordinal) || folded.Contains("a ecrit", StringComparison.Ordinal)
            || folded.Contains("schrieb", StringComparison.Ordinal) || folded.Contains("escribio", StringComparison.Ordinal)
            || folded.Contains("ha scritto", StringComparison.Ordinal) || folded.Contains("escreveu", StringComparison.Ordinal)
            || folded.Contains("schreef", StringComparison.Ordinal) || folded.Contains("napisal", StringComparison.Ordinal));

    private static IEnumerable<(string Code, int Index, int Length)> Candidates(string line)
    {
        foreach (Match match in Number().Matches(line))
        {
            var digits = string.Concat(match.Value.Where(char.IsAsciiDigit));
            if (digits.Length is < 4 or > 8)
            {
                continue;
            }

            // A year alone ("2026") or a time, date, amount, percentage or longer number around it: not a code.
            var before = match.Index > 0 ? line[match.Index - 1] : ' ';
            var after = match.Index + match.Length < line.Length ? line[match.Index + match.Length] : ' ';
            if ("€$£¥%:/.,+#".Contains(after, StringComparison.Ordinal) && !(after is '.' or ',' && (match.Index + match.Length + 1 >= line.Length || !char.IsAsciiDigit(line[match.Index + match.Length + 1])))
                || "€$£¥:/+#".Contains(before, StringComparison.Ordinal)
                || (before is '.' or ',' && match.Index > 1 && char.IsAsciiDigit(line[match.Index - 2])))
            {
                continue;
            }

            if (digits.Length == 4 && digits[0] is '1' or '2' && int.Parse(digits, CultureInfo.InvariantCulture) is >= 1900 and <= 2100 && !match.Value.Contains(' ', StringComparison.Ordinal))
            {
                continue;
            }

            yield return (digits, match.Index, match.Length);
        }
    }

    // Digits not glued to letters or other digits: 4–8 together, or two groups of 2–4 split by one space or hyphen.
    [GeneratedRegex(@"(?<![\p{L}\p{N}_\-])(?:\d{2,4}[ \-]\d{2,4}|\d{4,8})(?![\p{L}\p{N}_]|[ \-]\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"(?:https?://|www\.)\S+|\S+@\S+\.\S+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Links();

    // A word of sign-in before the code ("Your code is 123456") or just after it ("123456 is your code").
    private static bool Near(string folded, int index, int length, string[] words, int reach)
    {
        var window = folded[Math.Max(0, index - reach)..Math.Min(folded.Length, index + length + 40)];
        return words.Any(w => ContainsWord(window, w));
    }

    // A word that gives the number another meaning, around it ("Order 123456", "123456 (invoice)").
    private static bool NearAfter(string folded, int index, int length, string[] words, int reach)
    {
        var window = folded[Math.Max(0, index - reach)..Math.Min(folded.Length, index + length + reach)];
        return words.Any(w => ContainsWord(window, w));
    }

    private static List<string> FindKeywords(string folded) => [.. Keywords.Where(k => ContainsWord(folded, k))];

    private static bool ContainsWord(string text, string word)
    {
        var at = 0;
        while ((at = text.IndexOf(word, at, StringComparison.Ordinal)) >= 0)
        {
            var startOk = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
            var endAt = at + word.Length;
            var endOk = endAt >= text.Length || !char.IsLetterOrDigit(text[endAt]);
            if (startOk && endOk)
            {
                return true;
            }

            at++;
        }

        return false;
    }

    /// <summary>Lower case, without accents, with ’ as ', so that every spelling of a word matches (same length as the input).</summary>
    private static string Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var lower = char.ToLowerInvariant(c);
            var decomposed = lower.ToString().Normalize(NormalizationForm.FormD);
            var plain = decomposed.FirstOrDefault(d => CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark);
            builder.Append(lower switch
            {
                '’' or '‘' => '\'',
                'ł' => 'l',
                'ß' => 's',
                'ø' => 'o',
                _ => plain == default ? lower : plain,
            });
        }

        return builder.ToString();
    }

    /// <summary>The text a reader sees in sanitized HTML: no tags, no attributes, nothing hidden, no style or script.</summary>
    public static string VisibleText(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var text = new StringBuilder();
        var hiddenDepth = 0;
        var stack = new Stack<(string Name, bool Hidden)>();
        var at = 0;
        var limit = Math.Min(html.Length, MaxTextLength * 5);
        while (at < limit)
        {
            var open = html.IndexOf('<', at);
            if (open < 0 || open >= limit)
            {
                if (hiddenDepth == 0)
                {
                    text.Append(System.Net.WebUtility.HtmlDecode(html[at..limit]));
                }

                break;
            }

            if (hiddenDepth == 0 && open > at)
            {
                text.Append(System.Net.WebUtility.HtmlDecode(html[at..open]));
            }

            var close = html.IndexOf('>', open);
            if (close < 0)
            {
                break;
            }

            var tag = html[(open + 1)..close];
            at = close + 1;
            if (tag.StartsWith('!') || tag.StartsWith('?'))
            {
                continue;
            }

            var closing = tag.StartsWith('/');
            var name = TagName().Match(closing ? tag[1..] : tag).Value.ToLowerInvariant();
            if (name.Length == 0)
            {
                continue;
            }

            if (name is "br" or "p" or "div" or "tr" or "li" or "h1" or "h2" or "h3" or "h4" or "td" or "table" or "blockquote")
            {
                text.Append('\n');
            }

            if (closing)
            {
                while (stack.Count > 0)
                {
                    var (top, hidden) = stack.Pop();
                    if (hidden)
                    {
                        hiddenDepth--;
                    }

                    if (top == name)
                    {
                        break;
                    }
                }

                continue;
            }

            if (tag.EndsWith('/') || name is "br" or "img" or "hr" or "meta" or "link" or "input" or "wbr" or "col" or "source")
            {
                continue;
            }

            // Quoted earlier messages and anything not shown are not read.
            var hide = name is "script" or "style" or "head" or "title" or "template" or "blockquote" or "noscript"
                || HiddenAttribute().IsMatch(tag);
            if (hide)
            {
                hiddenDepth++;
            }

            stack.Push((name, hide));
        }

        return text.ToString();
    }

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9]*", RegexOptions.CultureInvariant)]
    private static partial Regex TagName();

    [GeneratedRegex(@"\shidden(\s|=|$)|aria-hidden\s*=\s*[""']?true|display\s*:\s*none|visibility\s*:\s*hidden|font-size\s*:\s*0(px|pt|em|%)?\s*[;""']|opacity\s*:\s*0(\.0+)?\s*[;""']|max-height\s*:\s*0(px)?\s*[;""']|class\s*=\s*[""'][^""']*(gmail_quote|moz-cite-prefix)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HiddenAttribute();
}
