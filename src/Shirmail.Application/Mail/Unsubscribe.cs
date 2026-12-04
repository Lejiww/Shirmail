// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>Sends the one-click unsubscribe request of RFC 8058 (an HTTPS POST, nothing opened, no cookie).</summary>
public interface IOneClickUnsubscriber
{
    Task<bool> PostAsync(Uri url, CancellationToken cancellationToken);
}

public enum UnsubscribeWay
{
    /// <summary>RFC 8058: an HTTPS request, done at once.</summary>
    OneClick,

    /// <summary>An email to the list's address (sent from the account, once confirmed).</summary>
    Mail,

    /// <summary>A page of the sender, opened in the browser (once confirmed).</summary>
    Web,

    None,
}

/// <summary>The ways a mailing list offers to leave it, read from its List-Unsubscribe header.</summary>
public sealed record UnsubscribeOptions(Uri? OneClick, string? MailTo, string? MailSubject, Uri? Web)
{
    /// <summary>The best way: one click, else an email, else a web page.</summary>
    public UnsubscribeWay Best => OneClick is not null ? UnsubscribeWay.OneClick
        : MailTo is not null ? UnsubscribeWay.Mail
        : Web is not null ? UnsubscribeWay.Web
        : UnsubscribeWay.None;

    /// <summary>
    /// Reads the header ("&lt;https://…&gt;, &lt;mailto:…?subject=…&gt;"). Only HTTPS links are kept (never plain HTTP),
    /// and one click only when the list declares it (List-Unsubscribe-Post: List-Unsubscribe=One-Click).
    /// </summary>
    public static UnsubscribeOptions Parse(string? header, bool oneClick)
    {
        Uri? web = null;
        string? mailTo = null;
        string? subject = null;
        foreach (var part in (header ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var link = part.Trim('<', '>', ' ');
            if (web is null && Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                web = uri;
            }
            else if (mailTo is null && link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                var rest = link[7..];
                var query = rest.IndexOf('?', StringComparison.Ordinal);
                var address = Uri.UnescapeDataString(query < 0 ? rest : rest[..query]);
                if (Domain.Mail.ComposeRules.ParseRecipients(address) is { IsValid: true, Addresses.Count: 1 } parsed)
                {
                    mailTo = parsed.Addresses[0].Address;
                    subject = query < 0 ? null : rest[(query + 1)..].Split('&')
                        .Select(p => p.Split('=', 2))
                        .Where(p => p.Length == 2 && p[0].Equals("subject", StringComparison.OrdinalIgnoreCase))
                        .Select(p => Uri.UnescapeDataString(p[1].Replace('+', ' ')))
                        .FirstOrDefault();
                }
            }
        }

        return new UnsubscribeOptions(oneClick ? web : null, mailTo, subject, oneClick ? null : web);
    }
}

public sealed record UnsubscribeResult(UnsubscribeWay Way, bool Done, SendValidation? MailRefused = null);

/// <summary>
/// Leaves a mailing list: the one-click request, or the unsubscribe email (only after the user confirmed it, from
/// the account the list writes to). Opening a web page is left to the presentation, after confirmation.
/// </summary>
public sealed partial class Unsubscriber
{
    private readonly IOneClickUnsubscriber _oneClick;
    private readonly Composer _composer;
    private readonly SendMessage _send;
    private readonly ILogger<Unsubscriber> _logger;

    public Unsubscriber(IOneClickUnsubscriber oneClick, Composer composer, SendMessage send, ILogger<Unsubscriber> logger)
    {
        _oneClick = oneClick;
        _composer = composer;
        _send = send;
        _logger = logger;
    }

    public async Task<UnsubscribeResult> OneClickAsync(UnsubscribeOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.OneClick is not { } url)
        {
            return new UnsubscribeResult(UnsubscribeWay.OneClick, false);
        }

        var done = await _oneClick.PostAsync(url, cancellationToken).ConfigureAwait(false);
        LogOneClick(done);
        return new UnsubscribeResult(UnsubscribeWay.OneClick, done);
    }

    /// <summary>Sends the unsubscribe email, as the list asks it ("unsubscribe" when it gives no subject).</summary>
    public async Task<UnsubscribeResult> SendMailAsync(Account account, UnsubscribeOptions options, string defaultSubject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MailTo is not { } address)
        {
            return new UnsubscribeResult(UnsubscribeWay.Mail, false);
        }

        var subject = string.IsNullOrWhiteSpace(options.MailSubject) ? defaultSubject : options.MailSubject;
        var draft = _composer.CreateNew(account) with { To = address, Subject = subject, Body = subject, HtmlBody = null };
        var result = await _send.ExecuteAsync(draft, cancellationToken).ConfigureAwait(false);
        return new UnsubscribeResult(UnsubscribeWay.Mail, result.Accepted, result.Accepted ? null : result.Validation);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "One-click unsubscribe sent (accepted: {Done})")]
    private partial void LogOneClick(bool done);
}
