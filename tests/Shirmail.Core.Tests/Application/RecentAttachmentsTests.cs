// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>The attachments downloaded last stay in memory, within bounds.</summary>
public sealed class RecentAttachmentsTests
{
    private static readonly AttachmentInfo Pdf = new("devis.pdf", "application/pdf", 1000, "2");

    private static RecentAttachments.Key KeyOf(uint uid, uint validity = 1) => new(default, validity, uid, 0, Pdf);

    [Fact]
    public void A_kept_file_comes_back_for_its_own_message_only()
    {
        var recent = new RecentAttachments();
        recent.Keep(KeyOf(7), [1, 2, 3]);

        Assert.True(recent.TryGet(KeyOf(7), out var content));
        Assert.Equal([1, 2, 3], content);
        Assert.False(recent.TryGet(KeyOf(8), out _));

        // The server numbered the folder again: the same number is another message.
        Assert.False(recent.TryGet(KeyOf(7, validity: 2), out _));
    }

    [Fact]
    public void The_least_recently_used_leave_when_the_total_is_reached()
    {
        var recent = new RecentAttachments();
        var third = (int)(RecentAttachments.MaxTotalBytes / 3);
        recent.Keep(KeyOf(1), new byte[third]);
        recent.Keep(KeyOf(2), new byte[third]);
        recent.Keep(KeyOf(3), new byte[third]);
        Assert.True(recent.TryGet(KeyOf(1), out _));

        recent.Keep(KeyOf(4), new byte[1000]);

        Assert.False(recent.TryGet(KeyOf(2), out _));
        Assert.True(recent.TryGet(KeyOf(1), out _));
        Assert.True(recent.TryGet(KeyOf(3), out _));
        Assert.True(recent.TryGet(KeyOf(4), out _));
    }

    [Fact]
    public void The_same_file_kept_twice_counts_once()
    {
        var recent = new RecentAttachments();
        for (var i = 0; i < 10; i++)
        {
            recent.Keep(KeyOf(1), new byte[RecentAttachments.MaxFileBytes]);
        }

        recent.Keep(KeyOf(2), new byte[RecentAttachments.MaxFileBytes]);
        Assert.True(recent.TryGet(KeyOf(1), out _));
        Assert.True(recent.TryGet(KeyOf(2), out _));
    }

    [Fact]
    public async Task A_download_reaches_its_destination_whole_and_a_large_one_is_not_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        using var destination = new MemoryStream();
        using (var copying = new RecentAttachments.Copying(destination))
        {
            await copying.WriteAsync(new byte[] { 1, 2 }, ct);
            await copying.WriteAsync(new byte[] { 3 }, ct);
            Assert.Equal([1, 2, 3], copying.Content);

            await copying.WriteAsync(new byte[RecentAttachments.MaxFileBytes], ct);
            Assert.Null(copying.Content);
            await copying.WriteAsync(new byte[] { 4 }, ct);
            Assert.Null(copying.Content);
        }

        // The destination is its owner's: still open, and complete.
        Assert.Equal(RecentAttachments.MaxFileBytes + 4, destination.Length);
        Assert.Equal(4, destination.ToArray()[^1]);
    }
}
