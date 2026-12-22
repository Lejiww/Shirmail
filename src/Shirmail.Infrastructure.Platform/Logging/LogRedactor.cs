// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.RegularExpressions;

namespace Shirmail.Infrastructure.Platform.Logging;

/// <summary>Defence in depth: masks e-mail addresses and credential-looking pairs in log lines.</summary>
public static partial class LogRedactor
{
    /// <summary>Written in place of a line that could not be checked in time.</summary>
    internal const string Withheld = "<line withheld: not checked in time>";

    public static string Redact(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        return Checked(message, m => SecretPattern().Replace(EmailPattern().Replace(m, "<email>"), s => s.Groups["key"].Value + "=<redacted>"));
    }

    /// <summary>
    /// A slow device (the first line of a start, on a phone) may not check a line in time: the line is left out, as it
    /// may hold an address, and Shirmail goes on.
    /// </summary>
    internal static string Checked(string message, Func<string, string> redact)
    {
        try
        {
            return redact(message);
        }
        catch (RegexMatchTimeoutException)
        {
            return Withheld;
        }
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<key>password|passwd|pwd|token|secret|authorization)\s*[=:]\s*\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex SecretPattern();
}
