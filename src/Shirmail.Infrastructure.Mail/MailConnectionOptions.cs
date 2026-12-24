// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Infrastructure.Mail;

public sealed class MailConnectionOptions
{
    /// <summary>Upper bound for connect + TLS + authentication of a single server.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Upper bound for one IMAP command sequence (list, fetch page, download body).</summary>
    public TimeSpan OperationTimeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Once a wait for new mail is over, a server that says nothing for this long is no longer there.</summary>
    public TimeSpan IdleAnswerTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Slowest transfer still waited for (bytes per second): a large message or attachment gets
    /// <see cref="OperationTimeout"/> plus the time to move its bytes at this pace. A silent connection is
    /// cut sooner anyway by the inactivity timeout of the client.
    /// </summary>
    public long MinimumBytesPerSecond { get; init; } = 32 * 1024;

    /// <summary>Upper bound for a transfer of <paramref name="bytes"/> bytes (send or download).</summary>
    public TimeSpan TransferTimeout(long bytes) =>
        OperationTimeout + TimeSpan.FromSeconds(Math.Max(0, bytes) / (double)Math.Max(1, MinimumBytesPerSecond));
}
