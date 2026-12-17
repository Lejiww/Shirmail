// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Tests.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Screenshots for the public presentation page (atelier-nord.example/shirmail): the real application, with a
/// fictitious mailbox written for it. Every name and address is invented, on domains reserved for
/// examples (RFC 2606), so that nothing real or private appears on a public page.
/// </summary>
public sealed class ShowcaseScreenshotTests
{
    internal const string Persona = "Alex Morgan";
    internal const string PersonaAddress = "alex@example.org";

    private const string DigestHtml = """
        <div style="max-width: 600px; font-family: Arial, sans-serif; color: #202124">
          <div style="background-color: #2B5CE6; color: #FFFFFF; padding: 20px 24px">
            <h1 style="margin: 0; font-size: 22px">The Weekly Digest</h1>
            <p style="margin: 4px 0 0 0">Five stories worth your time</p>
          </div>
          <div style="padding: 16px 24px">
            <h2 style="font-size: 18px">This week</h2>
            <p>A practical guide to a calmer inbox, three tools for better focus, and why the best data is the data nobody collects.</p>
            <table style="border-collapse: collapse; width: 100%">
              <tr>
                <td style="padding: 8px; border: 1px solid #DADCE0"><b>Guide</b><br>Inbox zero, without the stress</td>
                <td style="padding: 8px; border: 1px solid #DADCE0"><b>Tools</b><br>Three apps for deep work</td>
              </tr>
            </table>
            <p><a href="https://digest.example.net/this-week">Read the full issue</a></p>
            <p><img data-shirmail-remote="https://cdn.digest.example.net/cover.png" alt="" width="240" height="120"> <img data-shirmail-remote="https://cdn.digest.example.net/tools.png" alt="" width="240" height="120"></p>
          </div>
          <p style="padding: 0 24px; color: #5F6368; font-size: 12px">You receive this email because you subscribed to The Weekly Digest.<img data-shirmail-remote="https://digest.example.net/open.gif?r=5fa1c" width="1" height="1" alt=""></p>
        </div>
        """;

    internal static TestMailServer Mailbox(DateTimeOffset now)
    {
        var server = new TestMailServer();
        var inbox = server.Add("INBOX", SpecialFolder.Inbox);
        inbox.Recipient = new(Persona, PersonaAddress);
        server.Add("Starred", SpecialFolder.Flagged);
        server.Add("Sent", SpecialFolder.Sent);
        server.Add("Drafts", SpecialFolder.Drafts);
        server.Add("Spam", SpecialFolder.Junk);
        server.Add("Trash", SpecialFolder.Trash);
        foreach (var name in new[] { "Clients", "Invoices", "Projects", "Travel" })
        {
            server.Add(name, SpecialFolder.None);
        }

        var today = new DateTimeOffset(now.ToLocalTime().Date, now.ToLocalTime().Offset);
        for (var i = 0; i < 9; i++)
        {
            inbox.Add("Mega Deals", "offers@deals.example.com", $"Flash sale #{i + 1}: up to 70% off", "Limited offer.", today.AddDays(-30 - (i * 7)), seen: i % 3 != 0, size: 48_000 + (i * 3_100));
        }

        for (var i = 0; i < 5; i++)
        {
            inbox.Add("Daily Promo", "news@promo.example.net", $"Today's picks, edition {i + 1}", "Our selection.", today.AddDays(-20 - (i * 9)), seen: true, size: 36_500 + (i * 2_300));
        }

        inbox.Add("Hannah Weber", "hannah.weber@example.com", "Photos from the offsite", "Here are the best shots from last week.", today.AddDays(-3).AddHours(15), attachment: true, seen: true, size: 418_000);
        inbox.Add("Travel desk", "travel@example.net", "Your trip to Lisbon is confirmed", "Your booking reference is ready.", today.AddDays(-2).AddHours(10), seen: true, size: 21_400);
        inbox.Add("Accounting", "billing@example.com", "Invoice INV-2048 paid", "Thank you, the payment has been received.", today.AddDays(-2).AddHours(8), attachment: true, size: 96_300);
        inbox.Add("The Weekly Digest", "digest@example.net", "Five stories worth your time", "A calmer inbox, better focus.", today.AddDays(-1).AddHours(18), html: DigestHtml, blockedImages: 3, size: 64_800);
        inbox.Add("Lucas Bernard", "lucas.bernard@example.com", "Re: Contract signed", "Great, everything is in order on our side.", today.AddDays(-1).AddHours(11), attachment: true, size: 228_000);
        inbox.Add("Maya Chen", "maya.chen@example.org", "Design review moved to 10:00", "Same room, just one hour earlier.", today.AddHours(8).AddMinutes(40), flagged: true, size: 6_200);
        inbox.Add("Olivia Grant", "olivia.grant@example.com", "Question about the new plan", "Could you tell me more about the options?", today.AddHours(9).AddMinutes(15), size: 7_900);
        inbox.Add(
            "Emma Laurent",
            "emma.laurent@example.com",
            "Website proposal",
            "Hi Alex,\n\nThanks for the call this morning. As promised, here is our proposal for the new website, with the brief and a first mock-up of the home page.\n\nWe can start on Monday and deliver the first version within three weeks.\n\nLet me know if you have any questions.\n\nBest regards,\nEmma Laurent\nStudio Lumen",
            today.AddHours(10).AddMinutes(24),
            attachment: true,
            attachments: [new AttachmentInfo("Project_brief.pdf", "application/pdf", 312 * 1024, "2"), new AttachmentInfo("Homepage_mockup.png", "image/png", 1_480_000, "3")],
            size: 470_000);
        server.Lists["offers@deals.example.com"] = "<https://deals.example.com/unsubscribe/7>";
        server.Lists["news@promo.example.net"] = "<https://promo.example.net/unsubscribe/3>";
        server.Lists["digest@example.net"] = "<https://digest.example.net/unsubscribe/1>";
        server.Quota = new MailQuota(3_900_000_000, 15L * 1024 * 1024 * 1024);
        return server;
    }

    /// <summary>
    /// Years of mail from four bulk senders, as a mailbox that needs sorting out looks: thousands of messages and
    /// hundreds of megabytes each, the newest ones older than the personal mail of the last days.
    /// </summary>
    private static void AddYearsOfBulkMail(TestMailServer server)
    {
        var inbox = server["INBOX"];
        var today = new DateTimeOffset(UiHarness.Now.ToLocalTime().Date, UiHarness.Now.ToLocalTime().Offset);
        (string Name, string Address, int Count, long Bytes, double HoursApart, string[] Subjects, string Preview)[] senders =
        [
            ("Shopping Deals", "deals@shopping.example.com", 3847, 1_932_000_000, 6.5, ["Today only: up to 70% off", "Your basket misses you", "New arrivals picked for you", "Last hours of the sale"], "Limited offer, while stocks last."),
            ("Daily Newsletter", "daily@newsletter.example.net", 2154, 883_000_000, 24, ["Your morning briefing", "Five stories worth your time", "The day in ten minutes"], "The stories of the day, in one read."),
            ("Travel Offers", "offers@travel.example.com", 1270, 644_000_000, 19, ["Weekend escapes from 49", "Fly south this winter", "Your next city break"], "Flights and hotels, selected for you."),
            ("Social Notifications", "notify@social.example.org", 984, 343_000_000, 26, ["You have new notifications", "3 people reacted to your post", "Someone mentioned you"], "See what happened while you were away."),
        ];
        foreach (var (name, address, count, bytes, hoursApart, subjects, preview) in senders)
        {
            var average = bytes / count;
            for (var i = 0; i < count; i++)
            {
                inbox.Add(name, address, subjects[i % subjects.Length], preview, today.AddDays(-2).AddHours(-(i * hoursApart) - (address.Length % 5)),
                    seen: i % 4 != 0, size: average + (((i % 9) - 4) * (average / 40)));
            }

            server.Lists[address] = $"<https://{address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..]}/unsubscribe>";
        }

        server.Quota = new MailQuota(4_400_000_000, 15L * 1024 * 1024 * 1024);
    }

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open(AppTheme theme, Action<TestMailServer>? prepare = null, MailLayout layout = MailLayout.Classic, int? syncWindow = null)
    {
        var server = Mailbox(UiHarness.Now);
        prepare?.Invoke(server);
        var harness = new UiHarness("en", theme, server: server);
        harness.Session.Current = harness.Session.Current with { Layout = layout, SyncWindow = syncWindow ?? harness.Session.Current.SyncWindow };
        UiHarness.Run(() => harness.AddAccountAsync(Persona, PersonaAddress));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Mailbox_reading_a_message(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        Assert.Equal("Website proposal", UiHarness.Find<TextBlock>(window, "ReadingSubject").Text);
        UiHarness.Capture(window, $"showcase-mailbox-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Command_bar_over_the_mailbox(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        shell.OpenCommandBarCommand.Execute(null);
        var bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        bar.Query = "re";
        UiHarness.Run(() => Task.Delay(250));
        UiHarness.Pump();
        UiHarness.Capture(window, $"showcase-commands-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Stacks_by_sender(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme, AddYearsOfBulkMail, syncWindow: UserPreferences.MaxSyncWindow);
        using var _ = harness;
        UiHarness.Run(() => shell.ShowStacksCommand.ExecuteAsync(null));
        var page = shell.StacksPage!;
        UiHarness.WaitUntil(() => page.HasLoaded && !page.IsLoading, "stacks grouped");
        page.SelectedOrder = page.OrderOptions.First(o => o.Value == StackOrder.Size);
        UiHarness.WaitUntil(() => !page.IsLoading && page.Stacks.Count > 0 && page.Stacks[0].Stack.Key == "deals@shopping.example.com", "the stacks that take the most room come first");
        Assert.Equal(["Shopping Deals", "Daily Newsletter", "Travel Offers", "Social Notifications"], page.Stacks.Take(4).Select(s => s.Title));
        Assert.Equal([3847, 2154, 1270, 984], page.Stacks.Take(4).Select(s => s.Stack.Count));
        page.SelectedStack = page.Stacks[0];
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ScrollViewer>(window, "StackCardScroller").IsEffectivelyVisible);
        UiHarness.Capture(window, $"showcase-stacks-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Table_layout(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme, layout: MailLayout.Table);
        using var _ = harness;
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "TableHeader").IsEffectivelyVisible);
        UiHarness.Capture(window, $"showcase-layout-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Tracking_pixel_blocked(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "The Weekly Digest");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && !mailbox.Reading.IsLoadingImages, "digest loaded");
        UiHarness.Pump();
        Assert.Empty(harness.Images.Requested);
        Assert.True(UiHarness.Find<Border>(window, "TrackerNotice").IsVisible);
        UiHarness.Capture(window, $"showcase-trackers-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Cleanup_by_sender(AppTheme theme)
    {
        // The same mailbox as the Stacks capture: what Stacks showed, Clean-up acts on.
        var (harness, shell, window) = Open(theme, AddYearsOfBulkMail);
        using var _ = harness;
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        UiHarness.Run(() => page.AnalyseCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Equal(["deals@shopping.example.com", "daily@newsletter.example.net", "offers@travel.example.com", "notify@social.example.org"], page.Senders.Take(4).Select(s => s.Address));
        UiHarness.Capture(window, $"showcase-cleanup-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    /// <summary>A busy week of the fictitious calendar: meetings, a recurring stand-up and a trip.</summary>
    internal static void AddWeekEvents(UiHarness harness, CalendarViewModel page, int weeksAhead = 0)
    {
        var calendar = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None))[0].Id;
        var team = UiHarness.Run(() => harness.CalendarStore.SaveCalendarAsync(new CalendarInfo(default, null, "Team", CalendarSource.Local) { Color = 3 }, CancellationToken.None)).Id;
        var monday = CalendarLayout.StartOfWeek(page.Today, System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek).AddDays(7 * weeksAhead);
        CalendarEvent Event(CalendarId owner, DateOnly day, int startMinutes, int minutes, string title) => new()
        {
            CalendarId = owner,
            Uid = CalendarEvent.NewUid(),
            Title = title,
            Start = page.At(day, startMinutes),
            End = page.At(day, startMinutes + minutes),
            TimeZone = "UTC",
        };

        var events = new[]
        {
            Event(team, monday, 9 * 60, 30, "Stand-up") with { RecurrenceRule = "FREQ=DAILY;COUNT=5" },
            Event(calendar, monday, 10 * 60 + 30, 90, "Kick-off: website") with { Location = "Room 2" },
            Event(calendar, monday.AddDays(1), 13 * 60, 60, "Lunch with Lucas"),
            Event(team, monday.AddDays(1), 15 * 60, 120, "Workshop") with { Location = "Studio" },
            Event(calendar, monday.AddDays(2), 11 * 60, 60, "Call with Emma"),
            Event(team, monday.AddDays(3), 10 * 60, 90, "Design review") with { Location = "Room 1" },
            Event(calendar, monday.AddDays(3), 16 * 60, 60, "Dentist"),
            Event(calendar, monday.AddDays(4), 14 * 60, 90, "Quarterly planning"),
            Event(calendar, monday.AddDays(4), 18 * 60, 120, "Team dinner") with { Location = "Riverside" },
            Event(calendar, monday.AddDays(5), 0, 24 * 60, "Trip to Lisbon") with { IsAllDay = true, Start = CalendarLayout.DateInstant(monday.AddDays(5)), End = CalendarLayout.DateInstant(monday.AddDays(7)) },
        };
        foreach (var item in events)
        {
            UiHarness.Run(() => harness.CalendarEvents.SaveAsync(item, CancellationToken.None));
        }

    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Calendar_week(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        AddWeekEvents(harness, page);
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.Contains(page.Days.SelectMany(d => d.Events), b => b.Title == "Design review");
        UiHarness.Capture(window, $"showcase-calendar-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    private const string InvitationSubject = "Invitation: Design review";

    private const string Invitation = """
        BEGIN:VCALENDAR
        PRODID:-//Example//Example//EN
        VERSION:2.0
        METHOD:REQUEST
        BEGIN:VEVENT
        DTSTART:20261029T090000Z
        DTEND:20261029T103000Z
        DTSTAMP:20261025T090000Z
        ORGANIZER;CN=Maya Chen:mailto:maya.chen@example.org
        UID:design-review@example.org
        ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE;CN=Alex Morgan:mailto:alex@example.org
        ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED;CN=Lucas Bernard:mailto:lucas.bernard@example.com
        LOCATION:Room 1
        SEQUENCE:0
        STATUS:CONFIRMED
        SUMMARY:Design review
        END:VEVENT
        END:VCALENDAR
        """;

    private static readonly (string Name, string Value)[] VerifiedHeaders =
    [
        ("Authentication-Results", "mx.example.org; spf=pass (domain of emma.laurent@example.com designates 203.0.113.25 as permitted sender) smtp.mailfrom=example.com; dkim=pass header.d=example.com header.s=mail2026; dmarc=pass (p=REJECT) header.from=example.com"),
        ("Received", "from mail.example.com (mail.example.com [203.0.113.25]) by mx.example.org with ESMTPS (TLS1.3) id 4f21; Sun, 25 Oct 2026 09:24:05 +0000"),
        ("Received", "from laptop.example.com ([10.0.0.12]) by mail.example.com with ESMTPSA (TLS1.3) id 9a07; Sun, 25 Oct 2026 09:24:02 +0000"),
        ("DKIM-Signature", "v=1; a=rsa-sha256; d=example.com; s=mail2026; h=from:to:subject:date; bh=abc; b=def"),
        ("From", "Emma Laurent <emma.laurent@example.com>"),
        ("To", "Alex Morgan <alex@example.org>"),
        ("Subject", "Website proposal"),
        ("Date", "Sun, 25 Oct 2026 10:24:00 +0100"),
        ("Message-ID", "<proposal-2026@example.com>"),
    ];

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Invitation_received(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme, server =>
            server["INBOX"].Add("Maya Chen", "maya.chen@example.org", InvitationSubject, "Let's review the new home page together.", UiHarness.Now.AddMinutes(-20), calendar: Invitation));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == InvitationSubject);
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasInvitation, "invitation shown");
        UiHarness.Pump();
        Assert.True(mailbox.Reading.Invitation!.CanAnswer);
        Assert.True(UiHarness.Find<Border>(window, "InvitationCard").IsVisible);
        UiHarness.Capture(window, $"showcase-invitation-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Message_details(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme, server =>
            server.HeaderSections["Website proposal"] = [.. VerifiedHeaders.Select(f => new HeaderField(f.Name, f.Value, $"{f.Name}: {f.Value}"))]);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        UiHarness.Find<Button>(window, "MessageDetailsButton").Command!.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is MessageDetailsViewModel { IsLoaded: true }, "details loaded");
        var page = (MessageDetailsViewModel)shell.Overlay!;
        Assert.Equal(OriginVerdict.Verified, page.Report!.Verdict);
        UiHarness.Pump();
        UiHarness.Capture(window, $"showcase-details-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Compose_a_message(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.To = "Emma Laurent <emma.laurent@example.com>, Lucas Bernard <lucas.bernard@example.com>";
        compose.Cc = "Maya Chen <maya.chen@example.org>";
        compose.Subject = "Website: next steps";
        compose.Body = "Hi Emma, hi Lucas,\n\nThanks for the proposal, it looks great. Let's start on Monday as planned.\n\nCould you send the first mock-ups by Friday? Maya will join the design review on Thursday.\n\nBest,\nAlex";
        harness.Files.ToPick.Add(new PickedFile("Signed_quote.pdf", "application/pdf", new byte[184 * 1024]));
        UiHarness.Run(() => compose.AttachCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Equal(2, compose.ToField.Chips.Count);
        UiHarness.Capture(Assert.Single(((Views.MainWindow)window).ChildWindows), $"showcase-compose-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Subscriptions(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSubscriptionsCommand.ExecuteAsync(shell.CurrentAccount));
        var page = Assert.IsType<SubscriptionsViewModel>(shell.Overlay);
        UiHarness.WaitUntil(() => !page.IsLoading, "subscriptions search");
        UiHarness.Pump();
        Assert.Contains(page.Senders, s => s.Address == "digest@example.net");
        page.SelectedMessage = page.Messages[0];
        UiHarness.WaitUntil(() => !page.IsPreviewLoading && page.PreviewText.Length > 0, "message preview");
        UiHarness.Pump();
        UiHarness.Capture(window, $"showcase-subscriptions-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Unified_inbox(AppTheme theme)
    {
        const string personal = "alex.morgan@example.net";
        var (harness, shell, window) = Open(theme, server =>
        {
            var other = new TestMailServer();
            var inbox = other.Add("INBOX", SpecialFolder.Inbox);
            inbox.Recipient = new("Alex Morgan", personal);
            other.Add("Sent", SpecialFolder.Sent);
            other.Add("Trash", SpecialFolder.Trash);
            var today = new DateTimeOffset(UiHarness.Now.ToLocalTime().Date, UiHarness.Now.ToLocalTime().Offset);
            inbox.Add("Sam Rivera", "sam.rivera@example.net", "Climbing on Saturday?", "Are you in for Saturday morning?", today.AddHours(9).AddMinutes(50));
            inbox.Add("Book Club", "club@books.example.net", "November pick: vote now", "Three titles to choose from.", today.AddDays(-1).AddHours(20));
            inbox.Add("Nora Patel", "nora.patel@example.net", "Holiday photos", "Here are the photos from the lake.", today.AddDays(-1).AddHours(14), attachment: true);
            inbox.Add("Garden Centre", "hello@garden.example.net", "Your order has shipped", "Your parcel is on its way.", today.AddDays(-2).AddHours(12), seen: true);
            server.ByAccount[personal] = other;
        });
        using var _ = harness;
        var account = Account.Create(
            new ManualAccountSettings("Alex (personal)", personal, "alex.morgan",
                new ServerEndpoint("imap.example.net", 993, TransportSecurity.SslOnConnect),
                new ServerEndpoint("smtp.example.net", 465, TransportSecurity.SslOnConnect)),
            UiHarness.Now.AddMinutes(1));
        UiHarness.Run(async () =>
        {
            await harness.Accounts.AddAsync(account, CancellationToken.None);
            await harness.Vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.Password), "test-only", CancellationToken.None);
        });
        window.Close();

        // Shell again, now with both accounts.
        var shell2 = harness.CreateShell();
        var window2 = harness.ShowMainWindow(shell2);
        UiHarness.Run(() => shell2.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell2.SyncOtherAccountsAsync(CancellationToken.None));
        UiHarness.Run(() => shell2.ShowAllInboxesCommand.ExecuteAsync(null));
        var mailbox = shell2.Mailbox!;
        UiHarness.WaitUntil(() => mailbox.Messages.Any(m => m.Sender == "Sam Rivera") && mailbox.Messages.Any(m => m.Sender == "Emma Laurent"), "both accounts merged");
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Sender == "Sam Rivera");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        UiHarness.Capture(window2, $"showcase-unified-{theme.ToString().ToLowerInvariant()}");
        window2.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Search_with_syntax(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme, server =>
        {
            var today = new DateTimeOffset(UiHarness.Now.ToLocalTime().Date, UiHarness.Now.ToLocalTime().Offset);
            var inbox = server["INBOX"];
            inbox.Add("Emma Laurent", "emma.laurent@example.com", "Re: Website proposal, updated timeline", "Here is the updated timeline for the proposal.", today.AddDays(-4).AddHours(16), seen: true);
            inbox.Add("Emma Laurent", "emma.laurent@example.com", "Proposal: maintenance plan", "As discussed, our proposal for the maintenance plan.", today.AddDays(-9).AddHours(11), seen: true, attachment: true);
        });
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SearchText = "from:emma proposal";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        UiHarness.WaitUntil(() => mailbox.Messages.Count >= 3 && mailbox.Messages.All(m => m.Sender == "Emma Laurent"), "search results");
        mailbox.SelectedMessage = mailbox.Messages[0];
        var opened = mailbox.SelectedMessage.Key;
        // Typing also starts a search a moment later, which lists the results again: the message picked meanwhile stays open.
        UiHarness.Run(() => Task.Delay(MailboxViewModel.SearchDelay * 3));
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        Assert.Equal(opened, mailbox.SelectedMessage?.Key);
        Assert.Equal(opened, mailbox.Reading.Message?.Key);
        UiHarness.Capture(window, $"showcase-search-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact]
    public void Ocean_palette_on_the_mailbox()
    {
        var (harness, shell, window) = Open(AppTheme.Dark);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Appearance));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        var palette = settings.Palette!;
        palette.Selected = palette.Options.Single(o => o.Palette == ColorPalette.Ocean);
        palette.ApplyCommand.Execute(null);
        UiHarness.Run(() => settings.PendingSave);
        settings.CloseCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal(ColorPalette.Ocean, harness.Session.Current.Palette);
        UiHarness.Capture(window, "showcase-palette-ocean-dark");
        window.Close();
    }

    [AvaloniaFact]
    public void Keyboard_shortcuts_settings()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Shortcuts));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.True(settings.IsShortcuts);
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "showcase-shortcuts-light");
        settings.CloseCommand.Execute(null);
        window.Close();
    }

    [AvaloniaFact]
    public void Smime_signed_and_encrypted_message()
    {
        const string sender = "lucas.bernard@example.com";
        var server = Mailbox(UiHarness.Now);
        using var harness = new UiHarness("en", AppTheme.Light, server: server);
        using var pki = new SmimeTestPki();
        var alex = UiHarness.Run(() => harness.AddAccountAsync(Persona, PersonaAddress));
        UiHarness.Run(async () =>
        {
            await harness.SmimeKeys.AddAuthorityAsync(pki.AuthorityDer, CancellationToken.None);
            var alexCertificate = pki.Issue(PersonaAddress);
            await harness.SmimeKeys.AddIdentityAsync(alex.Id, alexCertificate.Pfx, SmimeTestPki.Password, CancellationToken.None);
            var lucas = AccountId.New();
            await harness.SmimeKeys.AddIdentityAsync(lucas, pki.Issue(sender).Pfx, SmimeTestPki.Password, CancellationToken.None);
            await harness.SmimeKeys.AddRecipientAsync(PersonaAddress, alexCertificate.PublicDer, replace: false, CancellationToken.None);
            var mime = new MimeKitComposer().Compose(new OutgoingMessage(
                new MailboxAddress("Lucas Bernard", sender), [new MailboxAddress(Persona, PersonaAddress)], [], [], "Signed contract and bank details",
                "Hi Alex,\n\nThe contract is signed on our side. Our bank details for the first invoice are below, sent encrypted as agreed.\n\nBest regards,\nLucas Bernard",
                [], "<contract-details@example.com>", null, [], UiHarness.Now)).Transport;
            var protectedMime = await harness.Smime.ProtectAsync(lucas, sender, mime, sign: true, [PersonaAddress], CancellationToken.None);
            server["INBOX"].Add("Lucas Bernard", sender, "Signed contract and bank details", string.Empty, UiHarness.Now.AddMinutes(5),
                messageId: "<contract-details@example.com>", size: protectedMime.Length, protectedMime: protectedMime, protection: MessageProtection.Encrypted);
        });
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == "Signed contract and bank details");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasSmimeStatus, "encrypted message read");
        UiHarness.Pump();
        Assert.True(mailbox.Reading.IsDecrypted);
        Assert.True(UiHarness.Find<Border>(window, "SmimeStatusPanel").IsVisible);
        UiHarness.Capture(window, "showcase-smime-light");
        window.Close();
    }
}
