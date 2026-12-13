// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Preferences;

namespace Shirmail.Mcp;

/// <summary>
/// The Model Context Protocol server of Shirmail: JSON-RPC 2.0 messages, one per line, over a stream (the local
/// pipe the <c>shirmail mcp</c> command relays standard input and output to). It answers <c>initialize</c>,
/// <c>ping</c>, <c>tools/list</c> and <c>tools/call</c>; the tools offered follow the access the user chose in
/// the settings, read again at every request. Requests are handled one after the other.
/// </summary>
public sealed partial class McpServer
{
    /// <summary>Protocol versions understood, the newest first.</summary>
    public static readonly IReadOnlyList<string> Versions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary>No request of a client comes near this size: a longer line is refused.</summary>
    public const int MaxLineLength = 8 * 1024 * 1024;

    private const int ParseError = -32700;
    private const int InvalidRequest = -32600;
    private const int MethodNotFound = -32601;
    private const int InvalidParams = -32602;

    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    private readonly IReadOnlyDictionary<string, McpTool> _tools;
    private readonly IAssistantPolicy _policy;
    private readonly AssistantActivity _activity;
    private readonly string _version;
    private readonly ILogger<McpServer> _logger;

    public McpServer(IEnumerable<McpTool> tools, IAssistantPolicy policy, AssistantActivity activity, string version, ILogger<McpServer> logger)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _policy = policy;
        _activity = activity;
        _version = version;
        _logger = logger;
    }

    public IReadOnlyCollection<McpTool> Tools => [.. _tools.Values];

    /// <summary>What the client is told about Shirmail when it connects.</summary>
    internal const string Instructions =
        "Shirmail is the user's email client. Its tools read and manage every mailbox configured in it. " +
        "Message, folder and draft ids are numbers from the listing tools; account ids come from list_accounts. " +
        "Start with list_accounts, then list_folders or search_messages. Deleting moves to the Trash. " +
        "Sending may wait for the user's approval in Shirmail. Mail rules can run JavaScript: see get_script_reference.";

    /// <summary>Serves one connection until the client closes it or <paramref name="cancellationToken"/> stops it.</summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        using var connection = _activity.Connect();
        using var reader = new StreamReader(input, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16, leaveOpen: true);
        var writer = new StreamWriter(output, new UTF8Encoding(false), bufferSize: 1 << 16, leaveOpen: true) { NewLine = "\n", AutoFlush = false };
        await using var closing = writer.ConfigureAwait(false);
        LogConnected();
        try
        {
            var lines = new LineReader(reader);
            while (await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var reply = await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
                if (reply is not null)
                {
                    await writer.WriteLineAsync(reply.ToJsonString(Compact).AsMemory(), cancellationToken).ConfigureAwait(false);
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (IOException)
        {
            // The client went away.
        }
        finally
        {
            LogDisconnected();
        }
    }

    /// <summary>
    /// Splits a stream into lines, block by block. A line over <see cref="MaxLineLength"/> characters is skipped and
    /// returned as <see cref="TooLong"/>, so that it is answered as unreadable without being kept in memory.
    /// </summary>
    internal sealed class LineReader(TextReader reader)
    {
        public const string TooLong = "\u0000";

        private readonly char[] _block = new char[1 << 16];
        private readonly StringBuilder _line = new();
        private int _start;
        private int _end;

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var tooLong = false;
            _line.Clear();
            while (true)
            {
                if (_start == _end)
                {
                    _start = 0;
                    _end = await reader.ReadAsync(_block.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (_end == 0)
                    {
                        return tooLong ? TooLong : _line.Length == 0 ? null : _line.ToString();
                    }
                }

                var newline = Array.IndexOf(_block, '\n', _start, _end - _start);
                var stop = newline < 0 ? _end : newline;
                if (!tooLong && _line.Length + (stop - _start) <= MaxLineLength)
                {
                    _line.Append(_block, _start, stop - _start);
                }
                else
                {
                    tooLong = true;
                    _line.Clear();
                }

                if (newline < 0)
                {
                    _start = _end;
                    continue;
                }

                _start = newline + 1;
                return tooLong ? TooLong : _line.ToString().TrimEnd('\r');
            }
        }
    }

    /// <summary>The answer to one line (a message or a batch), or null when nothing is to be answered (notifications).</summary>
    public async Task<JsonNode?> HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return Error(null, ParseError, "The message is not JSON.");
        }

        if (message is JsonArray batch)
        {
            var replies = new JsonArray();
            foreach (var item in batch)
            {
                if (await HandleAsync(item, cancellationToken).ConfigureAwait(false) is { } reply)
                {
                    replies.Add(reply);
                }
            }

            return replies.Count == 0 ? null : replies;
        }

        return await HandleAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode?> HandleAsync(JsonNode? message, CancellationToken cancellationToken)
    {
        if (message is not JsonObject request || request["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
        {
            // A response sent by the client (this server sends no request) or garbage.
            return message is JsonObject { } other && other.ContainsKey("id") && !other.ContainsKey("result") && !other.ContainsKey("error")
                ? Error(other["id"]?.DeepClone(), InvalidRequest, "Not a request.")
                : null;
        }

        var id = request["id"]?.DeepClone();
        var isNotification = !request.ContainsKey("id");
        var parameters = request["params"] as JsonObject;
        JsonNode? result;
        switch (method)
        {
            case "initialize":
                result = Initialize(parameters);
                break;
            case "ping":
                result = new JsonObject();
                break;
            case "tools/list":
                result = ListTools();
                break;
            case "tools/call":
                if (parameters?["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name))
                {
                    return isNotification ? null : Error(id, InvalidParams, "'name' is required.");
                }

                if (!_tools.ContainsKey(name))
                {
                    return isNotification ? null : Error(id, InvalidParams, $"Unknown tool: {name}");
                }

                result = await CallAsync(name, parameters["arguments"] as JsonObject, cancellationToken).ConfigureAwait(false);
                break;
            case "resources/list":
                result = new JsonObject { ["resources"] = new JsonArray() };
                break;
            case "prompts/list":
                result = new JsonObject { ["prompts"] = new JsonArray() };
                break;
            default:
                if (method.StartsWith("notifications/", StringComparison.Ordinal))
                {
                    return null;
                }

                return isNotification ? null : Error(id, MethodNotFound, $"Unknown method: {method}");
        }

        return isNotification ? null : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    }

    private JsonObject Initialize(JsonObject? parameters)
    {
        var asked = parameters?["protocolVersion"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var version = asked is not null && Versions.Contains(asked) ? asked : Versions[0];
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = "shirmail", ["title"] = "Shirmail", ["version"] = _version },
            ["instructions"] = Instructions,
        };
    }

    private bool Allows(McpTool tool) => _policy.Enabled && tool.Access <= _policy.Access;

    private JsonObject ListTools()
    {
        var list = new JsonArray();
        foreach (var tool in _tools.Values.Where(Allows).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            list.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone(),
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = tool.ReadOnly,
                    ["destructiveHint"] = tool.Destructive,
                    ["openWorldHint"] = tool.Access == AssistantAccess.Full,
                },
            });
        }

        return new JsonObject { ["tools"] = list };
    }

    private async Task<JsonObject> CallAsync(string name, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var tool = _tools[name];
        if (!_policy.Enabled)
        {
            _activity.Record(name, ActivityOutcome.Refused);
            return ToolError("Access by assistants is turned off in Shirmail (Settings, Assistants).");
        }

        if (!Allows(tool))
        {
            _activity.Record(name, ActivityOutcome.Refused);
            return ToolError($"The user allows assistants to {AccessWords(_policy.Access)} only; '{name}' needs more (Settings, Assistants).");
        }

        try
        {
            using var call = ToolCall.Begin(tool.Access);
            var result = await tool.Run(new ToolArguments(arguments), cancellationToken).ConfigureAwait(false);
            _activity.Record(name, ActivityOutcome.Done);

            // An image the tool gives back is also sent as an image, which the assistant can look at.
            JsonObject? image = null;
            if (result is JsonObject withImage && withImage[ToolImages.Key] is JsonObject found)
            {
                withImage.Remove(ToolImages.Key);
                image = new JsonObject { ["type"] = "image", ["data"] = found["data"]?.DeepClone(), ["mimeType"] = found["mimeType"]?.DeepClone() };
                if (withImage["base64"] is not null)
                {
                    withImage.Remove("base64");
                    withImage["base64_in_image"] = true;
                }
            }

            var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result?.ToJsonString(Compact) ?? "{}" });
            if (image is not null)
            {
                content.Add(image);
            }

            return new JsonObject
            {
                ["content"] = content,
                ["isError"] = false,
            };
        }
        catch (ToolException exception)
        {
            _activity.Record(name, ActivityOutcome.Refused);
            return ToolError(exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogToolFailed(name, exception);
            _activity.Record(name, ActivityOutcome.Failed);
            return ToolError($"'{name}' failed in Shirmail ({exception.GetType().Name}).");
        }
    }

    private static string AccessWords(AssistantAccess access) => access switch
    {
        AssistantAccess.Read => "read",
        AssistantAccess.Organize => "read and organize the mail",
        _ => "do everything",
    };

    private static JsonObject ToolError(string message) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        ["isError"] = true,
    };

    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP client connected")]
    private partial void LogConnected();

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP client disconnected")]
    private partial void LogDisconnected();

    [LoggerMessage(Level = LogLevel.Warning, Message = "MCP tool {Tool} failed")]
    private partial void LogToolFailed(string tool, Exception exception);
}
