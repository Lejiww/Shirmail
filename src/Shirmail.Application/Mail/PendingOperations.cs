// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

public enum OperationKind
{
    SetFlags = 1,
    Move = 2,
    DeletePermanently = 3,
    Append = 4,

    /// <summary>
    /// Every message of the folder up to <see cref="PendingOperation.Uids"/>[0] (the highest UID known when
    /// the user asked) marked read; mail that arrived later is left alone.
    /// </summary>
    MarkFolderRead = 5,
}

/// <summary>
/// A server change decided locally, persisted until the server confirms it. Operations target
/// (folder, UIDVALIDITY, UIDs): if the mailbox was rebuilt meanwhile, the operation is dropped
/// rather than applied to the wrong messages.
/// </summary>
public sealed record PendingOperation(
    long Id,
    AccountId AccountId,
    OperationKind Kind,
    string FolderPath,
    uint UidValidity,
    IReadOnlyList<uint> Uids,
    MessageMarks AddFlags,
    MessageMarks RemoveFlags,
    string? TargetPath,
    byte[]? Payload,
    int Attempts);

/// <summary>Persistent queue of <see cref="PendingOperation"/> (offline-first writes).</summary>
public interface IPendingOperationStore
{
    Task<long> EnqueueAsync(PendingOperation operation, CancellationToken cancellationToken);

    /// <summary>Operations still to apply for an account, oldest first.</summary>
    Task<IReadOnlyList<PendingOperation>> GetPendingAsync(AccountId accountId, CancellationToken cancellationToken);

    Task CompleteAsync(long id, CancellationToken cancellationToken);

    /// <summary>Records a failed attempt; after too many attempts the operation is parked as failed.</summary>
    Task RecordFailureAsync(long id, string reason, bool giveUp, CancellationToken cancellationToken);

    Task<int> CountPendingAsync(AccountId accountId, CancellationToken cancellationToken);
}

/// <summary>Write operations of an IMAP session, used by the operation queue.</summary>
public interface IImapWriter
{
    Task<FolderStatus> OpenFolderForWriteAsync(string path, CancellationToken cancellationToken);

    Task StoreFlagsAsync(IReadOnlyList<uint> uids, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken);

    Task MoveAsync(IReadOnlyList<uint> uids, string targetPath, CancellationToken cancellationToken);

    /// <summary>Marks messages deleted and expunges only those UIDs (UIDPLUS); never expunges other messages.</summary>
    Task DeletePermanentlyAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    Task AppendAsync(string path, byte[] mime, MessageMarks flags, CancellationToken cancellationToken);

    /// <summary>Streams one MIME part (decoded content) of a message of the opened folder.</summary>
    Task<bool> CopyPartAsync(uint uid, string partSpecifier, Stream destination, CancellationToken cancellationToken);
}
