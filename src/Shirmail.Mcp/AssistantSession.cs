// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Mcp;

/// <summary>A message an assistant asks to send, as the user approves it.</summary>
public sealed record SendApproval(string Account, string To, string Cc, string Bcc, string Subject, string Body);

public enum RemovalKind
{
    /// <summary>Messages already in the Trash, deleted for good.</summary>
    Messages,

    /// <summary>A folder with its messages and subfolders.</summary>
    Folder,
}

/// <summary>Something an assistant asks to remove for good: what, how many messages, which folder.</summary>
public sealed record RemovalApproval(RemovalKind Kind, int Count, string Folder);

/// <summary>Asks the user, in Shirmail, before an assistant does something that cannot be taken back.</summary>
public interface IAssistantApprovals
{
    /// <summary>The user lets the message leave (false: refused, or no answer in time).</summary>
    Task<bool> ApproveSendAsync(SendApproval message, CancellationToken cancellationToken);

    /// <summary>The user accepts a removal that cannot be undone.</summary>
    Task<bool> ApproveRemovalAsync(RemovalApproval removal, CancellationToken cancellationToken);
}

/// <summary>What the user allows assistants to do, read at every call so that a change in the settings counts at once.</summary>
public interface IAssistantPolicy
{
    bool Enabled { get; }

    /// <summary>The general access: the most an assistant may do, with any account.</summary>
    AssistantAccess Access { get; }

    /// <summary>What an assistant may do with one account: the general access or less. Null: the account is closed to assistants.</summary>
    AssistantAccess? AccessFor(Guid account);

    bool ConfirmsSending { get; }
}

/// <summary>
/// The access the tool being run needs, known to everything it calls: each account, folder or message a tool
/// reaches is checked against it, so that no tool can touch an account the user closed or limited.
/// </summary>
public static class ToolCall
{
    private static readonly AsyncLocal<AssistantAccess?> Current = new();

    /// <summary>The access the running tool needs; the highest when no tool is running, so that nothing passes by default.</summary>
    public static AssistantAccess Needed => Current.Value ?? AssistantAccess.Full;

    public static IDisposable Begin(AssistantAccess needed)
    {
        var before = Current.Value;
        Current.Value = needed;
        return new Scope(before);
    }

    private sealed class Scope(AssistantAccess? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}

public enum ActivityOutcome
{
    Done,
    Refused,
    Failed,
}

/// <summary>One call of an assistant, as the settings list it (never the content of a message).</summary>
public sealed record ActivityEntry(DateTimeOffset At, string Tool, ActivityOutcome Outcome);

/// <summary>The latest calls of the assistants and how many are connected, shown in the settings.</summary>
public sealed class AssistantActivity(TimeProvider time)
{
    public const int Kept = 50;

    private readonly Lock _gate = new();
    private readonly LinkedList<ActivityEntry> _entries = new();
    private int _connections;

    public event EventHandler? Changed;

    public int Connections
    {
        get
        {
            lock (_gate)
            {
                return _connections;
            }
        }
    }

    /// <summary>The latest first.</summary>
    public IReadOnlyList<ActivityEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public void Record(string tool, ActivityOutcome outcome)
    {
        lock (_gate)
        {
            _entries.AddFirst(new ActivityEntry(time.GetLocalNow(), tool, outcome));
            while (_entries.Count > Kept)
            {
                _entries.RemoveLast();
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IDisposable Connect()
    {
        lock (_gate)
        {
            _connections++;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return new Connection(this);
    }

    private sealed class Connection(AssistantActivity owner) : IDisposable
    {
        private int _closed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return;
            }

            lock (owner._gate)
            {
                owner._connections--;
            }

            owner.Changed?.Invoke(owner, EventArgs.Empty);
        }
    }
}
