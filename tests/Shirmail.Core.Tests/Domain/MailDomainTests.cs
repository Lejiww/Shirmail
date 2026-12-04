// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Domain;

public sealed class MailDomainTests
{
    [Theory]
    [InlineData("INBOX", "INBOX", SpecialFolder.Inbox)]
    [InlineData("inbox", "inbox", SpecialFolder.Inbox)]
    [InlineData("Sent Items", "Sent Items", SpecialFolder.Sent)]
    [InlineData("INBOX.Brouillons", "Brouillons", SpecialFolder.Drafts)]
    [InlineData("[Gmail]/Spam", "Spam", SpecialFolder.Junk)]
    [InlineData("Clients", "Clients", SpecialFolder.None)]
    [InlineData("Projects/INBOX", "INBOX", SpecialFolder.None)]
    public void Folder_roles_are_detected_from_names(string path, string name, SpecialFolder expected) =>
        Assert.Equal(expected, SpecialFolderDetector.Detect(path, name));

    [Fact]
    public void One_folder_keeps_each_role_the_advertised_then_the_shallowest()
    {
        var roles = SpecialFolderDetector.OnePerRole(
        [
            ("INBOX", '/', SpecialFolder.Inbox, true),
            ("Projects/Archive", '/', SpecialFolder.Archive, false),
            ("Archive", '/', SpecialFolder.Archive, true),
            ("Archives", '/', SpecialFolder.Archive, false),
            ("Old/Sent", '/', SpecialFolder.Sent, false),
            ("Sent", '/', SpecialFolder.Sent, false),
            ("Clients", '/', SpecialFolder.None, false),
            ("Clients/INBOX", '/', SpecialFolder.Inbox, false),
        ]);

        Assert.Equal(
            [SpecialFolder.Inbox, SpecialFolder.None, SpecialFolder.Archive, SpecialFolder.None, SpecialFolder.None, SpecialFolder.Sent, SpecialFolder.None, SpecialFolder.Inbox],
            roles);
    }

    [Fact]
    public void Preview_is_single_line_and_bounded()
    {
        var preview = MessageText.ToPreview("  Hello,\r\n\r\n\tthis   is\na test " + new string('x', 500), 40);
        Assert.Equal(40, preview.Length);
        Assert.StartsWith("Hello, this is a test", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Bidirectional_overrides_are_removed_but_line_breaks_kept()
    {
        var cleaned = MessageText.StripInvisibleControls("evil‮gnp.exe\nnext\u0007line");
        Assert.Equal("evilgnp.exe\nnextline", cleaned);
    }

    [Fact]
    public void Special_folders_sort_before_user_folders()
    {
        var inbox = Folder("INBOX", SpecialFolder.Inbox);
        var sent = Folder("Sent", SpecialFolder.Sent);
        var custom = Folder("Clients", SpecialFolder.None);
        Assert.True(inbox.SortRank < sent.SortRank);
        Assert.True(sent.SortRank < custom.SortRank);
        Assert.True(sent.IsSystem);
        Assert.False(custom.IsSystem);
    }

    [Fact]
    public void Address_label_falls_back_to_address() =>
        Assert.Equal("ada@example.org", new MailboxAddress(" ", "ada@example.org").Label);

    private static MailFolder Folder(string path, SpecialFolder role) =>
        new(new FolderId(1), Shirmail.Domain.Accounts.AccountId.New(), path, path, '/', role, 0, 0, true);
}
