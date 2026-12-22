// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>The names saved in the contacts of a phone: read when wanted and allowed, forgotten at once otherwise.</summary>
public sealed class ContactNamesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ContactNames Create(FakeContacts device, bool wanted = true) =>
        new(device, NullLogger<ContactNames>.Instance) { IsWanted = wanted };

    [Fact]
    public async Task A_saved_name_replaces_the_one_of_the_message_whatever_the_case_of_the_address()
    {
        var device = new FakeContacts(new("Mum@Example.org ", " Mum\r\n at  home "), new("not an address", "Nobody"), new("x@example.org", " "), new("y@example.org", "Y@example.org"));
        using var names = Create(device);
        await names.WhenLoadedAsync(Ct);

        Assert.Equal("Mum at home", names.NameOf("mum@example.ORG"));
        Assert.Equal("Mum at home", names.LabelOf(new MailboxAddress("Mrs Smith", "mum@example.org")));
        Assert.Single(names.All);
        Assert.Equal("Other", names.LabelOf(new MailboxAddress("Other", "other@example.org")));
        Assert.Equal("x@example.org", names.LabelOf(new MailboxAddress(null, "x@example.org")));
        Assert.Equal("Other", ((ContactNames?)null).LabelOf(new MailboxAddress("Other", "other@example.org")));
        Assert.Null(names.NameOf(null));
    }

    [Fact]
    public async Task Refused_nothing_is_read_and_allowed_later_the_names_come_at_once()
    {
        var device = new FakeContacts(new DeviceContact("mum@example.org", "Mum")) { IsAllowed = false };
        using var names = Create(device);
        await names.WhenLoadedAsync(Ct);
        Assert.False(names.IsActive);
        Assert.Empty(names.All);
        Assert.Equal(0, device.Readings);

        var changes = 0;
        names.Changed += (_, _) => Interlocked.Increment(ref changes);
        device.IsAllowed = true;
        device.Raise();
        await names.WhenLoadedAsync(Ct);
        Assert.Equal("Mum", names.NameOf("mum@example.org"));
        Assert.Equal(1, changes);

        // Taken back: forgotten before the event returns.
        device.IsAllowed = false;
        device.Raise();
        Assert.Empty(names.All);
        Assert.Equal(2, changes);
        Assert.Equal(1, device.Readings);
    }

    [Fact]
    public async Task Not_wanted_the_contacts_are_not_read_and_turning_the_names_off_forgets_them_at_once()
    {
        var device = new FakeContacts(new DeviceContact("mum@example.org", "Mum"));
        using var names = Create(device, wanted: false);
        device.Raise();
        await names.WhenLoadedAsync(Ct);
        Assert.Equal(0, device.Readings);

        names.IsWanted = true;
        await names.WhenLoadedAsync(Ct);
        Assert.Equal("Mum", names.NameOf("mum@example.org"));

        names.IsWanted = false;
        Assert.Null(names.NameOf("mum@example.org"));
        device.Raise();
        await names.WhenLoadedAsync(Ct);
        Assert.Equal(1, device.Readings);
    }

    [Fact]
    public async Task Turned_off_while_the_contacts_are_read_nothing_is_kept()
    {
        var gate = new TaskCompletionSource();
        var device = new FakeContacts(new DeviceContact("mum@example.org", "Mum")) { Gate = gate.Task };
        using var names = Create(device);
        var reading = names.WhenLoadedAsync(Ct);
        await device.Started.Task.WaitAsync(Ct);
        names.IsWanted = false;
        gate.SetResult();
        await reading;
        Assert.Empty(names.All);
    }

    [Fact]
    public async Task Many_changes_in_a_row_are_read_once_and_announced_only_when_a_name_changed()
    {
        var device = new FakeContacts(new DeviceContact("mum@example.org", "Mum"));
        using var names = Create(device);
        await names.WhenLoadedAsync(Ct);
        var changes = 0;
        names.Changed += (_, _) => Interlocked.Increment(ref changes);

        for (var i = 0; i < 20; i++)
        {
            device.Raise();
        }

        await names.WhenLoadedAsync(Ct);
        Assert.Equal(2, device.Readings);
        Assert.Equal(0, changes);

        device.Contacts = [new("mum@example.org", "Mummy")];
        device.Raise();
        await names.WhenLoadedAsync(Ct);
        Assert.Equal("Mummy", names.NameOf("mum@example.org"));
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_reading_that_fails_leaves_the_names_of_the_messages_and_logs_no_contact()
    {
        var log = new RecordingLogger();
        var device = new FakeContacts(new DeviceContact("mum@example.org", "Mum")) { Failure = new InvalidOperationException("mum@example.org is broken") };
        using var names = new ContactNames(device, log) { IsWanted = true };
        await names.WhenLoadedAsync(Ct);
        Assert.Empty(names.All);
        var line = Assert.Single(log.Lines);
        Assert.DoesNotContain("mum", line, StringComparison.OrdinalIgnoreCase);

        device.Failure = null;
        device.Raise();
        await names.WhenLoadedAsync(Ct);
        Assert.Equal("Mum", names.NameOf("mum@example.org"));
    }

    [Theory]
    [InlineData("mum", "mum@example.org")]
    [InlineData("MÙM", "mum@example.org")]
    [InlineData("at ho", "mum@example.org")]
    [InlineData("\"at home\"", "mum@example.org")]
    [InlineData("h*e", "mum@example.org")]
    [InlineData("from:zoe", "zoe@example.org")]
    [InlineData("ome", null)]
    [InlineData("\"at ho\"", null)]
    [InlineData("subject:mum", null)]
    [InlineData("*", null)]
    public void A_search_finds_the_contacts_by_the_words_of_their_name(string text, string? expected)
    {
        var contacts = new Dictionary<string, string> { ["mum@example.org"] = "Mum at home", ["zoe@example.org"] = "Zoé (work)" };
        var found = ContactSearch.Find(contacts, SearchSyntax.Parse(text)).Values.SelectMany(a => a).Distinct();
        Assert.Equal(expected is null ? [] : [expected], found);
    }

    private sealed class FakeContacts(params DeviceContact[] contacts) : IDeviceContacts
    {
        private int _readings;

        public IReadOnlyList<DeviceContact> Contacts { get; set; } = contacts;

        public bool IsAllowed { get; set; } = true;

        public int Readings => _readings;

        public Task Gate { get; init; } = Task.CompletedTask;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; set; }

        public event EventHandler? Changed;

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);

        public async Task<IReadOnlyList<DeviceContact>> ReadAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _readings);
            Started.TrySetResult();
            await Gate;
            return Failure is { } failure ? throw failure : Contacts;
        }
    }

    private sealed class RecordingLogger : ILogger<ContactNames>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }
}
