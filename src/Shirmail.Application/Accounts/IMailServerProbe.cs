// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>
/// Opens a secured, authenticated session with a server and closes it immediately.
/// Implementations must validate TLS certificates (accepting only an explicitly pinned certificate
/// as an exception) and must not log credentials. Cancellation through
/// <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/>; every
/// other failure is reported as a <see cref="ProbeResult"/>.
/// </summary>
public interface IMailServerProbe
{
    Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken);

    Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken);
}
