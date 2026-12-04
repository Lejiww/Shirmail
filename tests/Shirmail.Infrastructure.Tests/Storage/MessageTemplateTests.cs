// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Compose;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Ready-made replies: checked, kept in order, duplicated, moved and deleted in SQLite.</summary>
public sealed class MessageTemplateTests : IAsyncDisposable
{
    private readonly TempDatabase _db = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private MessageTemplates Templates() => new(new SqliteTemplateStore(_db.Database), TimeProvider.System, NullLogger<MessageTemplates>.Instance);

    private static MessageTemplate New(string name, string body, string subject = "") => new(new TemplateId(0), name, subject, body, 0, default);

    [Fact]
    public async Task Templates_are_checked_saved_in_order_and_updated()
    {
        var templates = Templates();
        Assert.Equal(TemplateProblem.NameMissing, (await templates.SaveAsync(New("  ", "Hi"), Ct)).Problem);
        Assert.Equal(TemplateProblem.BodyMissing, (await templates.SaveAsync(New("Thanks", "\n  \n"), Ct)).Problem);
        Assert.Equal(TemplateProblem.NameTooLong, (await templates.SaveAsync(New(new string('a', 81), "Hi"), Ct)).Problem);

        var thanks = (await templates.SaveAsync(New(" Thanks ", "Thank you!\r\nBest", "Re: your order"), Ct)).Template!;
        var later = (await templates.SaveAsync(New("Later", "I will answer tomorrow.") with { HtmlBody = "<p>I will answer <strong>tomorrow</strong>.</p>" }, Ct)).Template!;
        Assert.Equal("Thanks", thanks.Name);
        Assert.Equal("Thank you!\nBest", thanks.Body);
        Assert.Equal(TemplateProblem.NameTaken, (await templates.SaveAsync(New("thanks", "Other"), Ct)).Problem);

        var renamed = await templates.SaveAsync(thanks with { Name = "Thank you", Body = "Many thanks" }, Ct);
        Assert.True(renamed.Saved);
        var all = await templates.ListAsync(Ct);
        Assert.Equal(["Thank you", "Later"], all.Select(t => t.Name));
        Assert.Equal("Many thanks", all[0].Body);
        Assert.Equal("Re: your order", all[0].Subject);
        Assert.Equal(later.Id, all[1].Id);
        Assert.Equal("<p>I will answer <strong>tomorrow</strong>.</p>", all[1].HtmlBody);
        Assert.Null(all[0].HtmlBody);
    }

    [Fact]
    public async Task Templates_are_duplicated_moved_and_deleted()
    {
        var templates = Templates();
        var a = (await templates.SaveAsync(New("A", "first") with { HtmlBody = "<p><em>first</em></p>" }, Ct)).Template!;
        var b = (await templates.SaveAsync(New("B", "second"), Ct)).Template!;

        var copy = await templates.DuplicateAsync(a.Id, name => $"{name} (copy)", Ct);
        var copy2 = await templates.DuplicateAsync(a.Id, name => $"{name} (copy)", Ct);
        Assert.Equal("A (copy)", copy!.Name);
        Assert.Equal("A (copy) 2", copy2!.Name);
        Assert.Equal("first", copy.Body);
        Assert.Equal("<p><em>first</em></p>", copy.HtmlBody);

        Assert.True(await templates.MoveAsync(b.Id, -1, Ct));
        Assert.False(await templates.MoveAsync(b.Id, -1, Ct)); // already first
        Assert.Equal(["B", "A", "A (copy)", "A (copy) 2"], (await templates.ListAsync(Ct)).Select(t => t.Name));

        await templates.DeleteAsync(a.Id, Ct);
        Assert.Equal(["B", "A (copy)", "A (copy) 2"], (await templates.ListAsync(Ct)).Select(t => t.Name));
        Assert.Null(await templates.DuplicateAsync(a.Id, name => name, Ct));
    }

    [Fact]
    public async Task A_copy_of_a_long_name_keeps_its_beginning_and_its_number()
    {
        var templates = Templates();
        var longName = "Quarterly report " + new string('x', MessageTemplates.MaxNameLength - 17);
        var source = (await templates.SaveAsync(new MessageTemplate(new TemplateId(0), longName, "S", "body", 0, DateTimeOffset.UtcNow), Ct)).Template!;

        var copy = await templates.DuplicateAsync(source.Id, name => $"{name} (copy)", Ct);
        var copy2 = await templates.DuplicateAsync(source.Id, name => $"{name} (copy)", Ct);
        var copy3 = await templates.DuplicateAsync(source.Id, name => $"{name} (copy)", Ct);

        Assert.All(new[] { copy!, copy2!, copy3! }, t => Assert.StartsWith("Quarterly report", t.Name, StringComparison.Ordinal));
        Assert.All(new[] { copy!, copy2!, copy3! }, t => Assert.True(t.Name.Length <= MessageTemplates.MaxNameLength));
        Assert.EndsWith(" 2", copy!.Name, StringComparison.Ordinal); // cut, it would be the name of the source
        Assert.EndsWith(" 3", copy2!.Name, StringComparison.Ordinal);
        Assert.Equal(4, (await templates.ListAsync(Ct)).Select(t => t.Name.ToUpperInvariant()).Distinct().Count());
    }
}
