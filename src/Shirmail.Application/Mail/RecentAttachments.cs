// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics.CodeAnalysis;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// The attachments downloaded last, in memory: opening one again, or saving it after having looked at it, asks nothing
/// from the server. Bounded, the least recently used leave first; nothing is written to disk, and nothing outlives the
/// application.
/// </summary>
internal sealed class RecentAttachments
{
    /// <summary>A larger file is downloaded each time.</summary>
    public const int MaxFileBytes = 16 * 1024 * 1024;

    public const long MaxTotalBytes = 48 * 1024 * 1024;

    /// <summary>
    /// What a server never gives to another file: a UID is used once in the life of a folder (RFC 3501), and the
    /// content of a message does not change.
    /// </summary>
    public readonly record struct Key(FolderId Folder, uint UidValidity, uint Uid, int Index, AttachmentInfo Attachment);

    private readonly Lock _gate = new();
    private readonly LinkedList<(Key Key, byte[] Content)> _recent = new();
    private readonly Dictionary<Key, LinkedListNode<(Key Key, byte[] Content)>> _byKey = [];
    private long _total;

    public bool TryGet(Key key, [NotNullWhen(true)] out byte[]? content)
    {
        lock (_gate)
        {
            if (!_byKey.TryGetValue(key, out var node))
            {
                content = null;
                return false;
            }

            _recent.Remove(node);
            _recent.AddFirst(node);
            content = node.Value.Content;
            return true;
        }
    }

    public void Keep(Key key, byte[] content)
    {
        if (content.Length > MaxFileBytes)
        {
            return;
        }

        lock (_gate)
        {
            if (_byKey.Remove(key, out var former))
            {
                _recent.Remove(former);
                _total -= former.Value.Content.Length;
            }

            _byKey[key] = _recent.AddFirst((key, content));
            _total += content.Length;
            while (_total > MaxTotalBytes && _recent.Last is { } oldest)
            {
                _recent.RemoveLast();
                _byKey.Remove(oldest.Value.Key);
                _total -= oldest.Value.Content.Length;
            }
        }
    }

    /// <summary>
    /// Passes a download on to its destination while keeping a copy, given up as soon as the file is too large to be
    /// kept: a large file never sits in memory.
    /// </summary>
    public sealed class Copying(Stream destination) : Stream
    {
        private MemoryStream? _copy = new();

        /// <summary>What was written, or null when it is too large to be kept.</summary>
        public byte[]? Content => _copy?.ToArray();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            destination.Write(buffer, offset, count);
            Copy(buffer.AsSpan(offset, count));
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await destination.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            Copy(buffer.Span);
        }

        public override void Flush() => destination.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => destination.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>The destination belongs to whoever gave it: only the copy goes.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _copy?.Dispose();
                _copy = null;
            }

            base.Dispose(disposing);
        }

        private void Copy(ReadOnlySpan<byte> written)
        {
            if (_copy is null)
            {
                return;
            }

            if (_copy.Length + written.Length > MaxFileBytes)
            {
                _copy.Dispose();
                _copy = null;
                return;
            }

            _copy.Write(written);
        }
    }
}
