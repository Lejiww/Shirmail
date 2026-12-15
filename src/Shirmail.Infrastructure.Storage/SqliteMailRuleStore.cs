// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// SQLite implementation of <see cref="IMailRuleStore"/> (tables <c>mail_rules</c>, <c>cleanup_policies</c>,
/// <c>cleanup_log</c>, <c>rule_marks</c> and <c>rule_log</c>). The conditions and actions of a rule are kept as JSON
/// (<see cref="RuleDefinitionJson"/>); the older columns keep its first condition and action.
/// </summary>
public sealed class SqliteMailRuleStore : IMailRuleStore
{
    private const int MaxNotes = 20;

    private readonly SqliteDatabase _database;

    public SqliteMailRuleStore(SqliteDatabase database) => _database = database;

    public Task<IReadOnlyList<MailRule>> ListRulesAsync(AccountId accountId, CancellationToken cancellationToken) =>
        ReadAsync(
            "SELECT id, account_id, name, field, text, action, folder_id, enabled, position, definition FROM mail_rules WHERE account_id = $a ORDER BY position, id;",
            accountId,
            ReadRule,
            cancellationToken);

    public Task<MailRule> SaveRuleAsync(MailRule rule, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(rule);
        var first = rule.Conditions.AllConditions.FirstOrDefault(c => c.Field is RuleField.From or RuleField.Subject or RuleField.To);
        var move = rule.Actions.FirstOrDefault(a => a.Action == RuleAction.Move);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE mail_rules SET name = $name, field = $field, text = $text, action = $action, folder_id = $folder, enabled = $enabled, definition = $definition WHERE id = $id RETURNING id;";
        command.Parameters.AddWithValue("$id", rule.Id);
        command.Parameters.AddWithValue("$a", rule.AccountId.ToString());
        command.Parameters.AddWithValue("$name", rule.Name);
        command.Parameters.AddWithValue("$field", (int)(first?.Field ?? RuleField.From));
        command.Parameters.AddWithValue("$text", first?.Value ?? string.Empty);
        command.Parameters.AddWithValue("$action", (int)(rule.Actions.FirstOrDefault()?.Action ?? RuleAction.MarkRead));
        command.Parameters.AddWithValue("$folder", move?.Folder is { } folder ? folder.Value : DBNull.Value);
        command.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
        command.Parameters.AddWithValue("$definition", RuleDefinitionJson.Write(rule.Conditions, rule.Actions));

        // A new rule, or one removed meanwhile, is inserted at the end: the rule the user saved is kept.
        var id = rule.IsNew ? null : await command.ExecuteScalarAsync(cancellationToken);
        if (id is null)
        {
            command.CommandText = """
                INSERT INTO mail_rules (account_id, name, field, text, action, folder_id, enabled, position, definition)
                VALUES ($a, $name, $field, $text, $action, $folder, $enabled, (SELECT COALESCE(MAX(position), -1) + 1 FROM mail_rules WHERE account_id = $a), $definition)
                RETURNING id;
                """;
            id = await command.ExecuteScalarAsync(cancellationToken);
        }

        return rule with { Id = Convert.ToInt64(id, CultureInfo.InvariantCulture) };
    }, cancellationToken);

    public Task DeleteRuleAsync(long id, CancellationToken cancellationToken) => ExecuteAsync("DELETE FROM mail_rules WHERE id = $id;", id, cancellationToken);

    public Task ReorderRulesAsync(AccountId accountId, IReadOnlyList<long> order, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(order);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE mail_rules SET position = $p WHERE id = $id AND account_id = $a;";
        var position = command.Parameters.Add("$p", SqliteType.Integer);
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        command.Parameters.AddWithValue("$a", accountId.ToString());
        for (var i = 0; i < order.Count; i++)
        {
            position.Value = i;
            id.Value = order[i];
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<CleanupPolicy>> ListPoliciesAsync(AccountId accountId, CancellationToken cancellationToken) =>
        ReadAsync(
            "SELECT id, account_id, folder_id, older_than_days, action, enabled, last_run FROM cleanup_policies WHERE account_id = $a ORDER BY id;",
            accountId,
            r => new CleanupPolicy(r.GetInt64(0), ParseAccount(r.GetString(1)), new FolderId(r.GetInt64(2)), r.GetInt32(3), (CleanupAction)r.GetInt32(4), r.GetInt64(5) != 0, r.IsDBNull(6) ? null : ParseDate(r.GetString(6))),
            cancellationToken);

    public Task<CleanupPolicy> SavePolicyAsync(CleanupPolicy policy, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(policy);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = policy.IsNew
            ? "INSERT INTO cleanup_policies (account_id, folder_id, older_than_days, action, enabled, last_run) VALUES ($a, $folder, $days, $action, $enabled, $last) RETURNING id;"
            : "UPDATE cleanup_policies SET folder_id = $folder, older_than_days = $days, action = $action, enabled = $enabled, last_run = $last WHERE id = $id RETURNING id;";
        command.Parameters.AddWithValue("$id", policy.Id);
        command.Parameters.AddWithValue("$a", policy.AccountId.ToString());
        command.Parameters.AddWithValue("$folder", policy.Folder.Value);
        command.Parameters.AddWithValue("$days", policy.OlderThanDays);
        command.Parameters.AddWithValue("$action", (int)policy.Action);
        command.Parameters.AddWithValue("$enabled", policy.Enabled ? 1 : 0);
        command.Parameters.AddWithValue("$last", policy.LastRun is { } last ? last.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);

        // A policy removed meanwhile (by the user, or with its folder) is not brought back by the automatic clean-up.
        return await command.ExecuteScalarAsync(cancellationToken) is long id ? policy with { Id = id } : policy;
    }, cancellationToken);

    public Task DeletePolicyAsync(long id, CancellationToken cancellationToken) => ExecuteAsync("DELETE FROM cleanup_policies WHERE id = $id;", id, cancellationToken);

    public Task AddLogAsync(CleanupLogEntry entry, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO cleanup_log (at, account_id, folder_id, action, count) VALUES ($at, $a, $folder, $action, $count);";
        command.Parameters.AddWithValue("$at", entry.At.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$a", entry.AccountId.ToString());
        command.Parameters.AddWithValue("$folder", entry.Folder.Value);
        command.Parameters.AddWithValue("$action", (int)entry.Action);
        command.Parameters.AddWithValue("$count", entry.Count);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<CleanupLogEntry>> ListLogAsync(AccountId accountId, int limit, CancellationToken cancellationToken) =>
        ReadAsync(
            $"SELECT at, account_id, folder_id, action, count FROM cleanup_log WHERE account_id = $a ORDER BY id DESC LIMIT {Math.Clamp(limit, 1, 1000)};",
            accountId,
            r => new CleanupLogEntry(ParseDate(r.GetString(0)), ParseAccount(r.GetString(1)), new FolderId(r.GetInt64(2)), (CleanupAction)r.GetInt32(3), r.GetInt32(4)),
            cancellationToken);

    public Task<RuleMark?> GetRuleMarkAsync(FolderId folderId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT uid_validity, last_uid FROM rule_marks WHERE folder_id = $f;";
        command.Parameters.AddWithValue("$f", folderId.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? new RuleMark((uint)reader.GetInt64(0), (uint)reader.GetInt64(1)) : (RuleMark?)null;
    }, cancellationToken);

    public Task SetRuleMarkAsync(FolderId folderId, RuleMark mark, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(mark);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO rule_marks (folder_id, uid_validity, last_uid) VALUES ($f, $v, $u)
            ON CONFLICT (folder_id) DO UPDATE SET uid_validity = excluded.uid_validity, last_uid = excluded.last_uid;
            """;
        command.Parameters.AddWithValue("$f", folderId.Value);
        command.Parameters.AddWithValue("$v", (long)mark.UidValidity);
        command.Parameters.AddWithValue("$u", (long)mark.LastUid);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task AddRuleLogAsync(IReadOnlyList<RuleLogEntry> entries, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return;
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO rule_log (account_id, at, rule_name, subject, sender, kind, done, notes) VALUES ($a, $at, $rule, $subject, $sender, $kind, $done, $notes);";
        foreach (var entry in entries)
        {
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$a", entry.AccountId.ToString());
            command.Parameters.AddWithValue("$at", entry.At.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$rule", Cut(entry.RuleName, 500));
            command.Parameters.AddWithValue("$subject", Cut(entry.Subject, 500));
            command.Parameters.AddWithValue("$sender", Cut(entry.Sender, 320));
            command.Parameters.AddWithValue("$kind", (int)entry.Kind);
            command.Parameters.AddWithValue("$done", string.Join(',', entry.Done.Select(d => ((int)d).ToString(CultureInfo.InvariantCulture))));
            command.Parameters.AddWithValue("$notes", JsonSerializer.Serialize(entry.Notes.Take(MaxNotes).Select(n => Cut(n, 500)).ToList()));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // The journal keeps the newest lines of each account only.
        command.Parameters.Clear();
        command.CommandText = "DELETE FROM rule_log WHERE account_id = $a AND id NOT IN (SELECT id FROM rule_log WHERE account_id = $a ORDER BY id DESC LIMIT $keep);";
        command.Parameters.AddWithValue("$keep", MailRules.JournalSize);
        var account = command.Parameters.Add("$a", SqliteType.Text);
        foreach (var accountId in entries.Select(e => e.AccountId).Distinct())
        {
            account.Value = accountId.ToString();
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<RuleLogEntry>> ListRuleLogAsync(AccountId accountId, int limit, CancellationToken cancellationToken) =>
        ReadAsync(
            $"SELECT at, account_id, rule_name, subject, sender, kind, done, notes FROM rule_log WHERE account_id = $a ORDER BY id DESC LIMIT {Math.Clamp(limit, 1, 1000)};",
            accountId,
            r => new RuleLogEntry(
                ParseDate(r.GetString(0)),
                ParseAccount(r.GetString(1)),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                (RuleLogKind)r.GetInt32(5),
                [.. r.GetString(6).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => (RuleAction)int.Parse(d, CultureInfo.InvariantCulture))],
                ReadNotes(r.GetString(7))),
            cancellationToken);

    public Task ClearRuleLogAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM rule_log WHERE account_id = $a;";
        command.Parameters.AddWithValue("$a", accountId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    /// <summary>
    /// A rule as kept: its JSON definition, or its older columns (one condition "contains", one action). A folder
    /// removed has emptied <c>folder_id</c> (and disabled the rule): its moves then have no folder. A definition
    /// that cannot be read leaves the rule disabled, with its older columns.
    /// </summary>
    private static MailRule ReadRule(SqliteDataReader r)
    {
        var folder = r.IsDBNull(6) ? (FolderId?)null : new FolderId(r.GetInt64(6));
        var definition = r.IsDBNull(9) ? null : RuleDefinitionJson.Read(r.GetString(9));
        var (conditions, actions) = definition ?? (
            RuleGroup.Of(RuleMatch.All, new RuleCondition((RuleField)r.GetInt32(3), RuleOperator.Contains, r.GetString(4))),
            (IReadOnlyList<RuleStep>)[new RuleStep((RuleAction)r.GetInt32(5), folder)]);
        if (folder is null)
        {
            actions = [.. actions.Select(a => a.Action == RuleAction.Move ? a with { Folder = null } : a)];
        }

        var enabled = r.GetInt64(7) != 0 && (r.IsDBNull(9) || definition is not null);
        return new MailRule(r.GetInt64(0), ParseAccount(r.GetString(1)), r.GetString(2), conditions, actions, enabled, r.GetInt32(8));
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];

    private static List<string> ReadNotes(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public Task AddPlacementsAsync(AccountId accountId, IReadOnlyList<RulePlacementRecord> placements, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(placements);
        if (placements.Count == 0)
        {
            return;
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO rule_placements (account_id, message_id, folder_id, rule_name, at) VALUES ($a, $m, $f, $rule, $at);";
        foreach (var placement in placements)
        {
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$a", accountId.ToString());
            command.Parameters.AddWithValue("$m", Cut(placement.MessageId, 998));
            command.Parameters.AddWithValue("$f", placement.Folder.Value);
            command.Parameters.AddWithValue("$rule", Cut(placement.Rule, 500));
            command.Parameters.AddWithValue("$at", placement.At.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // Only the newest places of each account are remembered.
        command.Parameters.Clear();
        command.CommandText = "DELETE FROM rule_placements WHERE account_id = $a AND id NOT IN (SELECT id FROM rule_placements WHERE account_id = $a ORDER BY id DESC LIMIT $keep);";
        command.Parameters.AddWithValue("$a", accountId.ToString());
        command.Parameters.AddWithValue("$keep", MailRules.PlacementsKept);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<RulePlacementRecord?> FindPlacementAsync(AccountId accountId, string messageId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT message_id, folder_id, rule_name, at FROM rule_placements WHERE account_id = $a AND message_id = $m ORDER BY id DESC LIMIT 1;";
        command.Parameters.AddWithValue("$a", accountId.ToString());
        command.Parameters.AddWithValue("$m", messageId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new RulePlacementRecord(reader.GetString(0), new FolderId(reader.GetInt64(1)), reader.GetString(2), ParseDate(reader.GetString(3)))
            : null;
    }, cancellationToken);

    private static AccountId ParseAccount(string value) => new(Guid.ParseExact(value, "N"));

    private static DateTimeOffset ParseDate(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private Task<IReadOnlyList<T>> ReadAsync<T>(string sql, AccountId accountId, Func<SqliteDataReader, T> read, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<T>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$a", accountId.ToString());
        var result = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(read(reader));
        }

        return result;
    }, cancellationToken);

    private Task ExecuteAsync(string sql, long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);
}
