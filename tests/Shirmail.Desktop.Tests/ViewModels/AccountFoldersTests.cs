// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.ViewModels;

/// <summary>The folders of an account section of the navigation, refreshed with the counters of every account.</summary>
public sealed class AccountFoldersTests
{
    private static readonly Account Ada = Account.Create(
        new ManualAccountSettings(
            "Ada",
            "ada@example.org",
            "ada",
            new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint("smtp.example.org", 587, TransportSecurity.StartTls)),
        DateTimeOffset.UnixEpoch);

    private static IReadOnlyList<MailFolder> Folders(int unread) =>
    [
        new(new FolderId(1), Ada.Id, "INBOX", "INBOX", '/', SpecialFolder.Inbox, unread, 40, true),
        new(new FolderId(2), Ada.Id, "Sent", "Sent", '/', SpecialFolder.Sent, 0, 10, true),
        new(new FolderId(3), Ada.Id, "Clients", "Clients", '/', SpecialFolder.None, 2, 5, true),
    ];

    [Fact]
    public void The_same_folders_again_change_nothing_and_a_new_counter_only_its_row()
    {
        var item = new AccountItemViewModel(Ada, TestLanguages.CreateLocalizer("en"), new FolderExpansion());
        item.ShowFolders(Folders(unread: 3));
        var inbox = item.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Inbox);
        var clients = item.UserFolders.Single();
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        item.SystemFolders.CollectionChanged += (_, e) => changes.Add("SystemFolders");
        item.UserFolders.CollectionChanged += (_, e) => changes.Add("UserFolders");

        item.ShowFolders(Folders(unread: 3));
        Assert.Empty(changes);

        // Only the row of the folder whose counter changed is rebuilt; the others keep their instance.
        var sent = item.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Sent);
        item.ShowFolders(Folders(unread: 4));
        Assert.Equal(4, item.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Inbox).Folder.UnreadCount);
        Assert.NotSame(inbox, item.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Inbox));
        Assert.Same(sent, item.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Sent));
        Assert.Same(clients, item.UserFolders.Single());
        Assert.Single(changes, c => c == "SystemFolders");
        Assert.DoesNotContain("UserFolders", changes);
    }
}
