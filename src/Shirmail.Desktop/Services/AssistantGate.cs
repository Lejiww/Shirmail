// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Threading;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mcp;

namespace Shirmail.Desktop.Services;

/// <summary>
/// What the user allows assistants to do (the preferences, read at every call) and the questions Shirmail asks
/// before an assistant sends a message or removes something for good: the window comes to the front with the
/// question; no answer within <see cref="AnswerTime"/> counts as a refusal.
/// </summary>
public sealed class AssistantGate(PreferencesSession session, Localizer localizer) : IAssistantPolicy, IAssistantApprovals
{
    public static readonly TimeSpan AnswerTime = TimeSpan.FromMinutes(5);

    /// <summary>The longest part of a message body shown in the question.</summary>
    public const int ShownBody = 600;

    /// <summary>The main window's model, once it exists: questions are asked there.</summary>
    public ShellViewModel? Shell { get; set; }

    public bool Enabled => session.Current.AssistantsEnabled;

    public AssistantAccess Access => session.Current.AssistantAccess;

    public AssistantAccess? AccessFor(Guid account) => AssistantAccountLimits.For(session.Current, account);

    public bool ConfirmsSending => session.Current.AssistantConfirmsSending;

    public Task<bool> ApproveSendAsync(SendApproval message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var recipients = string.Join(", ", new[] { message.To, message.Cc, message.Bcc }.Where(r => !string.IsNullOrWhiteSpace(r)));
        var body = message.Body.Length > ShownBody ? message.Body[..ShownBody] + "…" : message.Body;
        var text = localizer.Format(
            "assistants.approve.send.message",
            ("account", message.Account),
            ("recipients", recipients),
            ("subject", message.Subject),
            ("body", body));
        return AskAsync(localizer["assistants.approve.send.title"], text, localizer["assistants.approve.send.confirm"], destructive: false, cancellationToken);
    }

    public Task<bool> ApproveRemovalAsync(RemovalApproval removal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removal);
        var text = removal.Kind == RemovalKind.Folder
            ? localizer.Format("assistants.approve.folder.message", ("folder", removal.Folder), ("count", removal.Count))
            : localizer.Plural("assistants.approve.messages.message", removal.Count);
        return AskAsync(localizer["assistants.approve.remove.title"], text, localizer["assistants.approve.remove.confirm"], destructive: true, cancellationToken);
    }

    private async Task<bool> AskAsync(string title, string message, string confirm, bool destructive, CancellationToken cancellationToken)
    {
        if (Shell is not { } shell)
        {
            return false;
        }

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ShowWindowCommand.Execute(null);
            return shell.ConfirmAsync(title, message, confirm, destructive, AnswerTime, cancellationToken);
        });
    }
}
