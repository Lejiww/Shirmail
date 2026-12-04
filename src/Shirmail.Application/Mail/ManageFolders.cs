// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>Why a folder change was not made (the presentation says it in words).</summary>
public enum FolderProblem
{
    None,
    EmptyName,
    InvalidName,
    AlreadyExists,
    SpecialFolder,
    IntoItself,
    NoTrash,
    NotFound,
}

/// <summary>Outcome of a folder change: the server's answer, or what stopped it before anything was sent.</summary>
public sealed record FolderChangeResult(SyncStatus Status, FolderProblem Problem = FolderProblem.None)
{
    public bool Succeeded => Status == SyncStatus.Success && Problem == FolderProblem.None;

    /// <summary>The folder made, renamed or moved, once the folder list is read again.</summary>
    public MailFolder? Folder { get; init; }

    /// <summary>Messages moved to the Trash before their folders were deleted.</summary>
    public int MovedToTrash { get; init; }

    internal static FolderChangeResult Refused(FolderProblem problem) => new(SyncStatus.Success, problem);
}

/// <summary>What deleting a folder involves, said before anything is done.</summary>
public sealed record FolderDeletePlan(MailFolder Folder, IReadOnlyList<MailFolder> Folders, int Messages, MailFolder? Trash);

/// <summary>
/// Folders and subfolders on the server: create (at the top or below a folder), rename, move below another folder or
/// to the top, and delete. Deleting never destroys mail: the messages of the folder and of every subfolder go to the
/// Trash first, then the empty folders are deleted, deepest first. Special folders (Inbox, Sent, Trash…) are never
/// renamed, moved or deleted. The folder list is read again after each change.
/// </summary>
public sealed partial class ManageFolders
{
    /// <summary>Longest folder name accepted (servers commonly allow a few hundred bytes for the whole path).</summary>
    public const int MaxNameLength = 120;

    private readonly MailAccess _access;
    private readonly IMailStore _store;
    private readonly ILogger<ManageFolders> _logger;
    private readonly AccountLocks _locks;

    public ManageFolders(MailAccess access, IMailStore store, ILogger<ManageFolders> logger, AccountLocks? locks = null)
    {
        _access = access;
        _store = store;
        _logger = logger;
        _locks = locks ?? AccountLocks.Shared;
    }

    /// <summary>Checks a folder name: not empty, no hierarchy delimiter, no IMAP wildcard, no control character.</summary>
    public static FolderProblem CheckName(string? name, char? delimiter)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return FolderProblem.EmptyName;
        }

        return trimmed.Length > MaxNameLength
            || trimmed.Any(char.IsControl)
            || trimmed.IndexOfAny(['*', '%', '"', '\\']) >= 0
            || (delimiter is { } d && trimmed.Contains(d, StringComparison.Ordinal))
            ? FolderProblem.InvalidName
            : FolderProblem.None;
    }

    /// <summary>Creates <paramref name="name"/> at the top (<paramref name="parentId"/> null) or below a folder.</summary>
    public async Task<FolderChangeResult> CreateAsync(AccountId accountId, FolderId? parentId, string name, CancellationToken cancellationToken)
    {
        var folders = await _store.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var parent = parentId is { } id ? folders.FirstOrDefault(f => f.Id == id) : null;
        if (parentId is not null && parent is null)
        {
            return FolderChangeResult.Refused(FolderProblem.NotFound);
        }

        var delimiter = parent?.Delimiter ?? folders.Select(f => f.Delimiter).FirstOrDefault(d => d is not null);
        var trimmed = name?.Trim() ?? string.Empty;
        var problem = CheckName(trimmed, delimiter);
        if (problem != FolderProblem.None)
        {
            return FolderChangeResult.Refused(problem);
        }

        if (SiblingExists(folders, parent, trimmed, except: null))
        {
            return FolderChangeResult.Refused(FolderProblem.AlreadyExists);
        }

        string? created = null;
        var report = await WithAccountAsync(accountId, async (session, ct) =>
        {
            created = await session.CreateFolderAsync(parent?.Path, trimmed, ct).ConfigureAwait(false);
            await RefreshAsync(accountId, session, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        LogChanged(accountId, "create", report.Status);
        return await ResultAsync(accountId, report, created, 0, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gives a folder a new name; its subfolders follow.</summary>
    public async Task<FolderChangeResult> RenameAsync(FolderId folderId, string newName, CancellationToken cancellationToken)
    {
        if (await _store.GetFolderAsync(folderId, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return FolderChangeResult.Refused(FolderProblem.NotFound);
        }

        var folders = await _store.GetFoldersAsync(folder.AccountId, cancellationToken).ConfigureAwait(false);
        var parent = ParentOf(folders, folder);
        return await RelocateAsync(folder, folders, parent, newName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves a folder below another one (<paramref name="newParentId"/> null: to the top), with its subfolders.</summary>
    public async Task<FolderChangeResult> MoveAsync(FolderId folderId, FolderId? newParentId, CancellationToken cancellationToken)
    {
        if (await _store.GetFolderAsync(folderId, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return FolderChangeResult.Refused(FolderProblem.NotFound);
        }

        var folders = await _store.GetFoldersAsync(folder.AccountId, cancellationToken).ConfigureAwait(false);
        var parent = newParentId is { } id ? folders.FirstOrDefault(f => f.Id == id) : null;
        if (newParentId is not null && parent is null)
        {
            return FolderChangeResult.Refused(FolderProblem.NotFound);
        }

        if (parent is not null && FolderTree.IsWithin(parent, folder))
        {
            return FolderChangeResult.Refused(FolderProblem.IntoItself);
        }

        var name = LeafName(folder);
        return await RelocateAsync(folder, folders, parent, name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The folders a folder can be moved below: every folder except itself, its subfolders and its current parent.</summary>
    public static IReadOnlyList<MailFolder> MoveTargets(IReadOnlyList<MailFolder> folders, MailFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(folder);
        var parent = ParentOf(folders, folder);
        return [.. folders.Where(f => !FolderTree.IsWithin(f, folder) && f.Id != parent?.Id && f.Role is not (SpecialFolder.Trash or SpecialFolder.Junk or SpecialFolder.Drafts or SpecialFolder.Sent or SpecialFolder.All or SpecialFolder.Flagged))];
    }

    /// <summary>The folder sits below another one (it can be moved to the top).</summary>
    public static bool HasParent(IReadOnlyList<MailFolder> folders, MailFolder folder) => ParentOf(folders, folder) is not null;

    /// <summary>What deleting the folder means: its subfolders and how many messages go to the Trash.</summary>
    public async Task<(FolderProblem Problem, FolderDeletePlan? Plan)> PlanDeleteAsync(FolderId folderId, CancellationToken cancellationToken)
    {
        if (await _store.GetFolderAsync(folderId, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return (FolderProblem.NotFound, null);
        }

        var all = await _store.GetFoldersAsync(folder.AccountId, cancellationToken).ConfigureAwait(false);
        var subtree = FolderTree.SubtreeDeepestFirst(all, folder);
        if (subtree.Any(f => f.IsSystem))
        {
            return (FolderProblem.SpecialFolder, null);
        }

        var trash = all.FirstOrDefault(f => f.Role == SpecialFolder.Trash);
        var plan = new FolderDeletePlan(folder, subtree, subtree.Sum(f => f.TotalCount), trash);
        return trash is null ? (FolderProblem.NoTrash, plan) : (FolderProblem.None, plan);
    }

    /// <summary>Moves every message of the folder and its subfolders to the Trash, then deletes the folders, deepest first.</summary>
    public async Task<FolderChangeResult> DeleteAsync(FolderId folderId, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var (problem, plan) = await PlanDeleteAsync(folderId, cancellationToken).ConfigureAwait(false);
        if (problem != FolderProblem.None || plan?.Trash is not { } trash)
        {
            return FolderChangeResult.Refused(problem == FolderProblem.None ? FolderProblem.NoTrash : problem);
        }

        var moved = 0;
        var accountId = plan.Folder.AccountId;
        var report = await WithAccountAsync(accountId, async (session, ct) =>
        {
            foreach (var folder in plan.Folders)
            {
                if (folder.IsSelectable)
                {
                    var status = await session.OpenFolderForWriteAsync(folder.Path, ct).ConfigureAwait(false);
                    var uids = status.Count == 0 ? [] : await session.SearchUidsAsync(1, uint.MaxValue, ct).ConfigureAwait(false);
                    foreach (var batch in uids.Chunk(MailboxCleanup.BatchSize))
                    {
                        await session.MoveAsync(batch, trash.Path, ct).ConfigureAwait(false);
                        moved += batch.Length;
                        progress?.Report(moved);
                    }
                }

                await session.DeleteFolderAsync(folder.Path, ct).ConfigureAwait(false);
            }

            await RefreshAsync(accountId, session, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        LogDeleted(accountId, plan.Folders.Count, moved, report.Status);
        return new FolderChangeResult(report.Status) { MovedToTrash = moved };
    }

    private async Task<FolderChangeResult> RelocateAsync(MailFolder folder, IReadOnlyList<MailFolder> folders, MailFolder? parent, string newName, CancellationToken cancellationToken)
    {
        if (folder.IsSystem || FolderTree.SubtreeDeepestFirst(folders, folder).Any(f => f.IsSystem))
        {
            return FolderChangeResult.Refused(FolderProblem.SpecialFolder);
        }

        var trimmed = newName?.Trim() ?? string.Empty;
        var problem = CheckName(trimmed, folder.Delimiter);
        if (problem != FolderProblem.None)
        {
            return FolderChangeResult.Refused(problem);
        }

        var current = ParentOf(folders, folder);
        if (current?.Id == parent?.Id && string.Equals(LeafName(folder), trimmed, StringComparison.Ordinal))
        {
            return new FolderChangeResult(SyncStatus.Success) { Folder = folder };
        }

        if (SiblingExists(folders, parent, trimmed, except: folder))
        {
            return FolderChangeResult.Refused(FolderProblem.AlreadyExists);
        }

        string? renamed = null;
        var report = await WithAccountAsync(folder.AccountId, async (session, ct) =>
        {
            renamed = await session.RenameFolderAsync(folder.Path, parent?.Path, trimmed, ct).ConfigureAwait(false);

            // The cache follows at once: same rows, new paths (messages and settings kept).
            await _store.RenameFolderPathAsync(folder.AccountId, folder.Path, renamed, trimmed, ct).ConfigureAwait(false);
            await RefreshAsync(folder.AccountId, session, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        LogChanged(folder.AccountId, parent?.Id == current?.Id ? "rename" : "move", report.Status);
        return await ResultAsync(folder.AccountId, report, renamed, 0, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FolderChangeResult> ResultAsync(AccountId accountId, SyncReport report, string? path, int moved, CancellationToken cancellationToken)
    {
        if (report.Status != SyncStatus.Success)
        {
            return new FolderChangeResult(report.Status);
        }

        var folders = await _store.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false);
        return new FolderChangeResult(SyncStatus.Success) { Folder = folders.FirstOrDefault(f => f.Path == path), MovedToTrash = moved };
    }

    private async Task RefreshAsync(AccountId accountId, IImapSession session, CancellationToken cancellationToken) =>
        await _store.SaveFoldersAsync(accountId, await session.ListFoldersAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private static MailFolder? ParentOf(IReadOnlyList<MailFolder> folders, MailFolder folder)
    {
        var path = FolderTree.ParentPath(folder.Path, folder.Delimiter);
        while (path is not null)
        {
            if (folders.FirstOrDefault(f => f.Path == path) is { } found)
            {
                return found;
            }

            path = FolderTree.ParentPath(path, folder.Delimiter);
        }

        return null;
    }

    private static string LeafName(MailFolder folder) =>
        folder.Delimiter is { } d && folder.Path.LastIndexOf(d) is var i and >= 0 ? folder.Path[(i + 1)..] : folder.Path;

    private static bool SiblingExists(IReadOnlyList<MailFolder> folders, MailFolder? parent, string name, MailFolder? except) =>
        folders.Any(f => f.Id != except?.Id
            && ParentOf(folders, f)?.Id == parent?.Id
            && string.Equals(LeafName(f), name, StringComparison.OrdinalIgnoreCase));

    private async Task<SyncReport> WithAccountAsync(AccountId accountId, Func<IImapSession, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        var gate = _locks.For(accountId, AccountWork.Mailbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _access.RunAsync(accountId, async (_, session, ct) =>
            {
                await work(session, ct).ConfigureAwait(false);
                return new SyncReport(SyncStatus.Success);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Folder {Change} on account {AccountId}: {Status}")]
    private partial void LogChanged(AccountId accountId, string change, SyncStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Folder deletion on account {AccountId}: {Folders} folders, {Moved} messages moved to the Trash, {Status}")]
    private partial void LogDeleted(AccountId accountId, int folders, int moved, SyncStatus status);
}
