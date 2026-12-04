// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json;

namespace Shirmail.Desktop.Localization;

/// <summary>A translated value: plain text, or plural forms keyed by CLDR category.</summary>
public sealed record LocalizedValue(string? Text, IReadOnlyDictionary<string, string>? PluralForms)
{
    public static readonly IReadOnlySet<string> PluralCategories =
        new HashSet<string>(StringComparer.Ordinal) { "zero", "one", "two", "few", "many", "other" };
}

/// <summary>Description of a language offered in the Language setting.</summary>
public sealed record LanguageInfo(string Code, string Name, string NativeName);

/// <summary>
/// One parsed <c>languages/&lt;code&gt;.json</c> file. Files are untrusted input:
/// size is bounded and values are kept as plain text, never interpreted.
/// </summary>
public sealed class LanguageFile
{
    public const int MaxBytes = 1024 * 1024;
    public const string MetaKey = "$meta";

    private LanguageFile(LanguageInfo info, CultureInfo culture, IReadOnlyDictionary<string, LocalizedValue> entries)
    {
        Info = info;
        Culture = culture;
        Entries = entries;
    }

    public LanguageInfo Info { get; }

    public CultureInfo Culture { get; }

    public IReadOnlyDictionary<string, LocalizedValue> Entries { get; }

    /// <summary>Parses a language file; returns null with a non-sensitive reason when it is invalid.</summary>
    public static LanguageFile? TryParse(byte[] utf8Json, string expectedCode, out string? error)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        error = null;
        if (utf8Json.Length > MaxBytes)
        {
            error = "file too large";
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                utf8Json,
                new JsonDocumentOptions { MaxDepth = 8, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            error = "invalid JSON";
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(MetaKey, out var meta)
                || meta.ValueKind != JsonValueKind.Object)
            {
                error = "missing $meta";
                return null;
            }

            var code = GetString(meta, "code");
            var nativeName = GetString(meta, "nativeName");
            var name = GetString(meta, "name") ?? nativeName;
            if (code is null || nativeName is null || name is null
                || !string.Equals(code, expectedCode, StringComparison.OrdinalIgnoreCase))
            {
                error = "invalid $meta";
                return null;
            }

            CultureInfo culture;
            try
            {
                culture = CultureInfo.GetCultureInfo(code, predefinedOnly: true);
            }
            catch (CultureNotFoundException)
            {
                error = "unknown culture";
                return null;
            }

            var entries = new Dictionary<string, LocalizedValue>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals(MetaKey))
                {
                    continue;
                }

                var value = ParseValue(property.Value);
                if (value is not null)
                {
                    entries[property.Name] = value;
                }
            }

            return new LanguageFile(new LanguageInfo(code, name, nativeName), culture, entries);
        }
    }

    /// <summary>Returns a copy where entries of <paramref name="overlay"/> replace ours key by key.</summary>
    public LanguageFile MergeWith(LanguageFile overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        var merged = new Dictionary<string, LocalizedValue>(Entries, StringComparer.Ordinal);
        foreach (var (key, value) in overlay.Entries)
        {
            merged[key] = value;
        }

        return new LanguageFile(overlay.Info, Culture, merged);
    }

    /// <summary>
    /// The text a translation may hold, or null when nothing visible is left. Characters that make text read
    /// differently than it shows are removed: direction overrides, embeddings and isolates, zero-width spaces,
    /// byte-order marks and control characters other than line feed and tab. Marks real scripts need (LRM, RLM,
    /// ZWJ, ZWNJ) stay. An empty text is kept as empty: the localizer shows English instead, unless English itself
    /// is empty on purpose.
    /// </summary>
    internal static string? Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            var hidden = c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '​' or '﻿'
                || (char.IsControl(c) && c is not '\n' and not '\t');
            if (!hidden)
            {
                builder.Append(c);
            }
        }

        return string.IsNullOrWhiteSpace(builder.ToString()) ? null : builder.ToString();
    }

    private static LocalizedValue? ParseValue(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            return new LocalizedValue(Clean(element.GetString()) ?? string.Empty, null);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var forms = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var form in element.EnumerateObject())
        {
            if (LocalizedValue.PluralCategories.Contains(form.Name) && form.Value.ValueKind == JsonValueKind.String
                && Clean(form.Value.GetString()) is { } text)
            {
                forms[form.Name] = text;
            }
        }

        return forms.ContainsKey("other") ? new LocalizedValue(null, forms) : null;
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;
}
