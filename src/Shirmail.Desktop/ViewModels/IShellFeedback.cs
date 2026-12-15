// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// Feedback channel from feature view models to the shell (dialogs and banners). Every member is implemented by
/// each window that offers it, which decides what it does there (the message editor's window, for instance,
/// shows no undo banner and synchronizes nothing).
/// </summary>
public interface IShellFeedback
{
    /// <summary>Asks the user to confirm a destructive or irreversible action.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmLabel, bool destructive);

    /// <summary>Shows a short, non-blocking message.</summary>
    void Notify(string message);

    /// <summary>
    /// Says what became of a message the user sent: on its way (<paramref name="delivered"/>) or waiting in the
    /// Outbox. <paramref name="recipients"/> is the recipient text as written ("Ada &lt;ada@example.org&gt;, …").
    /// </summary>
    void ReportSent(string recipients, string subject, bool delivered);

    /// <summary>Opens the message editor on a draft.</summary>
    void OpenCompose(Application.Compose.Draft draft, ComposeKind kind);

    /// <summary>Offers to undo what was just done (<paramref name="undo"/>), for a few seconds; returns the offer.</summary>
    object? OfferUndo(string text, Action undo);

    /// <summary>The offer is over (applied or undone); a newer offer stays.</summary>
    void WithdrawUndo(object? offer);

    /// <summary>A message is waiting in the outbox for its undo delay: offer to undo, then send it.</summary>
    void SendAfterDelay(Application.Compose.OutboxItem item, Application.Compose.Draft draft, ComposeKind kind, TimeSpan delay);

    /// <summary>Synchronizes the folder shown now (a folder opened before it was ever downloaded).</summary>
    void RequestSync();

    /// <summary>
    /// Downloads ahead, in the background, the newest messages of the folder shown that are not cached
    /// yet (opened, refreshed or grown); a request for another folder of the account replaces it.
    /// </summary>
    void RequestPrefetch(Domain.Accounts.AccountId accountId, Domain.Mail.FolderId folderId);

    /// <summary>A folder can be created from where one is chosen (moving messages, a rule's folder).</summary>
    bool CanCreateFolder { get; }

    /// <summary>
    /// Asks for the name and place of a new folder of <paramref name="accountId"/> over what is shown, creates it
    /// on the server and lists it: the folder made, or null when refused or failed (the dialog said why).
    /// </summary>
    Task<Domain.Mail.MailFolder?> CreateFolderAsync(Domain.Accounts.AccountId accountId);
}
