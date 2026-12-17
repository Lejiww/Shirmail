// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Application.Mail;
using Shirmail.Application.Smime;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The sign-in code of the message shown, offered for copying: found locally, in this message only.</summary>
public sealed partial class ReadingViewModel
{
    // Where a code is never offered: mail judged unwanted or deleted, and mail written here.
    private static readonly SpecialFolder[] NoCodeFolders = [SpecialFolder.Junk, SpecialFolder.Trash, SpecialFolder.Drafts, SpecialFolder.Sent];

    // Set when the message shown has a signature that does not hold, or its origin was found forged.
    private bool _originInDoubt;

    /// <summary>The folder a message is in, as the mailbox knows it; null when it does not.</summary>
    public Func<MessageSummary, SpecialFolder?>? FolderRoleOf { get; init; }

    /// <summary>The code card of the message shown, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoginCode))]
    public partial LoginCodeViewModel? LoginCode { get; private set; }

    public bool HasLoginCode => LoginCode is not null;

    /// <summary>
    /// What the S/MIME check of the message shown found: a signature that is invalid, unchecked or from someone else
    /// than the sender means no code is offered.
    /// </summary>
    private void NoteSignatures(SmimeReadResult read) =>
        _originInDoubt |= read.Failure != SmimeReadFailure.None
            || read.Signatures.Any(s => s.State != SmimeSignatureState.Valid || !s.MatchesSender);

    /// <summary>
    /// The headers of <paramref name="key"/> were read (Message details) and say its sender may be forged: its code card
    /// goes away. Headers are never fetched for this alone.
    /// </summary>
    public void NoteOrigin(MessageKey key, OriginVerdict verdict)
    {
        if (verdict == OriginVerdict.Failed && Message?.Summary.Key == key)
        {
            _originInDoubt = true;
            LoginCode = null;
        }
    }

    /// <summary>Looks for a code in <paramref name="content"/>, shown for <paramref name="message"/>, when nothing speaks against it.</summary>
    private void FindLoginCode(MessageItemViewModel message, MessageContent content)
    {
        LoginCode = null;
        if (!_preferences.Current.OfferLoginCodes || _originInDoubt
            || (FolderRoleOf?.Invoke(message.Summary) is { } role && NoCodeFolders.Contains(role)))
        {
            return;
        }

        // What the reader sees: the sanitized HTML's visible text when there is HTML, the text otherwise.
        var code = content.Html is { } html
            ? LoginCodes.Find(message.Summary.Subject, null, html)
            : LoginCodes.Find(message.Summary.Subject, content.PlainText);
        LoginCode = code is null ? null : new LoginCodeViewModel(code, _localizer);
    }

    /// <summary>The setting changed: the card goes at once, or comes back for the message shown.</summary>
    private void OnLoginCodeSettingChanged()
    {
        if (!_preferences.Current.OfferLoginCodes)
        {
            LoginCode = null;
        }
        else if (LoginCode is null && Message is { } message && Content is { } content && ReferenceEquals(_pending, message))
        {
            FindLoginCode(message, content);
        }
    }

    private void ClearLoginCode()
    {
        _originInDoubt = false;
        LoginCode = null;
    }
}
