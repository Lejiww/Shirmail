// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// What a message lets do about its sender, from its menu: leave its mailing list, move all its mail to the
/// Trash, block it. The same work as the Clean-up page, started from the message at hand.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>A web page is to be opened in the browser (the unsubscribe page of a list).</summary>
    public event EventHandler<Uri>? OpenWebRequested;

    public bool HasUnsubscribe => _services.Unsubscriber is not null && _services.Headers is not null;

    /// <summary>The message the menu was opened on, with the account it belongs to and its sender's address.</summary>
    private (MessageItemViewModel Message, Account Account, string Sender)? SenderOfSelection() =>
        Mailbox is { SelectedMessage: { Summary.From.Address: { Length: > 0 } address } message } mailbox
            ? (message, message.Owner ?? mailbox.Account, address)
            : null;

    /// <summary>
    /// "Unsubscribe": the way the message itself declares (List-Unsubscribe), read from the server. One click
    /// when the list offers it; an email or a web page only once confirmed.
    /// </summary>
    [RelayCommand]
    private async Task UnsubscribeFromSenderAsync()
    {
        if (_services.Unsubscriber is not { } unsubscriber || _services.Headers is not { } headers || SenderOfSelection() is not var (message, account, sender))
        {
            return;
        }

        var localizer = _services.Localizer;
        Notify(localizer["sender.unsubscribe.looking"]);
        try
        {
            // The message being read already says how to leave its list; otherwise its headers are asked for.
            var options = Mailbox is { Reading: { CanUnsubscribe: true } reading } && ReferenceEquals(reading.Message, message) ? reading.UnsubscribeOptions : null;
            if (options is null)
            {
                var read = await Task.Run(() => headers.LoadAsync(account.Id, message.Summary.Key, CancellationToken.None));
                if (!read.Report.Succeeded)
                {
                    Notify(localizer["sender.unsubscribe.unread"]);
                    return;
                }

                options = UnsubscribeOptions.Parse(Header(read.Headers, "List-Unsubscribe"), (Header(read.Headers, "List-Unsubscribe-Post") ?? string.Empty).Contains("One-Click", StringComparison.OrdinalIgnoreCase));
            }

            switch (options.Best)
            {
                case UnsubscribeWay.OneClick:
                    if (await ConfirmAsync(localizer["cleanup.unsubscribe.title"], localizer.Format("cleanup.unsubscribe.oneClick", ("sender", sender)), localizer["cleanup.unsubscribe.confirm"], destructive: false))
                    {
                        var done = await Task.Run(() => unsubscriber.OneClickAsync(options, CancellationToken.None));
                        Notify(localizer[done.Done ? "sender.unsubscribe.done" : "cleanup.unsubscribe.failed"]);
                    }

                    break;
                case UnsubscribeWay.Mail:
                    if (await ConfirmAsync(localizer["cleanup.unsubscribe.title"], localizer.Format("cleanup.unsubscribe.mail", ("address", options.MailTo ?? string.Empty), ("account", account.EmailAddress)), localizer["cleanup.unsubscribe.send"], destructive: false))
                    {
                        var sent = await Task.Run(() => unsubscriber.SendMailAsync(account, options, localizer["cleanup.unsubscribe.subject"], CancellationToken.None));
                        Notify(localizer[sent.Done ? "cleanup.unsubscribe.sent" : "cleanup.unsubscribe.failed"]);
                    }

                    break;
                case UnsubscribeWay.Web when options.Web is { } page:
                    if (await ConfirmAsync(localizer["cleanup.unsubscribe.title"], localizer.Format("cleanup.unsubscribe.web", ("address", page.AbsoluteUri)), localizer["reading.link.open"], destructive: false))
                    {
                        OpenWebRequested?.Invoke(this, page);
                        Notify(localizer["cleanup.unsubscribe.opened"]);
                    }

                    break;
                default:
                    Notify(localizer["sender.unsubscribe.none"]);
                    break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Notify(localizer["cleanup.unsubscribe.failed"]);
        }
    }

    private static string? Header(IReadOnlyList<Domain.Mail.HeaderField> headers, string name) =>
        headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>
    /// "Delete all mail from this sender": counted on the server, confirmed with that number, then moved to the
    /// Trash. Starred messages stay where they are.
    /// </summary>
    [RelayCommand]
    private async Task DeleteAllFromSenderAsync()
    {
        if (_services.Cleanup is not { } cleanup || SenderOfSelection() is not var (_, account, sender))
        {
            return;
        }

        var localizer = _services.Localizer;
        Notify(localizer["cleanup.counting"]);
        try
        {
            var folders = await Task.Run(() => cleanup.DefaultFoldersAsync(account.Id, CancellationToken.None));
            var target = new CleanupTarget(account.Id, [.. folders.Select(f => f.Id)], new MailSearch { From = sender, FromExact = true });
            var (status, count) = await Task.Run(() => cleanup.CountAsync(target, CancellationToken.None));
            if (status != SyncStatus.Success)
            {
                Notify(localizer[$"cleanup.failed.{status}"]);
                return;
            }

            if (count == 0)
            {
                Notify(localizer["sender.deleteAll.nothing"]);
                return;
            }

            var text = localizer.Format("cleanup.confirm.Trash", ("count", localizer.Plural("cleanup.messages", count)), ("what", localizer.Format("cleanup.what.sender", ("sender", sender))));
            if (!await ConfirmAsync(localizer["cleanup.confirm.title.Trash"], text + " " + localizer["sender.deleteAll.starred"], localizer["cleanup.confirm.button.Trash"], destructive: true))
            {
                return;
            }

            Notify(localizer["sender.deleteAll.working"]);
            var result = await Task.Run(() => cleanup.ApplyAsync(target, CleanupAction.Trash, null, CancellationToken.None));
            // The list first, then the result: refreshing clears the message line.
            await AfterCleanupAsync(CancellationToken.None);
            Notify(result.MissingFolder ? localizer["cleanup.missing.Trash"]
                : !result.Succeeded ? localizer.Format("cleanup.partial", ("done", result.Done.ToString("N0", localizer.Culture)), ("reason", localizer[$"cleanup.failed.{result.Status}"]))
                : localizer.Plural("cleanup.done.Trash", result.Done));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Notify(localizer["cleanup.failed.ServerError"]);
        }
    }

    /// <summary>"Block this sender": its new mail goes to Spam; its mail already here goes to the Trash when asked.</summary>
    [RelayCommand]
    private async Task BlockSenderAsync()
    {
        if (_services.Senders is not { } senders || SenderOfSelection() is not var (_, _, sender))
        {
            return;
        }

        var localizer = _services.Localizer;
        if (!await ConfirmAsync(localizer.Format("sender.block.title", ("sender", sender)), localizer["sender.block.text"], localizer["sender.block.confirm"], destructive: false))
        {
            return;
        }

        var added = await senders.AddAsync(sender, SenderListKind.Blocked, CancellationToken.None);
        Notify(added.Problem == SenderRuleProblem.Invalid ? localizer["sender.block.failed"] : localizer.Format("sender.block.done", ("sender", sender)));
    }
}
