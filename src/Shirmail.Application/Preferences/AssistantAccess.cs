// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>What an AI assistant connected to Shirmail (MCP) may do. Each level includes the ones before it.</summary>
public enum AssistantAccess
{
    /// <summary>Read accounts, folders, messages, rules and scripts; nothing changes.</summary>
    Read = 0,

    /// <summary>Also sort the mail: read state, stars, moves, archive, Trash, spam, folders, snooze, senders, rules and scripts.</summary>
    Organize = 1,

    /// <summary>Also write and send messages, unsubscribe, and rules that send mail.</summary>
    Full = 2,
}

/// <summary>
/// A limit on what assistants may do with one account: a lower access than the general one, or none at all
/// (<see cref="Access"/> null). An account without a limit follows the general access.
/// </summary>
public sealed record AssistantAccountLimit(Guid Account, AssistantAccess? Access);

public static class AssistantAccountLimits
{
    /// <summary>What assistants may do with an account: the general access, lowered by the account's limit. Null: nothing.</summary>
    public static AssistantAccess? For(UserPreferences preferences, Guid account)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var limit = preferences.AssistantAccountLimits.FirstOrDefault(l => l.Account == account);
        if (limit is null)
        {
            return preferences.AssistantAccess;
        }

        return limit.Access is { } access ? (AssistantAccess)Math.Min((int)access, (int)preferences.AssistantAccess) : null;
    }
}
