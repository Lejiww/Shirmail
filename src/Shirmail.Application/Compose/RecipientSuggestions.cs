// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text;
using Shirmail.Application.Accounts;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Compose;

/// <summary>A person seen in the local cache, ranked by how much mail was exchanged with them.</summary>
public sealed record Correspondent(MailboxAddress Address, int Score);

/// <summary>
/// Use case: suggestions for a recipient field, from the contact cards first (under the name written on
/// them), then the contacts of the device, then the addresses already in the local cache (senders, and recipients of
/// sent mail, which weigh more). Nothing is asked from any server. Matching ignores case and accents and looks at the
/// start of the address and of each word of the name. A contact of the device is found by the name it is saved under, but
/// given with the name it uses itself, if any: what the user calls it never leaves in a message.
/// </summary>
public sealed class RecipientSuggestions
{
    /// <summary>Correspondents kept in memory (the most frequent first).</summary>
    public const int MaxCorrespondents = 5000;

    /// <summary>Suggestions shown at most under a field.</summary>
    public const int MaxShown = 8;

    /// <summary>The list is read again after this time, so that new correspondents appear.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(2);

    private static readonly char[] WordSeparators = [' ', '.', '-', '_', '\'', '(', ')', ','];

    private readonly IMailStore _store;
    private readonly IAccountRepository _accounts;
    private readonly ContactBook? _contacts;
    private readonly ContactNames? _device;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private Task<IReadOnlyList<(Correspondent Correspondent, string Address, string[] Words)>>? _loaded;
    private DateTimeOffset _loadedAt;

    public RecipientSuggestions(IMailStore store, IAccountRepository accounts, TimeProvider? time = null, ContactBook? contacts = null, ContactNames? device = null)
    {
        _store = store;
        _accounts = accounts;
        _time = time ?? TimeProvider.System;
        _contacts = contacts;
        _device = device;
        // A card or a contact added or changed is suggested at once.
        if (contacts is not null)
        {
            contacts.Changed += OnContactsChanged;
        }

        if (device is not null)
        {
            device.Changed += OnContactsChanged;
        }
    }

    /// <summary>The name an address is saved under in the contacts of the device, to show it (never to send it), or null.</summary>
    public string? SavedNameOf(string address) => _device?.NameOf(address);

    private void OnContactsChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            _loaded = null;
        }
    }

    /// <summary>
    /// People matching <paramref name="typed"/> (the recipient being typed), most frequent first,
    /// except the addresses already in the field and the user's own accounts.
    /// </summary>
    public async Task<IReadOnlyList<MailboxAddress>> SuggestAsync(string typed, IReadOnlyCollection<string> alreadyChosen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alreadyChosen);
        var query = Fold((typed ?? string.Empty).Trim());
        if (query.Length == 0)
        {
            return [];
        }

        var chosen = alreadyChosen.Select(a => a.Trim().ToLowerInvariant()).ToHashSet();
        // The list is shared: a caller that gives up stops waiting for it, never the reading itself.
        var all = await LoadAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return [.. all
            .Where(c => !chosen.Contains(c.Address) && (c.Address.StartsWith(query, StringComparison.Ordinal) || c.Words.Any(w => w.StartsWith(query, StringComparison.Ordinal))))
            .Take(MaxShown)
            .Select(c => c.Correspondent.Address)];
    }

    private Task<IReadOnlyList<(Correspondent Correspondent, string Address, string[] Words)>> LoadAsync()
    {
        lock (_gate)
        {
            if (_loaded is null || _loaded.IsFaulted || _loaded.IsCanceled || _time.GetUtcNow() - _loadedAt > RefreshAfter)
            {
                _loadedAt = _time.GetUtcNow();
                _loaded = ReadAsync(CancellationToken.None);
            }

            return _loaded;
        }
    }

    private async Task<IReadOnlyList<(Correspondent Correspondent, string Address, string[] Words)>> ReadAsync(CancellationToken cancellationToken)
    {
        var own = (await _accounts.ListAsync(cancellationToken).ConfigureAwait(false)).Select(a => a.EmailAddress.Trim().ToLowerInvariant()).ToHashSet();
        var correspondents = await _store.GetCorrespondentsAsync(MaxCorrespondents, cancellationToken).ConfigureAwait(false);
        var saved = _device?.All;
        if (saved is { Count: > 0 })
        {
            // Those written to or heard from the most first, then the others by name.
            var known = correspondents.DistinctBy(c => c.Address.Address.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(c => c.Address.Address.Trim(), StringComparer.OrdinalIgnoreCase);
            var people = saved
                .Select(p => (Name: p.Value, Person: known.GetValueOrDefault(p.Key) ?? new Correspondent(new MailboxAddress(null, p.Key), 0)))
                .OrderByDescending(p => p.Person.Score).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.Person);
            correspondents = [.. people, .. correspondents.Where(c => !saved.ContainsKey(c.Address.Address.Trim()))];
        }

        if (_contacts is not null)
        {
            var cards = (await _contacts.ListAsync(cancellationToken).ConfigureAwait(false))
                .Select(c => new Correspondent(new MailboxAddress(c.Name.Length == 0 ? null : c.Name, c.Email), int.MaxValue))
                .ToList();
            var carded = cards.Select(c => c.Address.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            correspondents = [.. cards, .. correspondents.Where(c => !carded.Contains(c.Address.Address))];
        }

        return [.. correspondents
            .Where(c => Domain.Accounts.EmailAddress.TryParse(c.Address.Address, out _) && !own.Contains(c.Address.Address.ToLowerInvariant()))
            .Select(c =>
            {
                string[] words = [.. new[] { c.Address.Name, saved?.GetValueOrDefault(c.Address.Address.Trim()) }
                    .OfType<string>().Select(Fold)
                    .SelectMany(name => name.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries).Prepend(name))];
                return (c, Fold(c.Address.Address), words);
            })];
    }

    /// <summary>Lower case without accents, so that "helene" finds "Hélène".</summary>
    internal static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }
}
