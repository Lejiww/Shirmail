// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Domain;

/// <summary>The folder tree built from IMAP paths, whatever the delimiter, with missing parents and look-alike names.</summary>
public sealed class FolderTreeTests
{
    private static readonly AccountId Account = AccountId.New();
    private static long _next;

    private static MailFolder Folder(string path, char? delimiter = '/', SpecialFolder role = SpecialFolder.None, string? name = null) =>
        new(new FolderId(Interlocked.Increment(ref _next)), Account, path, name ?? path, delimiter, role, 0, 0, true);

    [Fact]
    public void Subfolders_hang_from_their_parent_in_order()
    {
        var folders = new[] { Folder("Banque"), Folder("Banque/CIC"), Folder("Banque/CIC/2024"), Folder("Free"), Folder("Free/Mobile") };

        var tree = FolderTree.Build(folders);

        Assert.Equal(["Banque", "Banque/CIC", "Banque/CIC/2024", "Free", "Free/Mobile"], tree.Select(n => n.Folder.Path));
        Assert.Equal([0, 1, 2, 0, 1], tree.Select(n => n.Depth));
        Assert.Equal(["Banque", "CIC", "2024", "Free", "Mobile"], tree.Select(n => n.Label));
        Assert.Equal("Banque/CIC", tree[2].Parent?.Path);
        Assert.Equal(["Banque/CIC"], tree[0].Children.Select(c => c.Path));
    }

    [Fact]
    public void A_dot_delimiter_puts_folders_under_the_inbox()
    {
        var folders = new[]
        {
            Folder("INBOX", '.', SpecialFolder.Inbox, "INBOX"),
            Folder("INBOX.Back-office", '.', name: "Back-office"),
            Folder("INBOX.Back-office.ADC Isolation", '.', name: "ADC Isolation"),
        };

        var tree = FolderTree.Build(folders);

        Assert.Equal([0, 1, 2], tree.Select(n => n.Depth));
        Assert.Equal("ADC Isolation", tree[2].Label);
    }

    [Fact]
    public void A_folder_whose_parent_is_not_listed_hangs_from_the_closest_one_known()
    {
        var folders = new[] { Folder("A"), Folder("A/B/C"), Folder("[Gmail]/Important", name: "Important") };

        var tree = FolderTree.Build(folders);

        var c = tree.Single(n => n.Folder.Path == "A/B/C");
        Assert.Equal("A", c.Parent?.Path);
        Assert.Equal("B / C", c.Label);
        var important = tree.Single(n => n.Folder.Path == "[Gmail]/Important");
        Assert.Null(important.Parent);
        Assert.Equal("Important", important.Label);
    }

    [Fact]
    public void A_look_alike_name_is_not_a_subfolder_and_a_subtree_is_listed_deepest_first()
    {
        var clients = Folder("Clients");
        var folders = new[] { clients, Folder("Clients2"), Folder("Clients/2024"), Folder("Clients/2024/Q1") };

        Assert.False(FolderTree.IsWithin(folders[1], clients));
        Assert.True(FolderTree.IsWithin(folders[3], clients));
        Assert.Equal(["Clients/2024/Q1", "Clients/2024", "Clients"], FolderTree.SubtreeDeepestFirst(folders, clients).Select(f => f.Path));
        Assert.Null(FolderTree.ParentPath("Clients", '/'));
        Assert.Equal("Clients/2024", FolderTree.ParentPath("Clients/2024/Q1", '/'));
        Assert.Null(FolderTree.ParentPath("Clients/2024", null));
    }

    [Theory]
    [InlineData("Factures", '/', FolderProblem.None)]
    [InlineData("  ", '/', FolderProblem.EmptyName)]
    [InlineData("a/b", '/', FolderProblem.InvalidName)]
    [InlineData("a.b", '.', FolderProblem.InvalidName)]
    [InlineData("a.b", '/', FolderProblem.None)]
    [InlineData("100%", '/', FolderProblem.InvalidName)]
    [InlineData("Électricité réseaux", '/', FolderProblem.None)]
    public void Folder_names_are_checked_before_reaching_the_server(string name, char delimiter, FolderProblem expected) =>
        Assert.Equal(expected, ManageFolders.CheckName(name, delimiter));
}
