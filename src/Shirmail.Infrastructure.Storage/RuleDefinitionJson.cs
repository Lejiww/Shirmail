// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using System.Text.Json.Serialization;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// The conditions and actions of a rule as kept in <c>mail_rules.definition</c>: JSON with the names of fields,
/// operators and actions (not their numbers), so that the order of the enumerations can change. A definition with
/// a name this version does not know, or nested deeper than <see cref="MaxDepth"/>, is not read (null).
/// </summary>
internal static class RuleDefinitionJson
{
    public const int Version = 1;
    public const int MaxDepth = 16;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 64,
    };

    public static string Write(RuleGroup conditions, IReadOnlyList<RuleStep> actions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(actions);
        var definition = new DefinitionDto(Version, ToDto(conditions), [.. actions.Select(a => new StepDto(a.Action.ToString(), a.Folder?.Value, a.Value))]);
        return JsonSerializer.Serialize(definition, Options);
    }

    public static (RuleGroup Conditions, IReadOnlyList<RuleStep> Actions)? Read(string json)
    {
        try
        {
            if (JsonSerializer.Deserialize<DefinitionDto>(json, Options) is not { Conditions: { } group, Actions: { } steps })
            {
                return null;
            }

            var actions = new List<RuleStep>();
            foreach (var step in steps)
            {
                if (!Enum.TryParse<RuleAction>(step.Action, out var action) || !Enum.IsDefined(action))
                {
                    return null;
                }

                actions.Add(new RuleStep(action, step.Folder is { } folder ? new FolderId(folder) : null, step.Value ?? string.Empty));
            }

            return FromDto(group, 0) is { } conditions ? (conditions, actions) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GroupDto ToDto(RuleGroup group) => new(
        group.Match.ToString(),
        [.. group.Conditions.Select(c => new ConditionDto(c.Field.ToString(), c.Operator.ToString(), c.Value, c.Name))],
        [.. group.Groups.Select(ToDto)]);

    private static RuleGroup? FromDto(GroupDto dto, int depth)
    {
        if (depth > MaxDepth || !Enum.TryParse<RuleMatch>(dto.Match, out var match) || !Enum.IsDefined(match))
        {
            return null;
        }

        var conditions = new List<RuleCondition>();
        foreach (var c in dto.Conditions ?? [])
        {
            if (!Enum.TryParse<RuleField>(c.Field, out var field) || !Enum.IsDefined(field)
                || !Enum.TryParse<RuleOperator>(c.Operator, out var op) || !Enum.IsDefined(op))
            {
                return null;
            }

            conditions.Add(new RuleCondition(field, op, c.Value ?? string.Empty, c.Name));
        }

        var groups = new List<RuleGroup>();
        foreach (var g in dto.Groups ?? [])
        {
            if (FromDto(g, depth + 1) is not { } inner)
            {
                return null;
            }

            groups.Add(inner);
        }

        return new RuleGroup(match, conditions, groups);
    }

    private sealed record DefinitionDto(int Version, GroupDto? Conditions, List<StepDto>? Actions);

    private sealed record GroupDto(string Match, List<ConditionDto>? Conditions, List<GroupDto>? Groups);

    private sealed record ConditionDto(string Field, string Operator, string? Value, string? Name);

    private sealed record StepDto(string Action, long? Folder, string? Value);
}
