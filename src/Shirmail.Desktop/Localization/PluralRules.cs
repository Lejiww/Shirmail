// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Localization;

/// <summary>Minimal CLDR cardinal plural rules for integer counts; "other" is always the fallback.</summary>
internal static class PluralRules
{
    public static string Category(string languageCode, long count)
    {
        var language = languageCode.Split('-', 2)[0].ToLowerInvariant();
        var n = Math.Abs(count);
        return language switch
        {
            "fr" => n is 0 or 1 ? "one" : (n % 1_000_000 == 0 ? "many" : "other"),
            "pt" when !languageCode.Equals("pt-PT", StringComparison.OrdinalIgnoreCase) => n is 0 or 1 ? "one" : "other",
            "ja" or "zh" or "ko" or "vi" or "th" or "id" or "ms" or "tr" => "other",
            "ru" or "uk" or "be" => EastSlavic(n),
            "pl" => n == 1 ? "one" : (IsFew(n) ? "few" : "many"),
            "cs" or "sk" => n == 1 ? "one" : (n is >= 2 and <= 4 ? "few" : "other"),
            "ar" => Arabic(n),
            _ => n == 1 ? "one" : "other",
        };
    }

    private static bool IsFew(long n) => n % 10 is >= 2 and <= 4 && (n % 100 < 12 || n % 100 > 14);

    private static string EastSlavic(long n)
    {
        if (n % 10 == 1 && n % 100 != 11)
        {
            return "one";
        }

        return IsFew(n) ? "few" : "many";
    }

    private static string Arabic(long n) => n switch
    {
        0 => "zero",
        1 => "one",
        2 => "two",
        _ when n % 100 is >= 3 and <= 10 => "few",
        _ when n % 100 >= 11 => "many",
        _ => "other",
    };
}
