// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.IO.Enumeration;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;

namespace Shirmail.Application.Contacts;

/// <summary>
/// Finds contacts by their saved name as the search finds words in messages: without case nor accents, a word by its
/// beginning, a quoted term word for word, <c>*</c> and <c>?</c> for any letters.
/// </summary>
public static class ContactSearch
{
    /// <summary>Contacts a term stands for at most.</summary>
    public const int MaxPerTerm = 50;

    /// <summary>The addresses each of <paramref name="terms"/> stands for (a term that names nobody is left out).</summary>
    public static IReadOnlyDictionary<SearchTerm, IReadOnlyList<string>> Find(IReadOnlyDictionary<string, string> contacts, IReadOnlyList<SearchTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        ArgumentNullException.ThrowIfNull(terms);
        var found = new Dictionary<SearchTerm, IReadOnlyList<string>>();
        var people = terms.Where(t => t.Field != SearchField.Subject).Distinct().Select(t => (Term: t, Words: Words(t.Text, wildcards: true))).Where(t => t.Words.Count > 0).ToList();
        if (people.Count == 0)
        {
            return found;
        }

        var names = contacts.Select(c => (Address: c.Key, Words: Words(c.Value, wildcards: false))).ToList();
        foreach (var (term, words) in people)
        {
            var addresses = names.Where(n => Holds(n.Words, words, term.Exact)).Select(n => n.Address).Order(StringComparer.OrdinalIgnoreCase).Take(MaxPerTerm).ToList();
            if (addresses.Count > 0)
            {
                found.Add(term, addresses);
            }
        }

        return found;
    }

    /// <summary>The words follow each other in the name; the last one may be only begun, unless the term is quoted.</summary>
    private static bool Holds(List<string> name, List<string> words, bool exact)
    {
        for (var start = 0; start + words.Count <= name.Count; start++)
        {
            var at = 0;
            while (at < words.Count && IsWord(name[start + at], words[at], begun: at == words.Count - 1 && !exact))
            {
                at++;
            }

            if (at == words.Count)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWord(string word, string sought, bool begun) =>
        sought.AsSpan().IndexOfAny('*', '?') >= 0 ? FileSystemName.MatchesSimpleExpression(sought, word, ignoreCase: false)
        : begun ? word.StartsWith(sought, StringComparison.Ordinal)
        : word == sought;

    private static List<string> Words(string text, bool wildcards)
    {
        var folded = RecipientSuggestions.Fold(text);
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= folded.Length; i++)
        {
            if (i < folded.Length && (char.IsLetterOrDigit(folded[i]) || (wildcards && folded[i] is '*' or '?')))
            {
                start = start < 0 ? i : start;
            }
            else if (start >= 0)
            {
                words.Add(folded[start..i]);
                start = -1;
            }
        }

        return [.. words.Where(w => w.Trim('*', '?').Length > 0)];
    }
}
