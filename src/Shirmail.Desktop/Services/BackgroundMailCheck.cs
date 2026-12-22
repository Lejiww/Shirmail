// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Services;

/// <summary>
/// One check of the mail while no window of Shirmail exists (a phone woke the application up in the background):
/// each account sends what waits in its outbox, is synchronized and sorted as in the window, and its new mail is
/// notified. No server of ours is involved: the phone talks to the mail servers itself. An account that fails is
/// traced (type only) and the others go on.
/// </summary>
public sealed partial class BackgroundMailCheck
{
    private readonly AccountQueries _accounts;
    private readonly MailQueries _mail;
    private readonly OutboxProcessor _outbox;
    private readonly SynchronizeAndSort _sync;
    private readonly PreferencesSession _preferences;
    private readonly Localizer _localizer;
    private readonly IDesktopNotifier _notifier;
    private readonly ContactNames? _names;
    private readonly ILogger<BackgroundMailCheck> _logger;

    public BackgroundMailCheck(
        AccountQueries accounts,
        MailQueries mail,
        OutboxProcessor outbox,
        SynchronizeAndSort sync,
        PreferencesSession preferences,
        Localizer localizer,
        IDesktopNotifier notifier,
        ILogger<BackgroundMailCheck> logger,
        ContactNames? names = null)
    {
        _accounts = accounts;
        _mail = mail;
        _outbox = outbox;
        _sync = sync;
        _preferences = preferences;
        _localizer = localizer;
        _notifier = notifier;
        _logger = logger;
        _names = names;
    }

    /// <summary>Checks every account once; returns the number of accounts that could not be checked.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var failed = 0;
        foreach (var account in await _accounts.ListAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await _outbox.SendPendingAsync(account.Id, cancellationToken).ConfigureAwait(false);
                var sorted = await _sync.ExecuteAsync(account.Id, cancellationToken).ConfigureAwait(false);
                await NotifyRuleNoticesAsync(account, sorted.Rules.Notices, cancellationToken).ConfigureAwait(false);
                if (await NewMailNotification.PrepareAsync(_mail, account, sorted.NewMessagesToNotify, sorted.Rules.Placements, _preferences.Current, _localizer, cancellationToken, _names).ConfigureAwait(false) is { } alert)
                {
                    // No window exists to act on a press: the notification names what it opens, and the
                    // application started by the press reads it.
                    _notifier.Show(alert.Title, alert.Body, NotificationSource.Of(account), alert.Target.ToRoute(account.Id), null);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // Boundary of a background check: one account failing never stops the others.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                failed++;
                LogAccountFailed(ex.GetType().FullName ?? ex.GetType().Name);
            }
        }

        return failed;
    }

    /// <summary>The notifications rules asked for: this pass is the only one that hears of them, they are not kept for the window.</summary>
    private async Task NotifyRuleNoticesAsync(Account account, IReadOnlyList<RuleNotice> notices, CancellationToken cancellationToken)
    {
        if (notices.Count == 0 || !_preferences.Current.ForAccount(account).Notifies(NotificationKind.Rule))
        {
            return;
        }

        var inbox = (await _mail.GetFoldersAsync(account.Id, cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Role == SpecialFolder.Inbox);
        foreach (var notice in notices)
        {
            _notifier.Show(account.NameOrAddress, notice.Text, NotificationSource.Of(account), NewMailNotification.TargetOf(notice, inbox?.Id).ToRoute(account.Id), null);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background mail check of an account failed: {ExceptionType}")]
    private partial void LogAccountFailed(string exceptionType);
}
