// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;

namespace Shirmail.Application.Compose;

public readonly record struct TemplateId(long Value);

/// <summary>
/// A ready-made reply: a name to find it, an optional subject, and the text inserted into the message.
/// Kept on this computer only, shared by every account.
/// </summary>
public sealed record MessageTemplate(TemplateId Id, string Name, string Subject, string Body, int Position, DateTimeOffset UpdatedAt)
{
    public bool IsNew => Id.Value == 0;

    /// <summary>The text formatted in the WYSIWYG editor, or null for a plain-text template (<see cref="Body"/> is then the only text).</summary>
    public string? HtmlBody { get; init; }
}

public interface ITemplateStore
{
    /// <summary>Every template, in the user's order.</summary>
    Task<IReadOnlyList<MessageTemplate>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Inserts (at the end of the list) or updates; returns the template with its identifier.</summary>
    Task<MessageTemplate> SaveAsync(MessageTemplate item, CancellationToken cancellationToken);

    Task DeleteAsync(TemplateId id, CancellationToken cancellationToken);

    /// <summary>Gives the templates the positions of <paramref name="order"/>, in one transaction.</summary>
    Task ReorderAsync(IReadOnlyList<TemplateId> order, CancellationToken cancellationToken);
}

/// <summary>Why a template cannot be saved; the presentation layer says it in the user's language.</summary>
public enum TemplateProblem
{
    None,
    NameMissing,
    NameTaken,
    NameTooLong,
    BodyMissing,
    BodyTooLong,
}

public sealed record TemplateSaveResult(TemplateProblem Problem, MessageTemplate? Template)
{
    public bool Saved => Problem == TemplateProblem.None;
}

/// <summary>Use cases of the ready-made replies: list, save (checked), duplicate, move, delete.</summary>
public sealed partial class MessageTemplates
{
    public const int MaxNameLength = 80;
    public const int MaxBodyLength = 20_000;

    private readonly ITemplateStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<MessageTemplates> _logger;

    public MessageTemplates(ITemplateStore store, TimeProvider time, ILogger<MessageTemplates> logger)
    {
        _store = store;
        _time = time;
        _logger = logger;
    }

    public Task<IReadOnlyList<MessageTemplate>> ListAsync(CancellationToken cancellationToken) => _store.ListAsync(cancellationToken);

    /// <summary>Checks then saves a new or changed template: a name (unique, case aside) and a text are required.</summary>
    public async Task<TemplateSaveResult> SaveAsync(MessageTemplate template, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        var name = (template.Name ?? string.Empty).Trim();
        var body = (template.Body ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n', ' ');
        var problem = name.Length == 0 ? TemplateProblem.NameMissing
            : name.Length > MaxNameLength ? TemplateProblem.NameTooLong
            : body.Length == 0 ? TemplateProblem.BodyMissing
            : body.Length > MaxBodyLength ? TemplateProblem.BodyTooLong
            : TemplateProblem.None;
        if (problem == TemplateProblem.None)
        {
            var existing = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
            if (existing.Any(t => t.Id != template.Id && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                problem = TemplateProblem.NameTaken;
            }
        }

        if (problem != TemplateProblem.None)
        {
            return new TemplateSaveResult(problem, null);
        }

        var saved = await _store.SaveAsync(
            template with { Name = name, Subject = (template.Subject ?? string.Empty).Trim(), Body = body, HtmlBody = string.IsNullOrWhiteSpace(template.HtmlBody) ? null : template.HtmlBody, UpdatedAt = _time.GetUtcNow() },
            cancellationToken).ConfigureAwait(false);
        LogSaved(template.IsNew);
        return new TemplateSaveResult(TemplateProblem.None, saved);
    }

    /// <summary>
    /// A copy of a template, named from <paramref name="copyName"/> (a translated "{name} (copy)" given by the
    /// presentation layer); a number is added when that name is taken too. A name too long loses its end, never
    /// its beginning or its number, and stays different from the other names.
    /// </summary>
    public async Task<MessageTemplate?> DuplicateAsync(TemplateId id, Func<string, string> copyName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(copyName);
        var all = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        if (all.FirstOrDefault(t => t.Id == id) is not { } source)
        {
            return null;
        }

        var baseName = copyName(source.Name).Trim();
        var name = Fit(baseName, string.Empty);
        for (var n = 2; all.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = Fit(baseName, $" {n.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        }

        return await _store.SaveAsync(source with { Id = new TemplateId(0), Name = name, UpdatedAt = _time.GetUtcNow() }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><paramref name="text"/> cut so that it fits <see cref="MaxNameLength"/> with <paramref name="suffix"/> after it (a character is never split).</summary>
    private static string Fit(string text, string suffix)
    {
        var room = MaxNameLength - suffix.Length;
        if (text.Length > room)
        {
            var cut = room > 0 && char.IsHighSurrogate(text[room - 1]) ? room - 1 : room;
            text = text[..cut].TrimEnd();
        }

        return text + suffix;
    }

    /// <summary>Moves a template one place up (<paramref name="offset"/> = -1) or down (+1) in the list.</summary>
    public async Task<bool> MoveAsync(TemplateId id, int offset, CancellationToken cancellationToken)
    {
        var order = (await _store.ListAsync(cancellationToken).ConfigureAwait(false)).Select(t => t.Id).ToList();
        var from = order.IndexOf(id);
        var to = from + Math.Sign(offset);
        if (from < 0 || to < 0 || to >= order.Count)
        {
            return false;
        }

        (order[from], order[to]) = (order[to], order[from]);
        await _store.ReorderAsync(order, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task DeleteAsync(TemplateId id, CancellationToken cancellationToken) => _store.DeleteAsync(id, cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Message template saved (new: {IsNew})")]
    private partial void LogSaved(bool isNew);
}
