// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// FTS5 search (accent and case insensitive) over the local cache. Every term is
/// required; a negated term excludes; a field restricts the term to one column. A word without
/// wildcard matches as a prefix. A word with wildcards (<c>*maison</c>, <c>ma*son</c>) is first
/// matched against the index's vocabulary, then searched as the words found. User input never
/// becomes FTS5 syntax: every word is quoted.
/// </summary>
public sealed class SqliteMessageSearch : IMessageSearch
{
    /// <summary>Most indexed words a wildcard stands for (the most common are kept).</summary>
    public const int MaxWildcardWords = 300;

    private readonly SqliteDatabase _database;
    private readonly SqliteMailStore _store;

    public SqliteMessageSearch(SqliteDatabase database, SqliteMailStore store)
    {
        _database = database;
        _store = store;
    }

    public Task<IReadOnlyList<MessageSummary>> SearchAsync(SearchQuery query, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.IsEmpty)
        {
            return (IReadOnlyList<MessageSummary>)[];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        var required = new List<string>();
        var excluded = new List<string>();
        foreach (var term in query.Terms)
        {
            var expression = await ToExpressionAsync(connection, term, cancellationToken);
            if (query.ContactAddresses.TryGetValue(term, out var addresses))
            {
                expression = OrFrom(expression, term.Field, addresses);
            }

            if (expression is null)
            {
                // Nothing indexed matches the wildcard: a required term finds nothing, an excluded one excludes nothing.
                if (!term.Negated)
                {
                    return (IReadOnlyList<MessageSummary>)[];
                }

                continue;
            }

            if (expression.Length > 0)
            {
                (term.Negated ? excluded : required).Add(expression);
            }
        }

        await using var command = connection.CreateCommand();
        var sql = new StringBuilder("SELECT m.id FROM messages m JOIN folders fo ON fo.id = m.folder_id AND m.uid_validity = fo.uid_validity");
        if (required.Count > 0)
        {
            sql.Append(" JOIN messages_fts f ON f.rowid = m.id");
        }

        sql.Append(" WHERE fo.account_id = $account");
        command.Parameters.AddWithValue("$account", query.AccountId.ToString());
        if (required.Count > 0)
        {
            sql.Append(" AND messages_fts MATCH $match");
            command.Parameters.AddWithValue("$match", string.Join(" AND ", required));
        }

        for (var i = 0; i < excluded.Count; i++)
        {
            sql.Append(" AND m.id NOT IN (SELECT rowid FROM messages_fts WHERE messages_fts MATCH $not").Append(i).Append(')');
            command.Parameters.AddWithValue("$not" + i, excluded[i]);
        }

        if (query.Folder is { } folder)
        {
            sql.Append(" AND m.folder_id = $folder");
            command.Parameters.AddWithValue("$folder", folder.Value);
        }

        if (query.UnreadOnly)
        {
            sql.Append(" AND (m.flags & ").Append((int)MessageMarks.Seen).Append(") = 0");
        }

        if (query.FlaggedOnly)
        {
            sql.Append(" AND (m.flags & ").Append((int)MessageMarks.Flagged).Append(") <> 0");
        }

        if (query.WithAttachmentsOnly)
        {
            sql.Append(" AND m.has_attachments = 1");
        }

        sql.Append(" ORDER BY m.date_utc DESC, m.id DESC LIMIT ").Append(SearchQuery.MaxResults).Append(';');
        command.CommandText = sql.ToString();

        var keys = new List<MessageKey>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                keys.Add(new MessageKey(reader.GetInt64(0)));
            }
        }

        var byKey = (await _store.GetMessagesAsync(keys, cancellationToken)).ToDictionary(m => m.Key);
        return (IReadOnlyList<MessageSummary>)[.. keys.Where(byKey.ContainsKey).Select(k => byKey[k])];
    }, cancellationToken);

    /// <summary>
    /// The FTS5 expression of one term: empty when the term has no word (punctuation only), null when
    /// a wildcard matches no indexed word.
    /// </summary>
    private static async Task<string?> ToExpressionAsync(SqliteConnection connection, SearchTerm term, CancellationToken cancellationToken)
    {
        var words = Words(term.Text);
        if (words.Count == 0)
        {
            return string.Empty;
        }

        string body;
        if (!words.Any(HasWildcard))
        {
            body = Phrase(words, prefix: !term.Exact);
        }
        else
        {
            var parts = new List<string>();
            for (var i = 0; i < words.Count; i++)
            {
                if (!HasWildcard(words[i]))
                {
                    parts.Add(Phrase([words[i]], prefix: i == words.Count - 1 && !term.Exact));
                    continue;
                }

                var matches = await VocabularyAsync(connection, words[i], cancellationToken);
                if (matches.Count == 0)
                {
                    return null;
                }

                parts.Add("(" + string.Join(" OR ", matches.Select(m => Phrase([m], prefix: false))) + ")");
            }

            body = "(" + string.Join(" AND ", parts) + ")";
        }

        return term.Field switch
        {
            SearchField.From => "sender : " + body,
            SearchField.To => "recipients : " + body,
            SearchField.Cc => "cc : " + body,
            SearchField.Subject => "subject : " + body,
            _ => body,
        };
    }

    /// <summary>What a term finds, or any message of the addresses of the contacts it names.</summary>
    private static string? OrFrom(string? expression, SearchField field, IReadOnlyList<string> addresses)
    {
        var phrases = addresses.Select(Words).Where(w => w.Count > 0).Select(w => Phrase(w, prefix: false)).ToList();
        if (phrases.Count == 0)
        {
            return expression;
        }

        var people = field switch
        {
            SearchField.From => "sender",
            SearchField.To => "recipients",
            SearchField.Cc => "cc",
            _ => "{sender recipients cc}",
        } + " : (" + string.Join(" OR ", phrases) + ")";
        return string.IsNullOrEmpty(expression) ? people : "((" + expression + ") OR (" + people + "))";
    }

    /// <summary>A quoted FTS5 phrase (inner quotes doubled), optionally a prefix of its last word.</summary>
    public static string Phrase(IReadOnlyList<string> words, bool prefix) =>
        "\"" + string.Join(' ', words).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" + (prefix ? "*" : string.Empty);

    /// <summary>
    /// The words of a term as the index sees them (lower case, without accents, split on anything but
    /// letters and digits), wildcards kept. "Paul.Martin@exemple.fr" gives paul, martin, exemple, fr.
    /// </summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var folded = Fold(text);
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var c in folded)
        {
            if (char.IsLetterOrDigit(c) || c is '*' or '?')
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        // A word made of wildcards only stands for any word: it adds nothing.
        return [.. words.Where(w => w.Trim('*', '?').Length > 0)];
    }

    /// <summary>Lower case without diacritics, as the index's tokenizer (unicode61, remove_diacritics 2) stores words.</summary>
    public static string Fold(string text)
    {
        var decomposed = (text ?? string.Empty).Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                result.Append(char.ToLowerInvariant(c));
            }
        }

        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool HasWildcard(string word) => word.AsSpan().IndexOfAny('*', '?') >= 0;

    /// <summary>
    /// Indexed words matching a pattern with wildcards, the most common first. The words only hold
    /// letters, digits, '*' and '?': nothing else of GLOB's syntax can reach the pattern. A pattern
    /// starting with letters only reads that range of the vocabulary.
    /// </summary>
    private static async Task<IReadOnlyList<string>> VocabularyAsync(SqliteConnection connection, string pattern, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var literal = pattern[..pattern.AsSpan().IndexOfAny('*', '?')];
        var sql = new StringBuilder("SELECT term FROM messages_fts_vocab WHERE term GLOB $pattern");
        command.Parameters.AddWithValue("$pattern", pattern);
        if (literal.Length > 0)
        {
            sql.Append(" AND term >= $low AND term < $high");
            command.Parameters.AddWithValue("$low", literal);
            command.Parameters.AddWithValue("$high", literal[..^1] + (char)(literal[^1] + 1));
        }

        sql.Append(" ORDER BY doc DESC LIMIT ").Append(MaxWildcardWords).Append(';');
        command.CommandText = sql.ToString();
        var words = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            words.Add(reader.GetString(0));
        }

        return words;
    }
}
