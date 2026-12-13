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
