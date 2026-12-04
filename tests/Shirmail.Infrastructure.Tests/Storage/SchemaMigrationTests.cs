// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Data.Sqlite;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>
/// Rows owned by an account or a folder go with it, an existing database migrates with its data, and the
/// message of an invitation is found by the exact UID of its event.
/// </summary>
public sealed class SchemaMigrationTests : IAsyncDisposable
{
    private const string Gone = "0000000000000000000000000000dead";

    private readonly TempDatabase _db = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Builds a plain database at an older schema version, from the embedded migrations.</summary>
    private static void CreateAtVersion(string path, int version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());
        connection.Open();
        var assembly = typeof(SqliteDatabase).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var file = name[(name.IndexOf(".Migrations.", StringComparison.Ordinal) + ".Migrations.".Length)..];
            if (int.Parse(file.AsSpan(0, 4), System.Globalization.CultureInfo.InvariantCulture) > version)
            {
                continue;
            }

            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            Execute(connection, reader.ReadToEnd());
        }

        Execute(connection, $"PRAGMA user_version = {version};");
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = await _db.Database.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<(Account Account, MailFolder Inbox, MailFolder Clients)> AccountWithFoldersAsync()
    {
        var account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(account, Ct);
        var folders = await _db.Mail.SaveFoldersAsync(
            account.Id,
            [new RemoteFolder("INBOX", "Inbox", '/', SpecialFolder.Inbox, true), new RemoteFolder("Clients", "Clients", '/', SpecialFolder.None, true)],
            Ct);
        return (account, folders.Single(f => f.Path == "INBOX"), folders.Single(f => f.Path == "Clients"));
    }

    private async Task<IReadOnlyList<MessageSummary>> AddMessagesAsync(MailFolder folder, int count, DateTimeOffset? date = null)
    {
        var messages = Enumerable.Range(1, count)
            .Select(i => new RemoteMessage((uint)i, "Subject " + i, new MailboxAddress("Bob", "bob@example.org"), [new MailboxAddress(null, "ada@example.org")], date ?? DateTimeOffset.UtcNow.AddMinutes(-i), "preview", MessageMarks.None, false, 100, $"<m{i}@example.org>"))
            .ToList();
        await _db.Mail.ApplySyncAsync(new FolderSyncBatch(folder.Id, new FolderStatus(7, (uint)count + 1, count, count, 0), messages, null), Ct);
        return await _db.Mail.GetMessagesAsync(folder.Id, 0, count, false, Ct);
    }

    [Fact]
    public async Task An_existing_database_migrates_and_drops_what_removed_accounts_and_folders_left()
    {
        const string account = "0123456789abcdef0123456789abcdef";
        CreateAtVersion(_db.Path, 34);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _db.Path, ForeignKeys = true, Pooling = false }.ToString()))
        {
            connection.Open();
            Execute(connection, $"""
                INSERT INTO accounts (id, display_name, email, user_name, imap_host, imap_port, imap_security, smtp_host, smtp_port, smtp_security, created_at)
                VALUES ('{account}', 'Ada', 'ada@example.org', 'ada', 'imap.example.org', 993, 1, 'smtp.example.org', 587, 2, '2026-01-01T00:00:00Z');
                INSERT INTO folders (id, account_id, path, name, role, selectable) VALUES (1, '{account}', 'INBOX', 'Inbox', 1, 1), (2, '{account}', 'Clients', 'Clients', 0, 1);
                INSERT INTO mail_rules (account_id, name, field, text, action, folder_id) VALUES
                    ('{account}', 'kept', 0, 'a', 0, 2), ('{account}', 'lost folder', 0, 'b', 0, 99), ('{Gone}', 'orphan', 0, 'c', 0, NULL);
                INSERT INTO cleanup_policies (account_id, folder_id, older_than_days, action) VALUES ('{account}', 1, 30, 0), ('{account}', 99, 30, 0), ('{Gone}', 98, 30, 0);
                INSERT INTO cleanup_log (at, account_id, folder_id, action, count) VALUES ('2026-01-01', '{account}', 1, 0, 3), ('2026-01-01', '{Gone}', 98, 0, 4);
                INSERT INTO calendars (id, account_id, name, source, remote_url, remote_tag) VALUES (5, NULL, 'Old work', 1, 'https://dav.example.org/cal/', 'tag');
                INSERT INTO calendar_events (calendar_id, uid, title, start_utc, end_utc, time_zone, updated_at, href, etag)
                    VALUES (5, 'event-1', 'Review', '2026-01-02T10:00:00Z', '2026-01-02T11:00:00Z', 'UTC', '2026-01-01', '/cal/event-1.ics', '"1"');
                INSERT INTO calendar_changes (calendar_id, uid, queued_at) VALUES (5, 'event-1', '2026-01-01');
                INSERT INTO messages (id, folder_id, uid, uid_validity, subject, to_json, date_utc, preview, flags, has_attachments, size)
                    VALUES (10, 1, 1, 7, 'Planning meeting', '[]', 1767225600, 'preview', 0, 1, 10);
                INSERT INTO message_contents (message_id, plain_text, had_html, cc_json, attachments_json, fetched_at, calendar)
                    VALUES (10, 'quarterly roadmap', 0, '[]', '[]', '2026-01-01',
                            'BEGIN:VCALENDAR' || char(13) || char(10) || 'BEGIN:VEVENT' || char(13) || char(10) || 'UID:040000008200E00074C5B7101A82E0080000000' || char(13) || char(10) || ' 0ABCDEF' || char(13) || char(10) || 'END:VEVENT' || char(13) || char(10) || 'END:VCALENDAR');
                UPDATE folders SET uid_validity = 7 WHERE id = 1;
                """);
        }

        Assert.Equal(SqliteDatabase.LatestVersion, await _db.Database.GetSchemaVersionAsync(Ct));
        Assert.Equal(2, await ScalarAsync("SELECT count(*) FROM mail_rules;"));
        Assert.Equal(0, await ScalarAsync("SELECT enabled FROM mail_rules WHERE name = 'lost folder' AND folder_id IS NULL;"));
        Assert.Equal(1, await ScalarAsync("SELECT enabled FROM mail_rules WHERE name = 'kept' AND folder_id = 2;"));
        var rules = await new SqliteMailRuleStore(_db.Database).ListRulesAsync(new AccountId(Guid.ParseExact(account, "N")), Ct);
        var kept = rules.Single(r => r.Name == "kept");
        Assert.Equal(new RuleCondition(RuleField.From, RuleOperator.Contains, "a"), Assert.Single(kept.Conditions.Conditions));
        Assert.Equal(new RuleStep(RuleAction.Move, new FolderId(2)), Assert.Single(kept.Actions));
        Assert.Null(Assert.Single(rules.Single(r => r.Name == "lost folder").Actions).Folder);
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM cleanup_policies;"));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM cleanup_log;"));
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM calendar_changes;"));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM calendars WHERE id = 5 AND source = 0 AND remote_url IS NULL AND remote_tag IS NULL;"));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM calendar_events WHERE href IS NULL AND etag IS NULL;"));

        // The UID of the cached invitation was filled in (folded line joined), and the text is still searchable.
        Assert.Equal(new MessageKey(10), await _db.Mail.FindByCalendarUidAsync("040000008200E00074C5B7101A82E00800000000ABCDEF", Ct));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM messages_fts WHERE messages_fts MATCH 'roadmap';"));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM messages_fts WHERE messages_fts MATCH 'planning';"));
    }

    [Fact]
    public async Task Removing_an_account_removes_its_rules_policies_and_journal()
    {
        var (account, inbox, clients) = await AccountWithFoldersAsync();
        var rules = new SqliteMailRuleStore(_db.Database);
        await rules.SaveRuleAsync(MailRule.Simple(account.Id, "Clients", RuleField.From, "client", RuleAction.Move, clients.Id, true), Ct);
        await rules.SavePolicyAsync(new CleanupPolicy(0, account.Id, inbox.Id, 30, CleanupAction.Archive, true, null), Ct);
        await rules.AddLogAsync(new CleanupLogEntry(DateTimeOffset.UtcNow, account.Id, inbox.Id, CleanupAction.Archive, 2), Ct);

        await _db.Accounts.DeleteAsync(account.Id, Ct);

        Assert.Equal(0, await ScalarAsync("SELECT (SELECT count(*) FROM mail_rules) + (SELECT count(*) FROM cleanup_policies) + (SELECT count(*) FROM cleanup_log);"));
    }

    [Fact]
    public async Task A_rule_with_nested_conditions_and_several_actions_is_kept_whole()
    {
        var (account, _, clients) = await AccountWithFoldersAsync();
        var store = new SqliteMailRuleStore(_db.Database);
        var conditions = new RuleGroup(
            RuleMatch.All,
            [new RuleCondition(RuleField.From, RuleOperator.EndsWith, "@bank.test"), new RuleCondition(RuleField.Header, RuleOperator.Is, "1", "X-Priority")],
            [RuleGroup.Of(RuleMatch.Any, new RuleCondition(RuleField.Body, RuleOperator.Matches, @"\d+ EUR"), new RuleCondition(RuleField.Script, RuleOperator.IsTrue, "return message.size > 10;")),
             RuleGroup.Of(RuleMatch.None, new RuleCondition(RuleField.HasAttachment, RuleOperator.IsTrue))]);
        IReadOnlyList<RuleStep> actions = [new(RuleAction.Flag), new(RuleAction.Notify, Value: "Bank: {subject}"), new(RuleAction.Move, clients.Id), new(RuleAction.StopRules)];
        var saved = await store.SaveRuleAsync(new MailRule(0, account.Id, "Bank", conditions, actions, true, 0), Ct);

        var read = Assert.Single(await store.ListRulesAsync(account.Id, Ct));
        Assert.True(read.Same(saved));

        // A second rule goes after it, and the order can change.
        var other = await store.SaveRuleAsync(MailRule.Simple(account.Id, "Other", RuleField.Subject, "x", RuleAction.Archive), Ct);
        await store.ReorderRulesAsync(account.Id, [other.Id, saved.Id], Ct);
        Assert.Equal(["Other", "Bank"], (await store.ListRulesAsync(account.Id, Ct)).Select(r => r.Name));
    }

    [Fact]
    public async Task A_definition_this_version_cannot_read_leaves_the_rule_disabled()
    {
        var (account, _, _) = await AccountWithFoldersAsync();
        var store = new SqliteMailRuleStore(_db.Database);
        await store.SaveRuleAsync(MailRule.Simple(account.Id, "Future", RuleField.Subject, "x", RuleAction.Archive), Ct);
        await ScalarAsync("UPDATE mail_rules SET definition = '{\"version\":9,\"conditions\":{\"match\":\"Someday\"},\"actions\":[]}' RETURNING 0;");

        var rule = Assert.Single(await store.ListRulesAsync(account.Id, Ct));
        Assert.False(rule.Enabled);
        Assert.Equal(RuleAction.Archive, Assert.Single(rule.Actions).Action);
    }

    [Fact]
    public async Task The_rules_journal_keeps_the_newest_lines_and_can_be_cleared()
    {
        var (account, _, _) = await AccountWithFoldersAsync();
        var store = new SqliteMailRuleStore(_db.Database);
        var entries = Enumerable.Range(0, MailRules.JournalSize + 5)
            .Select(i => new RuleLogEntry(DateTimeOffset.UtcNow, account.Id, "Rule", $"Subject {i}", "a@b.test", RuleLogKind.Applied, [RuleAction.MarkRead, RuleAction.Move], [$"note {i}"]))
            .ToList();
        await store.AddRuleLogAsync(entries, Ct);

        var log = await store.ListRuleLogAsync(account.Id, 1000, Ct);
        Assert.Equal(MailRules.JournalSize, log.Count);
        Assert.Equal($"Subject {MailRules.JournalSize + 4}", log[0].Subject);
        Assert.Equal([RuleAction.MarkRead, RuleAction.Move], log[0].Done);
        Assert.Equal([$"note {MailRules.JournalSize + 4}"], log[0].Notes);

        await _db.Accounts.DeleteAsync(account.Id, Ct);
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM rule_log;"));
    }

    [Fact]
    public async Task A_removed_folder_disables_the_rules_moving_to_it_and_takes_its_policies()
    {
        var (account, inbox, clients) = await AccountWithFoldersAsync();
        var rules = new SqliteMailRuleStore(_db.Database);
        await rules.SaveRuleAsync(MailRule.Simple(account.Id, "Clients", RuleField.From, "client", RuleAction.Move, clients.Id, true), Ct);
        await rules.SavePolicyAsync(new CleanupPolicy(0, account.Id, clients.Id, 30, CleanupAction.Archive, true, null), Ct);
        await rules.SavePolicyAsync(new CleanupPolicy(0, account.Id, inbox.Id, 30, CleanupAction.Archive, true, null), Ct);

        await _db.Mail.SaveFoldersAsync(account.Id, [new RemoteFolder("INBOX", "Inbox", '/', SpecialFolder.Inbox, true)], Ct);

        var rule = Assert.Single(await rules.ListRulesAsync(account.Id, Ct));
        Assert.Null(rule.Actions[0].Folder);
        Assert.False(rule.Enabled);
        Assert.Equal(inbox.Id, Assert.Single(await rules.ListPoliciesAsync(account.Id, Ct)).Folder);
    }

    [Fact]
    public async Task A_rule_saved_after_being_removed_is_kept_and_a_removed_policy_is_not_brought_back()
    {
        var (account, inbox, _) = await AccountWithFoldersAsync();
        var rules = new SqliteMailRuleStore(_db.Database);
        var rule = await rules.SaveRuleAsync(MailRule.Simple(account.Id, "Read", RuleField.From, "news", RuleAction.MarkRead, null, true), Ct);
        var policy = await rules.SavePolicyAsync(new CleanupPolicy(0, account.Id, inbox.Id, 30, CleanupAction.Archive, true, null), Ct);
        await rules.DeleteRuleAsync(rule.Id, Ct);
        await rules.DeletePolicyAsync(policy.Id, Ct);

        var saved = await rules.SaveRuleAsync(rule with { Name = "Read news" }, Ct);
        await rules.SavePolicyAsync(policy with { LastRun = DateTimeOffset.UtcNow }, Ct);

        Assert.Equal("Read news", Assert.Single(await rules.ListRulesAsync(account.Id, Ct)).Name);
        Assert.NotEqual(0, saved.Id);
        Assert.Empty(await rules.ListPoliciesAsync(account.Id, Ct));
    }

    [Fact]
    public async Task A_calendar_of_a_removed_account_becomes_a_local_calendar_with_its_events()
    {
        var (account, _, _) = await AccountWithFoldersAsync();
        var calendars = new SqliteCalendarStore(_db.Database);
        var calendar = await calendars.SaveCalendarAsync(new CalendarInfo(default, account.Id, "Work", CalendarSource.CalDav) { RemoteUrl = new Uri("https://dav.example.org/cal/") }, Ct);
        await using (var connection = await _db.Database.OpenAsync(Ct))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                INSERT INTO calendar_events (calendar_id, uid, title, start_utc, end_utc, time_zone, updated_at, href, etag)
                VALUES ({calendar.Id.Value}, 'event-1', 'Review', '2026-01-02T10:00:00Z', '2026-01-02T11:00:00Z', 'UTC', '2026-01-01', '/cal/event-1.ics', '"1"');
                INSERT INTO calendar_changes (calendar_id, uid, queued_at) VALUES ({calendar.Id.Value}, 'event-1', '2026-01-01');
                """;
            await command.ExecuteNonQueryAsync(Ct);
        }

        await _db.Accounts.DeleteAsync(account.Id, Ct);

        var kept = Assert.Single(await calendars.ListCalendarsAsync(Ct));
        Assert.Null(kept.AccountId);
        Assert.Equal(CalendarSource.Local, kept.Source);
        Assert.Null(kept.RemoteUrl);
        Assert.Empty(await calendars.PendingChangesAsync(kept.Id, Ct));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM calendar_events WHERE href IS NULL;"));
    }

    [Fact]
    public async Task A_deleted_event_and_its_queued_change_are_written_together_or_not_at_all()
    {
        var (account, _, _) = await AccountWithFoldersAsync();
        var calendars = new SqliteCalendarStore(_db.Database);
        var calendar = await calendars.SaveCalendarAsync(new CalendarInfo(default, account.Id, "Work", CalendarSource.CalDav) { RemoteUrl = new Uri("https://dav.example.org/cal/") }, Ct);
        long id;
        await using (var connection = await _db.Database.OpenAsync(Ct))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                INSERT INTO calendar_events (calendar_id, uid, title, start_utc, end_utc, time_zone, updated_at)
                VALUES ({calendar.Id.Value}, 'event-1', 'Review', '2026-01-02T10:00:00Z', '2026-01-02T11:00:00Z', 'UTC', '2026-01-01');
                SELECT last_insert_rowid();
                """;
            id = (long)(await command.ExecuteScalarAsync(Ct))!;
            command.CommandText = "CREATE TRIGGER refuse_delete BEFORE DELETE ON calendar_events BEGIN SELECT RAISE(ABORT, 'refused'); END;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<SqliteException>(() => calendars.DeleteEventAsync(new CalendarEventId(id), Ct));

        Assert.Empty(await calendars.PendingChangesAsync(calendar.Id, Ct));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM calendar_events;"));
    }

    [Fact]
    public async Task An_invitation_is_found_by_the_exact_uid_of_its_event()
    {
        var (_, inbox, _) = await AccountWithFoldersAsync();
        var messages = await AddMessagesAsync(inbox, 3);
        static string Invitation(string uid) =>
            $"BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nBEGIN:VALARM\r\nUID:alarm-{uid}\r\nEND:VALARM\r\nUID:{uid[..5]}\r\n {uid[5..]}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        await _db.Mail.SaveContentAsync(new MessageContent(messages[0].Key, "a", false, [], []) { Calendar = Invitation("meeting-abcdef") }, Ct);
        await _db.Mail.SaveContentAsync(new MessageContent(messages[1].Key, "b", false, [], []) { Calendar = Invitation("meeting-abc") }, Ct);
        await _db.Mail.SaveContentAsync(new MessageContent(messages[2].Key, "UID:meeting-x mentioned in the text", false, [], []), Ct);

        Assert.Equal(messages[1].Key, await _db.Mail.FindByCalendarUidAsync("meeting-abc", Ct));
        Assert.Equal(messages[0].Key, await _db.Mail.FindByCalendarUidAsync("meeting-abcdef", Ct));
        Assert.Null(await _db.Mail.FindByCalendarUidAsync("meeting", Ct));
        Assert.Null(await _db.Mail.FindByCalendarUidAsync("alarm-meeting-abc", Ct));
        Assert.Null(await _db.Mail.FindByCalendarUidAsync("meeting-x", Ct));
    }

    [Fact]
    public async Task The_content_of_a_message_removed_meanwhile_is_not_cached()
    {
        var (_, inbox, _) = await AccountWithFoldersAsync();
        var message = Assert.Single(await AddMessagesAsync(inbox, 1));
        await _db.Mail.RemoveLocallyAsync([message.Key], Ct);

        await _db.Mail.SaveContentAsync(new MessageContent(message.Key, "text", false, [], [new AttachmentInfo("a.pdf", "application/pdf", 10, null)]), Ct);

        Assert.Null(await _db.Mail.GetContentAsync(message.Key, Ct));
    }

    [Fact]
    public async Task A_synchronization_removes_many_messages_at_once_and_keeps_the_others()
    {
        var (_, inbox, _) = await AccountWithFoldersAsync();
        await AddMessagesAsync(inbox, 900);
        var kept = new Dictionary<uint, MessageMarks> { [3] = MessageMarks.Seen, [899] = MessageMarks.None };

        await _db.Mail.ApplySyncAsync(new FolderSyncBatch(inbox.Id, new FolderStatus(7, 901, 2, 1, 0), [], new KnownWindow(1, kept)), Ct);

        var left = await _db.Mail.GetMessagesAsync(inbox.Id, 0, 1000, false, Ct);
        Assert.Equal([3u, 899u], left.Select(m => m.Uid).Order());
        Assert.Equal(MessageMarks.Seen, left.Single(m => m.Uid == 3).Flags);
    }

    [Fact]
    public async Task Correspondents_are_learned_from_recent_messages_only()
    {
        var (_, inbox, clients) = await AccountWithFoldersAsync();
        await AddMessagesAsync(inbox, 1);
        await _db.Mail.ApplySyncAsync(
            new FolderSyncBatch(
                clients.Id,
                new FolderStatus(8, 2, 1, 1, 0),
                [new RemoteMessage(1, "Old", new MailboxAddress("Old", "old@example.org"), [], DateTimeOffset.UtcNow.AddYears(-5), "p", MessageMarks.None, false, 10, "<old@example.org>")],
                null),
            Ct);

        var correspondents = await _db.Mail.GetCorrespondentsAsync(10, Ct);

        Assert.Contains(correspondents, c => c.Address.Address == "bob@example.org");
        Assert.DoesNotContain(correspondents, c => c.Address.Address == "old@example.org");
    }

    [Fact]
    public async Task Due_drafts_are_listed_with_their_attachments_and_a_removed_draft_saved_again_is_kept()
    {
        var (account, _, _) = await AccountWithFoldersAsync();
        var drafts = new SqliteDraftStore(_db.Database);
        var now = DateTimeOffset.UtcNow;
        Draft New(string subject, DateTimeOffset? at, params DraftAttachment[] attachments) =>
            new(default, account.Id, "bob@example.org", string.Empty, string.Empty, subject, "body", [.. attachments], $"<{subject}@example.org>", null, [], null, now) { ScheduledAt = at };

        var later = await drafts.SaveAsync(New("later", now.AddHours(1)), Ct);
        await drafts.SaveAsync(New("plain", null), Ct);
        await drafts.SaveAsync(New("second", now.AddMinutes(-1), new DraftAttachment("b.txt", "text/plain", [2]), new DraftAttachment("c.txt", "text/plain", [3])), Ct);
        await drafts.SaveAsync(New("first", now.AddMinutes(-5), new DraftAttachment("a.txt", "text/plain", [1])), Ct);

        var due = await drafts.ListDueAsync(account.Id, now, Ct);

        Assert.Equal(["first", "second"], due.Select(d => d.Subject));
        Assert.Equal(["a.txt"], due[0].Attachments.Select(a => a.FileName));
        Assert.Equal(["b.txt", "c.txt"], due[1].Attachments.Select(a => a.FileName));

        await drafts.DeleteAsync(later.Id, Ct);
        var saved = await drafts.SaveAsync(later with { Subject = "later, edited" }, Ct);
        Assert.Equal("later, edited", (await drafts.GetAsync(saved.Id, Ct))?.Subject);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();
}
