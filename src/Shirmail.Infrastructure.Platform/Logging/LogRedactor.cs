// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.RegularExpressions;

namespace Shirmail.Infrastructure.Platform.Logging;

/// <summary>Defence in depth: masks e-mail addresses and credential-looking pairs in log lines.</summary>
public static partial class LogRedactor
{
    public static string Redact(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        var redacted = EmailPattern().Replace(message, "<email>");
        return SecretPattern().Replace(redacted, m => m.Groups["key"].Value + "=<redacted>");
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<key>password|passwd|pwd|token|secret|authorization)\s*[=:]\s*\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex SecretPattern();
}
