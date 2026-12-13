// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Infrastructure.Platform.Assistants;

namespace Shirmail.Infrastructure.Tests.Assistants;

/// <summary>The local channel assistants reach Shirmail through, and the "shirmail mcp" command that relays it.</summary>
public sealed class AssistantPipeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shirmail-pipe-" + Guid.NewGuid().ToString("N"));

    public AssistantPipeTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task The_command_relays_the_assistant_to_Shirmail_both_ways()
    {
        var served = 0;
        await using var host = new AssistantPipeHost(_root, async (pipe, ct) =>
        {
            Interlocked.Increment(ref served);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                await writer.WriteLineAsync(line.ToUpperInvariant());
            }
        }, NullLogger<AssistantPipeHost>.Instance);
        await host.SetListeningAsync(true);
        Assert.True(host.IsListening);

        var started = false;
        var output = new MemoryStream();
        var code = await AssistantPipe.RelayAsync(_root, new MemoryStream(Encoding.UTF8.GetBytes("hello\nsecond line\n")), output, () => started = true, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.False(started);
        Assert.Equal("HELLO\nSECOND LINE\n", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(1, served);

        // Two assistants at once.
        var first = new MemoryStream();
        var second = new MemoryStream();
        await Task.WhenAll(
            AssistantPipe.RelayAsync(_root, new MemoryStream("a\n"u8.ToArray()), first, () => false, CancellationToken.None),
            AssistantPipe.RelayAsync(_root, new MemoryStream("b\n"u8.ToArray()), second, () => false, CancellationToken.None));
        Assert.Equal("A\n", Encoding.UTF8.GetString(first.ToArray()));
        Assert.Equal("B\n", Encoding.UTF8.GetString(second.ToArray()));
    }

    [Fact]
    public async Task When_Shirmail_does_not_listen_the_assistant_is_told_what_to_do()
    {
        await using var host = new AssistantPipeHost(_root, (_, _) => Task.CompletedTask, NullLogger<AssistantPipeHost>.Instance);
        await host.SetListeningAsync(true);
        await host.SetListeningAsync(false);
        Assert.False(host.IsListening);

        var asked = 0;
        var output = new MemoryStream();
        var input = """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            not json
            {"jsonrpc":"2.0","id":"two","method":"tools/list"}

            """;
        var code = await AssistantPipe.RelayAsync(_root, new MemoryStream(Encoding.UTF8.GetBytes(input)), output, () => { asked++; return false; }, CancellationToken.None);

        Assert.Equal(1, code);
        Assert.Equal(1, asked);
        var replies = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.Equal(2, replies.Count);
        Assert.Equal(1, (int?)replies[0]["id"]);
        Assert.Equal("two", (string?)replies[1]["id"]);
        Assert.All(replies, r => Assert.Equal(-32002, (int?)r["error"]!["code"]));
        Assert.Equal(AssistantPipe.Unreachable, (string?)replies[0]["error"]!["message"]);
    }
}
