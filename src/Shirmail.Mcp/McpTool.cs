// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json.Nodes;
using Shirmail.Application.Preferences;

namespace Shirmail.Mcp;

/// <summary>
/// One tool offered to a connected assistant: its name, what it does, the access it needs, the shape of its
/// arguments (JSON Schema) and the code that runs it. The result is JSON, given back as text.
/// </summary>
public sealed record McpTool(string Name, string Description, AssistantAccess Access, JsonObject InputSchema, Func<ToolArguments, CancellationToken, Task<JsonNode?>> Run)
{
    /// <summary>The tool removes something that cannot be brought back from Shirmail (it always asks the user first).</summary>
    public bool Destructive { get; init; }

    /// <summary>The tool only reads.</summary>
    public bool ReadOnly => Access == AssistantAccess.Read;
}

/// <summary>A refusal or a mistake the assistant can understand and correct: given back as an error result, never as a crash.</summary>
public sealed class ToolException(string message) : Exception(message);

/// <summary>The arguments of a call, read with their type; a missing or malformed one is a <see cref="ToolException"/>.</summary>
public sealed class ToolArguments(JsonObject? arguments)
{
    private readonly JsonObject _arguments = arguments ?? [];

    public bool Has(string name) => _arguments[name] is not null;

    public string Text(string name) => OptionalText(name) is { Length: > 0 } text ? text : throw new ToolException($"'{name}' is required.");

    public string? OptionalText(string name) => _arguments[name] switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        _ => throw new ToolException($"'{name}' must be a string."),
    };

    public long Number(string name) => OptionalNumber(name) ?? throw new ToolException($"'{name}' is required.");

    public long? OptionalNumber(string name) => _arguments[name] switch
    {
        null => null,
        JsonValue value when value.TryGetValue<long>(out var number) => number,
        JsonValue value when value.TryGetValue<double>(out var real) && real == Math.Floor(real) => (long)real,
        JsonValue value when value.TryGetValue<string>(out var text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => throw new ToolException($"'{name}' must be a whole number."),
    };

    public int Clamped(string name, int fallback, int min, int max) => (int)Math.Clamp(OptionalNumber(name) ?? fallback, min, max);

    public bool Flag(string name, bool fallback) => _arguments[name] switch
    {
        null => fallback,
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
        _ => throw new ToolException($"'{name}' must be true or false."),
    };

    /// <summary>A list of numbers (message ids); a single number counts as a list of one.</summary>
    public IReadOnlyList<long> Numbers(string name)
    {
        var node = _arguments[name] ?? throw new ToolException($"'{name}' is required.");
        IEnumerable<JsonNode?> items = node is JsonArray array ? array : [node];
        var list = new List<long>();
        foreach (var item in items)
        {
            list.Add(new ToolArguments(new JsonObject { ["v"] = item?.DeepClone() }).Number("v"));
        }

        return list.Count == 0 ? throw new ToolException($"'{name}' is empty.") : list;
    }

    public DateTimeOffset When(string name) =>
        DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)
            ? date
            : throw new ToolException($"'{name}' must be a date and time such as 2026-12-24T09:00:00+01:00.");

    public JsonObject? Map(string name) => _arguments[name] switch
    {
        null => null,
        JsonObject value => value,
        _ => throw new ToolException($"'{name}' must be an object."),
    };
}

/// <summary>Small builders of JSON Schema for the arguments of the tools.</summary>
public static class Schema
{
    public static JsonObject Shape(params (string Name, JsonObject Schema, bool Required)[] properties)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, schema, isRequired) in properties)
        {
            props[name] = schema;
            if (isRequired)
            {
                required.Add(name);
            }
        }

        var result = new JsonObject { ["type"] = "object", ["properties"] = props, ["additionalProperties"] = false };
        if (required.Count > 0)
        {
            result["required"] = required;
        }

        return result;
    }

    public static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    public static JsonObject Choice(string description, params string[] values) =>
        new() { ["type"] = "string", ["description"] = description, ["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]) };

    public static JsonObject WholeNumber(string description) => new() { ["type"] = "integer", ["description"] = description };

    public static JsonObject YesNo(string description) => new() { ["type"] = "boolean", ["description"] = description };

    public static JsonObject Ids(string description) => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" }, ["description"] = description, ["minItems"] = 1 };

    public static JsonObject Map(string description) => new() { ["type"] = "object", ["description"] = description };
}
