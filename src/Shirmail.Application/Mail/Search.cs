// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Contacts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>A local search over the cached messages of one account.</summary>
public sealed record SearchQuery(
    AccountId AccountId,
    string Text,
    bool UnreadOnly = false,
    bool FlaggedOnly = false,
    bool WithAttachmentsOnly = false,
    FolderId? Folder = null)
{
    public const int MaxResults = 200;

    public bool IsEmpty => Terms.Count == 0 && !UnreadOnly && !FlaggedOnly && !WithAttachmentsOnly;

    /// <summary>The terms typed (see <see cref="SearchSyntax"/>), every one required.</summary>
    public IReadOnlyList<SearchTerm> Terms => SearchSyntax.Parse(Text);

    private static readonly IReadOnlyDictionary<SearchTerm, IReadOnlyList<string>> NoContacts = new Dictionary<SearchTerm, IReadOnlyList<string>>();

    /// <summary>
    /// The addresses of the contacts whose saved name a term finds: the lists show that name, which the messages do not
    /// hold, so the term finds the messages of these addresses too.
    /// </summary>
    public IReadOnlyDictionary<SearchTerm, IReadOnlyList<string>> ContactAddresses { get; init; } = NoContacts;
}

/// <summary>Where a search term looks.</summary>
public enum SearchField
{
    /// <summary>Subject, sender, recipients, preview and body.</summary>
    Any,
    From,
    To,
    Cc,
    Subject,
}

/// <summary>
/// One term of a search. <see cref="Text"/> may hold the wildcards <c>*</c> (any letters) and <c>?</c>
/// (one letter); without them, a word matches as a prefix (<c>cert</c> finds "certificate").
/// A quoted term (<see cref="Exact"/>) is a phrase matched word for word.
/// </summary>
public sealed record SearchTerm(SearchField Field, string Text, bool Negated = false, bool Exact = false)
{
    public bool HasWildcard => Text.AsSpan().IndexOfAny('*', '?') >= 0;

    /// <summary>The parts between wildcards, which a server search (no wildcard there) requires.</summary>
    public IReadOnlyList<string> Fragments =>
        [.. Text.Split(['*', '?'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}

/// <summary>
/// Reads what the user typed in the search box:
/// <list type="bullet">
/// <item><c>facture paul</c>: every word required, anywhere;</item>
/// <item><c>from:paul</c>, <c>to:</c>, <c>cc:</c>, <c>subject:</c>: in that field only;</item>
/// <item><c>-newsletter</c>, <c>-from:shop</c>: messages without it;</item>
/// <item><c>cert*</c>, <c>*maison</c>, <c>ma*son</c>, <c>*mais*</c>: words starting, ending, containing…;</item>
/// <item><c>"devis signé"</c>, <c>from:"Paul Martin"</c>: an exact phrase.</item>
/// </list>
/// Never fails: anything else is plain text. The result is data, never query syntax of a store.
/// </summary>
public static class SearchSyntax
{
    public const int MaxTerms = 16;

    private static readonly Dictionary<string, SearchField> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["from"] = SearchField.From,
        ["to"] = SearchField.To,
        ["cc"] = SearchField.Cc,
        ["subject"] = SearchField.Subject,
    };

    public static IReadOnlyList<SearchTerm> Parse(string? text)
    {
        var terms = new List<SearchTerm>();
        var input = text ?? string.Empty;
        var i = 0;
        while (i < input.Length && terms.Count < MaxTerms)
        {
            if (IsSeparator(input[i]))
            {
                i++;
                continue;
            }

            var negated = false;
            if (input[i] == '-' && i + 1 < input.Length && !IsSeparator(input[i + 1]))
            {
                negated = true;
                i++;
            }

            var field = SearchField.Any;
            var colon = FieldEnd(input, i);
            if (colon > i && Fields.TryGetValue(input[i..colon], out var named))
            {
                field = named;
                i = colon + 1;

                // "from: paul": the value is the next word.
                while (i < input.Length && char.IsWhiteSpace(input[i]))
                {
                    i++;
                }
            }

            string value;
            var exact = false;
            if (i < input.Length && input[i] == '"')
            {
                var close = input.IndexOf('"', i + 1);
                var end = close < 0 ? input.Length : close;
                value = input[(i + 1)..end];
                exact = true;
                i = Math.Min(input.Length, end + 1);
            }
            else
            {
                var start = i;
                while (i < input.Length && !IsSeparator(input[i]))
                {
                    i++;
                }

                value = input[start..i].Trim('"', '\'');
            }

            value = value.Trim();

            // Without a letter or digit ("*", "-", "@"), a term says nothing.
            if (value.Any(char.IsLetterOrDigit))
            {
                terms.Add(new SearchTerm(field, value, negated, exact));
            }
        }

        return terms;
    }

    private static bool IsSeparator(char c) => char.IsWhiteSpace(c) || c is ',' or ';';

    /// <summary>Index of the ':' ending a field name starting at <paramref name="start"/>, or -1.</summary>
    private static int FieldEnd(string input, int start)
    {
        for (var i = start; i < input.Length && i - start <= 8; i++)
        {
            if (input[i] == ':')
            {
                return i;
            }

            if (!char.IsAsciiLetter(input[i]))
            {
                return -1;
            }
        }

        return -1;
    }
}

/// <summary>
/// Use case: search the local cache (works offline). A person is found by the name saved in the contacts of the device
/// (<paramref name="contacts"/>, none on a computer) as by the name in the messages.
/// </summary>
public sealed class SearchMessages(IMessageSearch search, ContactNames? contacts = null)
{
    public Task<IReadOnlyList<MessageSummary>> ExecuteAsync(SearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return search.SearchAsync(contacts is { All.Count: > 0 } ? query with { ContactAddresses = ContactSearch.Find(contacts.All, query.Terms) } : query, cancellationToken);
    }
}

/// <summary>Port of the local full-text index.</summary>
public interface IMessageSearch
{
    Task<IReadOnlyList<MessageSummary>> SearchAsync(SearchQuery query, CancellationToken cancellationToken);
}
