// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Application.Compose;
using Shirmail.Application.Smime;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// S/MIME in the editor: "Sign" and "Encrypt" (independent, off unless the account or the answered message asks for them),
/// kept with the draft, and what prevents them right now, said recipient by recipient before anything is sent.
/// </summary>
public sealed partial class ComposeViewModel
{
    private CancellationTokenSource? _smimeCheck;
    private bool _smimeLoading;

    public ISmimeKeyStore? SmimeKeys { get; init; }

    public ISmimeProtector? SmimeProtector { get; init; }

    /// <summary>The options are shown once the account has a certificate, or when the draft already asks for them.</summary>
    [ObservableProperty]
    public partial bool IsSmimeAvailable { get; private set; }

    [ObservableProperty]
    public partial bool SignMessage { get; set; }

    [ObservableProperty]
    public partial bool EncryptMessage { get; set; }

    /// <summary>Why the message cannot be signed or encrypted now, in words (empty: ready).</summary>
    public ObservableCollection<string> SmimeProblems { get; } = [];

    public bool HasSmimeProblems => SmimeProblems.Count > 0;

    /// <summary>The draft answers an encrypted message.</summary>
    public bool QuotesEncrypted => _draft.QuotesEncrypted;

    /// <summary>Reads the draft's choice, else the account's defaults; an answer to an encrypted message starts encrypted.</summary>
    public async Task InitializeSmimeAsync()
    {
        if (SmimeKeys is not { } keys)
        {
            return;
        }

        _smimeLoading = true;
        try
        {
            var defaults = await keys.GetDefaultsAsync(Account.Id, CancellationToken.None);
            var identities = await keys.ListIdentitiesAsync(Account.Id, CancellationToken.None);
            var choice = _draft.Smime ?? new SmimeChoice(defaults.Sign, defaults.Encrypt || _draft.QuotesEncrypted);
            SignMessage = choice.Sign;
            EncryptMessage = choice.Encrypt;
            IsSmimeAvailable = identities.Count > 0 || choice.Sign || choice.Encrypt;
            if (_draft.Smime is null && (choice.Sign || choice.Encrypt))
            {
                _draft = _draft with { Smime = choice };
            }
        }
        catch (SmimeKeysUnavailableException)
        {
            IsSmimeAvailable = _draft.Smime is { } chosen && (chosen.Sign || chosen.Encrypt);
        }
        finally
        {
            _smimeLoading = false;
        }

        await RefreshSmimeAsync();
    }

    partial void OnSignMessageChanged(bool value) => SmimeChoiceChanged();

    partial void OnEncryptMessageChanged(bool value) => SmimeChoiceChanged();

    private void SmimeChoiceChanged()
    {
        if (_smimeLoading)
        {
            return;
        }

        _draft = _draft with { Smime = new SmimeChoice(SignMessage, EncryptMessage) };
        _dirty = true;
        UiTasks.Observe(RefreshSmimeAsync());
    }

    /// <summary>Checks again what the options need (keys, certificates of every recipient), after any change that matters.</summary>
    public async Task RefreshSmimeAsync()
    {
        if (_smimeCheck is { } previous)
        {
            await previous.CancelAsync();
        }

        if (SmimeProtector is not { } protector || (!SignMessage && !EncryptMessage))
        {
            SetSmimeProblems([]);
            return;
        }

        using var check = new CancellationTokenSource();
        _smimeCheck = check;
        var recipients = SendMessage.Validate(CurrentDraft) is var (_, _, to, cc, bcc)
            ? to.Addresses.Concat(cc.Addresses).Concat(bcc.Addresses).Select(a => a.Address).ToList()
            : [];
        IReadOnlyList<SmimeIssue> issues;
        try
        {
            issues = await protector.CheckAsync(Account.Id, Account.EmailAddress, SignMessage, EncryptMessage, recipients, check.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_smimeCheck, check))
            {
                _smimeCheck = null;
            }
        }

        if (!check.IsCancellationRequested)
        {
            SetSmimeProblems(issues);
        }
    }

    private void SetSmimeProblems(IReadOnlyList<SmimeIssue> issues)
    {
        SmimeProblems.Clear();
        foreach (var text in DescribeSmime(issues))
        {
            SmimeProblems.Add(text);
        }

        OnPropertyChanged(nameof(HasSmimeProblems));
    }

    /// <summary>One sentence per problem, naming the recipient concerned.</summary>
    internal IReadOnlyList<string> DescribeSmime(IReadOnlyList<SmimeIssue> issues) =>
        [.. issues.Select(i => i.Trust is { } trust && trust != SmimeTrust.Trusted
            ? _localizer.Format($"smime.problem.{i.Problem}", ("address", i.Address ?? string.Empty)) + " " + _localizer[$"smime.trust.{trust}"]
            : _localizer.Format($"smime.problem.{i.Problem}", ("address", i.Address ?? string.Empty)))];

    /// <summary>The sending account changed: its own keys and defaults apply, and everything is checked again.</summary>
    private void SmimeSenderChanged() => UiTasks.Observe(RefreshSmimeAsync());

    /// <summary>
    /// Before sending: an answer to an encrypted message that would leave unencrypted needs an explicit "yes".
    /// Null: the user kept it back.
    /// </summary>
    private async Task<Draft?> ConfirmUnprotectedQuoteAsync(Draft draft)
    {
        if (!draft.QuotesEncrypted || (draft.Smime?.Encrypt ?? false))
        {
            return draft;
        }

        return await _feedback.ConfirmAsync(
                _localizer["smime.quote.title"],
                _localizer["smime.quote.message"],
                _localizer["smime.quote.confirm"],
                destructive: true)
            ? draft with { UnprotectedQuoteConfirmed = true }
            : null;
    }
}
