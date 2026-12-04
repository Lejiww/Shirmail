// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>Part numbers of attachments listed without them (message downloaded in one request).</summary>
public sealed class AttachmentPartsTests
{
    private static readonly AttachmentInfo Pdf = new("devis.pdf", "application/pdf", 1000, null);
    private static readonly AttachmentInfo Photo = new("photo.jpg", "image/jpeg", 2000, null);

    [Fact]
    public async Task Known_part_numbers_ask_nothing_from_the_server()
    {
        var session = new Session([]);
        IReadOnlyList<AttachmentInfo> known = [Pdf with { PartSpecifier = "2" }];

        Assert.Same(known, await AttachmentParts.ResolveAsync(session, 7, known, TestContext.Current.CancellationToken));
        Assert.Equal(0, session.Requests);
    }

    [Fact]
    public async Task Parts_are_matched_by_position_then_by_name_in_one_request()
    {
        // The server lists one more part (a forwarded message) before them: the position no longer matches.
        var session = new Session([new("Fwd.eml", "message/rfc822", 500, "2"), Pdf with { PartSpecifier = "3" }, Photo with { PartSpecifier = "4" }]);

        var resolved = await AttachmentParts.ResolveAsync(session, 7, [Pdf, Photo, new("gone.txt", "text/plain", 1, null)], TestContext.Current.CancellationToken);

        Assert.Equal(["3", "4", null], resolved.Select(a => a.PartSpecifier));
        Assert.Equal(1, session.Requests);
    }

    private sealed class Session(IReadOnlyList<AttachmentInfo> parts) : IImapSession
    {
        public int Requests { get; private set; }

        public Task<IReadOnlyList<AttachmentInfo>> FetchAttachmentsAsync(uint uid, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(parts);
        }

        public Task<bool> IsAliveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<InboxChange> WaitForInboxChangeAsync(TimeSpan renewEvery, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<uint> SelectForReadingAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, FolderCounts>> GetCountsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<FolderStatus> OpenFolderAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<uint>> SearchUidsAsync(uint fromUid, uint toUid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsAsync(uint fromUid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RemoteContent?> FetchContentAsync(uint uid, long knownSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<FolderStatus> OpenFolderForWriteAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StoreFlagsAsync(IReadOnlyList<uint> uids, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MoveAsync(IReadOnlyList<uint> uids, string targetPath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePermanentlyAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AppendAsync(string path, byte[] mime, MessageMarks flags, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CopyPartAsync(uint uid, string partSpecifier, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<uint>> SearchTextAsync(IReadOnlyList<SearchTerm> terms, bool unreadOnly, bool flaggedOnly, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<uint>> SearchAsync(MailSearch criteria, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<MessageDigest>> FetchDigestsAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MailQuota?> GetQuotaAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
