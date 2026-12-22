// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using System.Text.Json.Serialization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// The notification settings of an account as kept in <c>accounts.notifications</c>: JSON with the names of the
/// levels of detail (not their numbers). A text this version cannot read counts as none: the account then uses the
/// settings shared by all accounts.
/// </summary>
internal static class AccountNotificationsJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static string? Write(AccountNotifications? notifications) =>
        notifications is null ? null : JsonSerializer.Serialize(notifications, Options);

    public static AccountNotifications? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AccountNotifications>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
