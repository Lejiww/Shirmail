// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Folders and subfolders on the server, against the real cache: created, renamed, moved, deleted without losing mail.</summary>
public sealed class ManageFoldersTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private SynchronizeAccount _sync = null!;
    private ManageFolders _folders = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server.AddFolder("Trash", SpecialFolder.Trash);
        _server.AddFolder("Clients/2024", SpecialFolder.None);
        _server.AddFolder("Clients/2024/Q1", SpecialFolder.None);
        _server.AddFolder("Banque", SpecialFolder.None);
        for (var i = 0; i < 3; i++)
        {
            _server["Clients/2024"].Add($"Invoice {i}");
        }

        for (var i = 0; i < 2; i++)
        {
            _server["Clients/2024/Q1"].Add($"Quote {i}", flags: MessageMarks.Flagged);
        }

        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var processor = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _sync = new SynchronizeAccount(access, _db.Mail, processor, NullLogger<SynchronizeAccount>.Instance);
        _folders = new ManageFolders(access, _db.Mail, NullLogger<ManageFolders>.Instance);
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        foreach (var path in new[] { "Clients/2024", "Clients/2024/Q1" })
        {
            await _sync.ExecuteAsync(_account.Id, (await FolderAsync(path)).Id, Ct);
        }
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private async Task<MailFolder> FolderAsync(string path) => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == path);

    private async Task<IReadOnlyList<string>> PathsAsync() => [.. (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Select(f => f.Path).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task A_folder_is_created_at_the_top_or_below_another_and_bad_names_never_reach_the_server()
    {
        var top = await _folders.CreateAsync(_account.Id, null, "  Factures ", Ct);
        Assert.True(top.Succeeded);
        Assert.Equal("Factures", top.Folder?.Path);

        var parent = await FolderAsync("Clients/2024");
        var below = await _folders.CreateAsync(_account.Id, parent.Id, "Q2", Ct);
        Assert.True(below.Succeeded);
        Assert.Equal("Clients/2024/Q2", below.Folder?.Path);
        Assert.Contains("Clients/2024/Q2", await PathsAsync());

        var commands = _server.Commands.Count;
        Assert.Equal(FolderProblem.AlreadyExists, (await _folders.CreateAsync(_account.Id, null, "factures", Ct)).Problem);
        Assert.Equal(FolderProblem.InvalidName, (await _folders.CreateAsync(_account.Id, null, "a/b", Ct)).Problem);
        Assert.Equal(FolderProblem.InvalidName, (await _folders.CreateAsync(_account.Id, null, "all*", Ct)).Problem);
        Assert.Equal(FolderProblem.EmptyName, (await _folders.CreateAsync(_account.Id, null, "   ", Ct)).Problem);
        Assert.Equal(commands, _server.Commands.Count);
    }

    [Fact]
    public async Task A_renamed_folder_takes_its_subfolders_and_keeps_its_cached_messages()
    {
        var before = await FolderAsync("Clients/2024");
        var result = await _folders.RenameAsync((await FolderAsync("Clients")).Id, "Customers", Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(["Banque", "Customers", "Customers/2024", "Customers/2024/Q1", "INBOX", "Sent", "Trash"], await PathsAsync());
        Assert.True(_server["Customers/2024/Q1"].Messages.Count == 2);

        // Same rows: the messages stay cached, nothing is downloaded again.
        var after = await FolderAsync("Customers/2024");
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(3, (await _db.Mail.GetMessagesAsync(after.Id, 0, 50, false, Ct)).Count);
        await _sync.ExecuteAsync(_account.Id, after.Id, Ct);
        Assert.Equal(3, (await _db.Mail.GetMessagesAsync(after.Id, 0, 50, false, Ct)).Count);
    }

    [Fact]
    public async Task A_folder_moves_below_another_with_its_subfolders_never_into_itself_and_back_to_the_top()
    {
        var year = await FolderAsync("Clients/2024");
        var moved = await _folders.MoveAsync(year.Id, (await FolderAsync("Banque")).Id, Ct);
        Assert.True(moved.Succeeded);
        Assert.Contains("Banque/2024/Q1", await PathsAsync());
        Assert.DoesNotContain("Clients/2024", await PathsAsync());

        var bank = await FolderAsync("Banque");
        Assert.Equal(FolderProblem.IntoItself, (await _folders.MoveAsync(bank.Id, (await FolderAsync("Banque/2024/Q1")).Id, Ct)).Problem);

        var top = await _folders.MoveAsync(year.Id, null, Ct);
        Assert.True(top.Succeeded);
        Assert.Contains("2024/Q1", await PathsAsync());

        // A move offers neither the folder, its subfolders nor its present parent.
        var all = await _db.Mail.GetFoldersAsync(_account.Id, Ct);
        var targets = ManageFolders.MoveTargets(all, all.Single(f => f.Path == "2024")).Select(f => f.Path).ToList();
        Assert.DoesNotContain("2024", targets);
        Assert.DoesNotContain("2024/Q1", targets);
        Assert.DoesNotContain("Trash", targets);
        Assert.Contains("Banque", targets);
    }

    [Fact]
    public async Task Deleting_a_folder_puts_every_message_of_it_and_its_subfolders_in_the_trash_first()
    {
        var clients = await FolderAsync("Clients");
        var (problem, plan) = await _folders.PlanDeleteAsync(clients.Id, Ct);
        Assert.Equal(FolderProblem.None, problem);
        Assert.Equal(3, plan!.Folders.Count);
        Assert.Equal(5, plan.Messages);

        var result = await _folders.DeleteAsync(clients.Id, null, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(5, result.MovedToTrash);
        Assert.Equal(5, _server["Trash"].Messages.Count);
        Assert.Equal(["Banque", "INBOX", "Sent", "Trash"], await PathsAsync());

        // Deepest first: a folder is only deleted once empty, and after its subfolders.
        var deletes = _server.Commands.Where(c => c.StartsWith("DELETE ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["DELETE Clients/2024/Q1", "DELETE Clients/2024", "DELETE Clients"], deletes);
    }

    [Fact]
    public async Task Special_folders_are_never_changed_and_nothing_is_deleted_without_a_trash()
    {
        var inbox = await FolderAsync("INBOX");
        Assert.Equal(FolderProblem.SpecialFolder, (await _folders.RenameAsync(inbox.Id, "Mail", Ct)).Problem);
        Assert.Equal(FolderProblem.SpecialFolder, (await _folders.MoveAsync(inbox.Id, (await FolderAsync("Banque")).Id, Ct)).Problem);
        Assert.Equal(FolderProblem.SpecialFolder, (await _folders.PlanDeleteAsync((await FolderAsync("Trash")).Id, Ct)).Problem);

        _server.RemoveFolder("Trash");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        var clients = await FolderAsync("Clients");
        Assert.Equal(FolderProblem.NoTrash, (await _folders.DeleteAsync(clients.Id, null, Ct)).Problem);
        Assert.Equal(3, _server["Clients/2024"].Messages.Count);
        Assert.DoesNotContain(_server.Commands, c => c.StartsWith("DELETE ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_change_the_server_refuses_is_reported_and_the_folders_stay_as_they_were()
    {
        _server.RefuseWrites = true;
        var result = await _folders.RenameAsync((await FolderAsync("Banque")).Id, "Bank", Ct);

        Assert.False(result.Succeeded);
        Assert.NotEqual(SyncStatus.Success, result.Status);
        Assert.Contains("Banque", await PathsAsync());
        Assert.DoesNotContain("Bank", await PathsAsync());
    }
}
