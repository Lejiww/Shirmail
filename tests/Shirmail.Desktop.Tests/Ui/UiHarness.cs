// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Builds real windows wired to the real use cases, a temporary SQLite cache and a scripted IMAP
/// server; renders them with Skia and saves screenshots for visual review.
/// </summary>
internal sealed class UiHarness : IDisposable
{
    public const int ReferenceWidth = 1572;
    public const int ReferenceHeight = 1001;

    /// <summary>Saturday 25 October 2026, 11:00 local time: the reference mock-up's "today".</summary>
    public static readonly DateTimeOffset Now = new(2026, 10, 25, 11, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 25, 11, 0, 0)));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "shirmail-ui-" + Guid.NewGuid().ToString("N"));

    public UiHarness(string language = "en", AppTheme theme = AppTheme.Light, IMailServerProbe? probe = null, TestMailServer? server = null, TestDeviceContacts? deviceContacts = null, Func<IMailStore, IMailStore>? readThrough = null)
    {
        Localizer = TestLanguages.CreateLocalizer(language);
        Localizer.Current = Localizer;
        Probe = probe ?? new ScriptedProbe(ProbeOutcome.Success, ProbeOutcome.Success);
        // No undo delay for sending by default, so that a sent message leaves at once (undo tests set one).
        Session = new PreferencesSession(new UserPreferences { Theme = theme, Language = language, UndoSendSeconds = 0 });
        // As the composition of the application does it: how the mail is listened to follows the setting.
        Session.Changed += (_, _) => Pace.ListensOnMobileData = Session.Current.InstantMailOnMobileData;
        Store = new MemoryPreferencesStore();
        Appearance = new AppearanceService();
        Appearance.Apply(Session.Current);
        Time = new FixedTime(Now);
        Server = server ?? TestMailServer.LikeReference(Now);
        Vault = new TestVault();
        OAuth = new ScriptedOAuth();
        Credentials = new AccountCredentials(Vault, OAuth, Time, NullLogger<AccountCredentials>.Instance);

        var database = new SqliteDatabase(DatabasePath, NullLogger<SqliteDatabase>.Instance);
        Accounts = new SqliteAccountRepository(database);
        var mailStore = new SqliteMailStore(database);
        MailStore = mailStore;
        var access = new MailAccess(Accounts, Credentials, Server, NullLogger<MailAccess>.Instance, pace: Pace);
        Access = access;
        Operations = new SqlitePendingOperationStore(database);
        var processor = new OperationProcessor(access, Operations, mailStore, NullLogger<OperationProcessor>.Instance);
        var inboxes = new InboxMarks();
        Sync = new SynchronizeAccount(access, mailStore, processor, NullLogger<SynchronizeAccount>.Instance, inboxes: inboxes, pace: Pace, time: Time);
        Watch = new WatchInbox(access, inboxes, Awake, Time, NullLogger<WatchInbox>.Instance, Pace);
        // S/MIME keys live in the test folder; certificates are checked against the real clock (they are issued now).
        SmimeKeys = new Shirmail.Infrastructure.Mail.Smime.FileSmimeKeyStore(Path.Combine(_directory, "smime"), Vault);
        Smime = new Shirmail.Infrastructure.Mail.Smime.MimeKitSmime(SmimeKeys);
        Queries = new MailQueries(readThrough?.Invoke(mailStore) ?? mailStore, access, smime: Smime);
        Actions = new MessageActions(mailStore, Operations, processor);
        Smtp = new TestSmtp();
        Files = new TestFileDialogs();
        var drafts = new SqliteDraftStore(database);
        Outbox = new SqliteOutboxStore(database);
        Composer = new Composer(drafts, mailStore, access, Time);
        Templates = new MessageTemplates(new SqliteTemplateStore(database), Time, NullLogger<MessageTemplates>.Instance);
        CalendarStore = new SqliteCalendarStore(database);
        var recurrence = new Shirmail.Infrastructure.Calendar.IcalRecurrenceExpander();
        CalendarEvents = new ManageEvents(CalendarStore, recurrence, Time, NullLogger<ManageEvents>.Instance);
        Senders = new SenderLists(new SqliteSenderListStore(database), mailStore, Actions, Time, NullLogger<SenderLists>.Instance);
        Contacts = new Shirmail.Application.Contacts.ContactBook(new SqliteContactStore(database), Time);
        if (deviceContacts is not null)
        {
            // As the composition of the application does it: the names follow the setting.
            var names = new Shirmail.Application.Contacts.ContactNames(deviceContacts, NullLogger<Shirmail.Application.Contacts.ContactNames>.Instance) { IsWanted = Session.Current.DeviceContactNames };
            Session.Changed += (_, _) => names.IsWanted = Session.Current.DeviceContactNames;
            ContactNames = names;
        }

        Cleanup = new MailboxCleanup(access, mailStore, Time, NullLogger<MailboxCleanup>.Instance);
        Snooze = new SnoozeMessages(mailStore, Actions, Time, NullLogger<SnoozeMessages>.Instance);
        Folders = new ManageFolders(access, mailStore, NullLogger<ManageFolders>.Instance);
        OutboxProcessor = new OutboxProcessor(Outbox, Accounts, Credentials, Smtp, mailStore, Operations, processor, NullLogger<OutboxProcessor>.Instance, Time);
        Send = new SendMessage(drafts, Outbox, Accounts, new Shirmail.Infrastructure.Mail.MimeKitComposer(), OutboxProcessor, Time, NullLogger<SendMessage>.Instance, Smime, SmimeKeys);
        Calendar = new CalendarServices(new CalendarQueries(CalendarStore, recurrence), CalendarEvents, new CalendarSetup(CalendarStore, NullLogger<CalendarSetup>.Instance))
        {
            Reminders = new EventReminders(new CalendarQueries(CalendarStore, recurrence), CalendarStore, Time),
            Meetings = new MeetingInvitations(CalendarStore, new Shirmail.Infrastructure.Calendar.IcalCalendarCodec(), CalendarEvents, Send, Accounts, Time, NullLogger<MeetingInvitations>.Instance, MailStore, Composer),
            Recipients = new RecipientSuggestions(MailStore, Accounts, Time, Contacts, ContactNames),
            Files = new CalendarFiles(CalendarStore, new Shirmail.Infrastructure.Calendar.IcalCalendarCodec(), CalendarEvents, Time, NullLogger<CalendarFiles>.Instance),
        };
        Unsubscriber = new Unsubscriber(OneClick, Composer, Send, NullLogger<Unsubscriber>.Instance);
        UnsubscribeQueue = new SqliteUnsubscribeQueueStore(database);
        UnsubscribeWorker = new UnsubscribeWorker(UnsubscribeQueue, Unsubscriber, Cleanup, Accounts, Time, NullLogger<UnsubscribeWorker>.Instance) { RetryDelay = TimeSpan.FromMilliseconds(50) };
        OutboxActions = new OutboxActions(Outbox, OutboxProcessor);
        Downloads = new AttachmentDownloads(mailStore, access, Smime);
        Headers = new MessageHeaders(mailStore, access);
        QuoteTexts = new LocalizedQuoteTexts { Localizer = Localizer };
        RuleMail = new RuleMail(Composer, Send, Accounts, Templates, QuoteTexts, Time, NullLogger<RuleMail>.Instance, Queries);
        Rules = new MailRules(new SqliteMailRuleStore(database), mailStore, Actions, Cleanup, Time, NullLogger<MailRules>.Instance, Queries, Headers, new Shirmail.Infrastructure.Scripting.JintRuleScriptEngine(), RuleMail, Snooze, Accounts);
        Images = new TestImageFetcher();
        MessageImages = new MessageImages(new Shirmail.Infrastructure.Mail.RemoteImageLoader(Images));
        Search = new SearchMessages(new SqliteMessageSearch(database, mailStore), ContactNames);
        Notifier = new TestNotifier();
        Network = new TestNetwork();
        var test = new TestAccountConnection(Probe, NullLogger<TestAccountConnection>.Instance);
        Connection = new EditAccountConnection(Accounts, Vault, Credentials, test, NullLogger<EditAccountConnection>.Instance);
        Pictures = new AccountPictures(PictureStore, PictureSource, Credentials, Vault, OAuth, Time, NullLogger<AccountPictures>.Instance);
        ManageAccounts = new ManageAccounts(Accounts, Vault, test, NullLogger<ManageAccounts>.Instance, connection: Connection, pictures: Pictures, smime: SmimeKeys);
        SignIn = new OAuthSignIn(OAuth, test, Accounts, Vault, Credentials, Time, NullLogger<OAuthSignIn>.Instance);
    }

    /// <summary>The server of the calendars (none by default: nothing is synchronized).</summary>
    public ICalendarServer? CalendarServer { get; set; }

    private CalendarServices CalendarWithServer() => CalendarServer is not { } server ? Calendar : Calendar with
    {
        Sync = new CalendarSync(CalendarStore, CalendarStore, server, new Shirmail.Infrastructure.Calendar.IcalCalendarCodec(), Credentials, CalendarEvents, Time, NullLogger<CalendarSync>.Instance),
    };

    /// <summary>What a phone says of itself (nothing by default, as on a computer).</summary>
    public MailPace Pace { get; } = new();

    public MailAccess Access { get; }

    /// <summary>Simulated OAuth provider: Google configured, Microsoft not, sign-ins scripted by each test.</summary>
    public ScriptedOAuth OAuth { get; }

    public AccountCredentials Credentials { get; }

    public EditAccountConnection Connection { get; }

    /// <summary>Pictures of the accounts: kept in memory, none on the network unless a test sets one.</summary>
    public AccountPictures Pictures { get; }

    public TestPictureStore PictureStore { get; } = new();

    public TestPictureSource PictureSource { get; } = new();

    public OAuthSignIn SignIn { get; }

    public Localizer Localizer { get; }

    public LocalizedQuoteTexts QuoteTexts { get; }

    /// <summary>Mail sent by rules (forwards, answers), through the test SMTP server.</summary>
    public RuleMail RuleMail { get; }

    public IMailServerProbe Probe { get; }

    /// <summary>Published settings seen by the add-account search: by default, the domain publishes example servers.</summary>
    public ScriptedLookup Lookup { get; } = new();

    public PreferencesSession Session { get; }

    public MemoryPreferencesStore Store { get; }

    public AppearanceService Appearance { get; }

    public FixedTime Time { get; }

    public TestMailServer Server { get; }

    public TestVault Vault { get; }

    public Shirmail.Infrastructure.Mail.Smime.FileSmimeKeyStore SmimeKeys { get; }

    public Shirmail.Infrastructure.Mail.Smime.MimeKitSmime Smime { get; }

    public SqliteAccountRepository Accounts { get; }

    public SynchronizeAccount Sync { get; }

    public SqlitePendingOperationStore Operations { get; }

    public MessageActions Actions { get; }

    public TestSmtp Smtp { get; }

    public TestFileDialogs Files { get; }

    public SqliteOutboxStore Outbox { get; }

    public Composer Composer { get; }

    public MessageTemplates Templates { get; }

    public SenderLists Senders { get; }

    public Shirmail.Application.Contacts.ContactBook Contacts { get; }

    /// <summary>The names saved in the contacts of the device (null: a computer, which has none).</summary>
    public Shirmail.Application.Contacts.ContactNames? ContactNames { get; }

    /// <summary>The permissions of a phone (null: a computer, which has none). Set before the shell is made.</summary>
    public TestPermissions? Permissions { get; set; }

    public SqliteCalendarStore CalendarStore { get; }

    /// <summary>The database of this test, to damage it.</summary>
    public string DatabasePath => Path.Combine(_directory, "shirmail.db");

    public ManageEvents CalendarEvents { get; }

    public CalendarServices Calendar { get; }

    public MailboxCleanup Cleanup { get; }

    public MailRules Rules { get; }

    public SnoozeMessages Snooze { get; }

    public MessageHeaders Headers { get; }

    public ManageFolders Folders { get; }

    public Unsubscriber Unsubscriber { get; }

    public SqliteUnsubscribeQueueStore UnsubscribeQueue { get; }

    public UnsubscribeWorker UnsubscribeWorker { get; }

    public RecordingUnsubscriber OneClick { get; } = new();

    public OutboxProcessor OutboxProcessor { get; }

    public SendMessage Send { get; }

    public OutboxActions OutboxActions { get; }

    public AttachmentDownloads Downloads { get; }

    public WatchInbox Watch { get; }

    /// <summary>Tells whether the device is being kept awake.</summary>
    public TestAwake Awake { get; } = new();

    /// <summary>Remote images "downloaded" by the tests: nothing goes to the network.</summary>
    internal TestImageFetcher Images { get; }

    public MessageImages MessageImages { get; }

    public SearchMessages Search { get; }

    public TestNotifier Notifier { get; }

    public TestNetwork Network { get; }

    public ManageAccounts ManageAccounts { get; }

    public MailQueries Queries { get; }

    public SqliteMailStore MailStore { get; }

    /// <summary>Undo delay of moves and deletes: none by default, so that actions apply at once (undo tests set one).</summary>
    public TimeSpan UndoWindow { get; set; } = TimeSpan.Zero;

    /// <summary>System web view offered to the shell (editor, reader); none by default in headless tests.</summary>
    public HtmlEditorSupport WebView { get; set; } = HtmlEditorSupport.Unavailable;

    /// <summary>The welcome screen opens at start while no account exists.</summary>
    public bool ShowsWelcome { get; set; }

    public static string ScreenshotDirectory
    {
        get
        {
            var directory = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "artifacts", "screenshots");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    public void Dispose()
    {
        foreach (var shell in _shells)
        {
            shell.Dispose();
        }

        SmimeKeys.Dispose();

        // Let background UI work started by the test finish before removing its database.
        for (var i = 0; i < 20; i++)
        {
            Pump();
            Thread.Sleep(5);
        }

        // A phone test says so itself: the next one starts on a computer.
        Desktop.Services.DeviceTraits.IsPhone = false;
        Desktop.Views.DialogFit.FillsScreen = false;

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public AddAccountViewModel CreateAddAccount()
    {
        var test = new TestAccountConnection(Probe, NullLogger<TestAccountConnection>.Instance);
        var discover = new DiscoverAccountSettings(Lookup, Probe, NullLogger<DiscoverAccountSettings>.Instance);
        return new AddAccountViewModel(discover, test, new AddAccount(test, Accounts, Vault, Time, NullLogger<AddAccount>.Instance), SignIn, Localizer);
    }

    /// <summary>The new version of Shirmail the shell and the settings show (none: no Updates group).</summary>
    public UpdateViewModel? Updates { get; set; }

    /// <summary>What assistants did, as the settings show it.</summary>
    public Shirmail.Mcp.AssistantActivity AssistantActivity => _assistantActivity ??= new(Time);

    private Shirmail.Mcp.AssistantActivity? _assistantActivity;

    /// <summary>The program an assistant starts, as the settings show it.</summary>
    public const string AssistantProgram = @"C:\Program Files\Shirmail\Shirmail.exe";

    public SettingsViewModel CreateSettings() =>
        new(Session, Localizer, Appearance, Store, NullLogger<SettingsViewModel>.Instance)
        {
            Updates = Updates,
            Storage = new DeviceStorage(Accounts, MailStore, NullLogger<DeviceStorage>.Instance),
            AccountTransfer = new AccountTransfer(Accounts, Vault, Time, NullLogger<AccountTransfer>.Instance),
            AssistantActivity = AssistantActivity,
            AssistantProgram = AssistantProgram,
            LanguageCatalog = LanguageCatalog,
            Permissions = Permissions,
        };

    /// <summary>The user's languages folder of this test (created on demand).</summary>
    public string UserLanguages => Path.Combine(_directory, "languages");

    /// <summary>The languages shipped with Shirmail, then those of <see cref="UserLanguages"/>.</summary>
    public LanguageCatalog LanguageCatalog => new([TestLanguages.ShippedDirectory, UserLanguages], NullLogger<LanguageCatalog>.Instance);

    // Shells made by the test: released before the database goes, so that their background work stops first.
    private readonly List<ShellViewModel> _shells = [];

    public ShellViewModel CreateShell()
    {
        var shell = NewShell();
        _shells.Add(shell);
        return shell;
    }

    private ShellViewModel NewShell() =>
        new(new ShellServices(new AccountQueries(Accounts), Queries, Sync, Watch, Actions, Search, ManageAccounts, SignIn, Downloads, MessageImages, Composer, Send, OutboxActions, OutboxProcessor, Files, Notifier, Network, Session, Localizer, Time, CreateAddAccount, CreateSettings) { Recipients = new RecipientSuggestions(MailStore, Accounts, Time, Contacts, ContactNames), Contacts = Contacts, ContactNames = ContactNames, Permissions = Permissions, UndoWindow = UndoWindow, HtmlEditor = WebView, Templates = Templates, Senders = Senders, Cleanup = Cleanup, Unsubscriber = Unsubscriber, UnsubscribeWorker = UnsubscribeWorker, Rules = Rules, Snooze = Snooze, Headers = Headers, Folders = Folders, Connection = Connection, Pictures = Pictures, Calendar = CalendarWithServer(), ShowsWelcome = ShowsWelcome, Updates = Updates, PreferencesStore = Store, SmimeKeys = SmimeKeys, SmimeProtector = Smime, SmimeReader = Smime, Pace = Pace, Access = Access });

    /// <summary>Registers the test account (settings in SQLite, password in the fake vault).</summary>
    public Task<Account> AddAccountAsync() => AddAccountAsync("Hélène", "helene@example.org");

    public async Task<Account> AddAccountAsync(string displayName, string emailAddress)
    {
        var account = Account.Create(
            new ManualAccountSettings(
                displayName,
                emailAddress,
                emailAddress[..emailAddress.IndexOf('@', StringComparison.Ordinal)],
                new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
                new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
            Now);
        await Accounts.AddAsync(account, CancellationToken.None);
        await Vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.Password), "test-only", CancellationToken.None);
        return account;
    }

    public MainWindow ShowMainWindow(ShellViewModel? shell = null, int width = ReferenceWidth, int height = ReferenceHeight)
    {
        var window = new MainWindow { DataContext = shell ?? CreateShell(), Width = width, Height = height };
        window.Show();
        Pump();
        return window;
    }

    /// <summary>Runs an async UI operation to completion on the headless dispatcher.</summary>
    public static void Run(Func<Task> operation)
    {
        var task = operation();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
            {
                // Waiting for it on this thread, which it may need, would never end.
                throw new TimeoutException("The operation did not end within 30 s.");
            }

            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
        Pump();
    }

    /// <summary>Actions reach the server in the background: waits until the changes of every account were sent.</summary>
    public void WaitForServer()
    {
        foreach (var account in Run(() => Accounts.ListAsync(CancellationToken.None)))
        {
            Run(() => Actions.WhenSentAsync(account.Id));
        }
    }

    /// <summary>Runs an async UI operation returning a value.</summary>
    public static T Run<T>(Func<Task<T>> operation)
    {
        var result = default(T)!;
        Run(async () => { result = await operation(); });
        return result;
    }

    public static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>
    /// Lets running animations end (colour transitions last 120 ms) before pixels are checked: a fast
    /// machine otherwise captures a row half-way between two colours.
    /// </summary>
    public static void Settle(int milliseconds = 300)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline)
        {
            Pump();
            Thread.Sleep(10);
        }
    }

    /// <summary>Waits until <paramref name="condition"/> holds, pumping the dispatcher.</summary>
    public static void WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for: {what}");
            }

            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Pump();
    }

    /// <summary>Renders the window and saves it as artifacts/screenshots/{name}.png.</summary>
    public static WriteableBitmap Capture(Window window, string name)
    {
        Settle(200);
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame was rendered.");
#pragma warning disable CS0618 // PNG is the default encoder; the options overload adds nothing here.
        frame.Save(Path.Combine(ScreenshotDirectory, name + ".png"));
#pragma warning restore CS0618
        return frame;
    }

    public static Color PixelAt(WriteableBitmap bitmap, int x, int y)
    {
        using var buffer = bitmap.Lock();
        var pixel = new byte[4];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address + (y * buffer.RowBytes) + (x * 4), pixel, 0, 4);
        // Skia frames are BGRA unless reported otherwise (opaque window background).
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Color.FromArgb(pixel[3], pixel[0], pixel[1], pixel[2])
            : Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    /// <summary>
    /// Colour of the frame at a point given as a fraction of <paramref name="control"/>'s bounds,
    /// so checks follow the layout instead of fixed coordinates.
    /// </summary>
    public static Color PixelIn(WriteableBitmap frame, Window window, Control control, double fx, double fy)
    {
        var point = control.TranslatePoint(new Avalonia.Point(control.Bounds.Width * fx, control.Bounds.Height * fy), window)
                    ?? throw new InvalidOperationException($"'{control.Name}' is not in the window.");
        return PixelAt(frame, (int)point.X, (int)point.Y);
    }

    public static double ResourceSize(string key) =>
        Avalonia.Application.Current!.TryGetResource(key, null, out var value) && value is double size
            ? size
            : throw new InvalidOperationException($"Size resource '{key}' not found.");

    /// <summary>The middle stop of a gradient token (where a narrow bar painted with it is sampled).</summary>
    public static Color GradientMiddle(string key) =>
        Avalonia.Application.Current!.TryGetResource(key, Avalonia.Application.Current.ActualThemeVariant, out var value) && value is ILinearGradientBrush brush
            ? brush.GradientStops[brush.GradientStops.Count / 2].Color
            : throw new InvalidOperationException($"Gradient resource '{key}' not found.");

    public static Color ResourceColor(string key)
    {
        var app = Avalonia.Application.Current!;
        if (app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is ISolidColorBrush brush)
        {
            return brush.Color;
        }

        throw new InvalidOperationException($"Brush resource '{key}' not found.");
    }

    public static void AssertColorNear(Color expected, Color actual, int tolerance = 6, string? where = null)
    {
        var delta = Math.Max(Math.Abs(expected.R - actual.R), Math.Max(Math.Abs(expected.G - actual.G), Math.Abs(expected.B - actual.B)));
        Assert.True(delta <= tolerance, $"{where}: expected {expected} but found {actual} (delta {delta}).");
    }

    public static T Find<T>(Control root, string name)
        where T : Control =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? root.GetVisualDescendantsOfType<T>().FirstOrDefault(c => c.Name == name)
        ?? (root is Views.MainWindow main ? main.ChildWindows.Select(w => FindIn<T>(w, name)).FirstOrDefault(c => c is not null) : null)
        ?? throw new InvalidOperationException($"Control '{name}' not found.");

    /// <summary>The settings window when it is open (on a computer the settings have their own), else the window given.</summary>
    public static Window SettingsWindowOr(Window window) =>
        window is Views.MainWindow main && main.ChildWindows.OfType<Views.SettingsWindow>().FirstOrDefault() is { } settings ? settings : window;

    /// <summary>A control of a window opened from the main one (the settings, a message, an editor).</summary>
    private static T? FindIn<T>(Control root, string name)
        where T : Control =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? root.GetVisualDescendantsOfType<T>().FirstOrDefault(c => c.Name == name);
}

internal static class TreeExtensions
{
    public static IEnumerable<Avalonia.LogicalTree.ILogical> GetLogicalDescendants(this Avalonia.LogicalTree.ILogical root)
    {
        foreach (var child in root.LogicalChildren)
        {
            yield return child;
            foreach (var descendant in child.GetLogicalDescendants())
            {
                yield return descendant;
            }
        }
    }

    public static IEnumerable<T> GetVisualDescendantsOfType<T>(this Avalonia.Visual root)
    {
        foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualChildren(root))
        {
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in child.GetVisualDescendantsOfType<T>())
            {
                yield return descendant;
            }
        }
    }
}

internal sealed class ScriptedProbe(ProbeOutcome imap, ProbeOutcome smtp, ServerCertificateInfo? certificate = null) : IMailServerProbe
{
    public TaskCompletionSource? Gate { get; init; }

    public string? LastIncomingPin { get; private set; }

    public async Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken)
    {
        LastIncomingPin = endpoint.PinnedCertificateSha256;
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        // A pinned certificate makes a self-signed server acceptable.
        if (imap == ProbeOutcome.CertificateRejected && endpoint.PinnedCertificateSha256 == certificate?.Sha256Fingerprint)
        {
            return ProbeResult.Success;
        }

        return new ProbeResult(imap, imap == ProbeOutcome.CertificateRejected ? certificate : null);
    }

    public async Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken)
    {
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        return new ProbeResult(smtp, smtp == ProbeOutcome.CertificateRejected ? certificate : null);
    }
}

/// <summary>Settings published for every domain, scripted by each test; nothing goes to the network.</summary>
internal sealed class ScriptedLookup : IMailSettingsLookup
{
    public MailServerConfig? DomainConfig { get; set; } = new(
        [new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect)],
        [new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)]);

    public MailServerConfig? DatabaseConfig { get; set; }

    public string? MailExchanger { get; set; }

    public TaskCompletionSource? Gate { get; set; }

    public async Task<MailServerConfig?> FromDomainAsync(string domain, string emailAddress, CancellationToken cancellationToken)
    {
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        return DomainConfig;
    }

    public Task<MailServerConfig?> FromProviderDatabaseAsync(string domain, string emailAddress, CancellationToken cancellationToken) => Task.FromResult(DatabaseConfig);

    public Task<MailServerConfig?> FromServiceRecordsAsync(string domain, CancellationToken cancellationToken) => Task.FromResult<MailServerConfig?>(null);

    public Task<string?> MailExchangerAsync(string domain, CancellationToken cancellationToken) => Task.FromResult(MailExchanger);
}

internal sealed class TestNotifier : IDesktopNotifier
{
    public List<(string Title, string Body)> Shown { get; } = [];

    /// <summary>What pressing the last notification does (null: nothing).</summary>
    public Action? LastClicked { get; private set; }

    /// <summary>What the last notification names, where it names something (null: nothing).</summary>
    public string? LastRoute { get; private set; }

    /// <summary>The account with settings of its own the last notification is about (null: one that shares them).</summary>
    public NotificationSource? LastSource { get; private set; }

    /// <summary>The accounts the system keeps as sources of their own (null: never told).</summary>
    public IReadOnlyCollection<AccountId>? KeptSources { get; private set; }

    /// <summary>The pages of the system asked for, null for the one of all accounts.</summary>
    public List<NotificationSource?> OpenedSystemSettings { get; } = [];

    /// <summary>Whether the page of the system opens when asked for.</summary>
    public bool SystemSettingsOpen { get; set; } = true;

    public bool HasSystemSettings { get; set; } = true;

    public void Show(string title, string body, Action? clicked = null) => Show(title, body, null, null, clicked);

    public void Show(string title, string body, string route, Action? clicked) => Show(title, body, null, route, clicked);

    public void Show(string title, string body, NotificationSource? source, string? route, Action? clicked)
    {
        Shown.Add((title, body));
        LastClicked = clicked;
        LastRoute = route;
        LastSource = source;
    }

    public bool OpenSystemSettings(NotificationSource? source)
    {
        OpenedSystemSettings.Add(source);
        return SystemSettingsOpen;
    }

    public void KeepSources(IReadOnlyCollection<AccountId> accounts) => KeptSources = accounts;
}

/// <summary>Counts what keeps the device awake.</summary>
internal sealed class TestAwake : IDeviceAwake
{
    private int _held;

    public int Held => Volatile.Read(ref _held);

    public IDisposable Hold(TimeSpan atMost)
    {
        Interlocked.Increment(ref _held);
        return new Holding(this);
    }

    private sealed class Holding(TestAwake awake) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                Interlocked.Decrement(ref awake._held);
            }
        }
    }
}

internal sealed class TestNetwork : INetworkMonitor
{
    public event EventHandler? NetworkAvailable;

    public void RaiseAvailable() => NetworkAvailable?.Invoke(this, EventArgs.Empty);
}

internal sealed class TestSmtp : ISmtpSender
{
    public List<(string From, IReadOnlyList<string> Recipients, byte[] Mime)> Sent { get; } = [];

    public SendOutcome Next { get; set; } = new(SendStatus.Sent);

    public Task<SendOutcome> SendAsync(Account account, MailCredentials credentials, string envelopeFrom, IReadOnlyList<string> recipients, byte[] mime, CancellationToken cancellationToken)
    {
        if (Next.Status == SendStatus.Sent)
        {
            Sent.Add((envelopeFrom, recipients, mime));
        }

        return Task.FromResult(Next);
    }
}

internal sealed class TestFileDialogs : IFileDialogs
{
    public List<PickedFile> ToPick { get; } = [];

    public MemoryStream? Saved { get; private set; }

    public string? SavedName { get; private set; }

    public Task<IReadOnlyList<PickedFile>> PickFilesAsync(string title, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PickedFile>>([.. ToPick]);

    public Dictionary<string, MemoryStream> FolderFiles { get; } = [];

    /// <summary>Saving refuses with this exception (a read-only folder, a full disk), when set.</summary>
    public Exception? SaveFails { get; set; }

    public Task<Func<string, Task<Stream?>>?> PickFolderAsync(string title, CancellationToken cancellationToken) =>
        Task.FromResult<Func<string, Task<Stream?>>?>(name =>
        {
            if (SaveFails is { } failure)
            {
                throw failure;
            }

            var stream = new KeepOpenStream();
            FolderFiles[name] = stream;
            return Task.FromResult<Stream?>(stream);
        });

    public Task<Stream?> SaveFileAsync(string title, string suggestedName, CancellationToken cancellationToken)
    {
        if (SaveFails is { } failure)
        {
            throw failure;
        }

        SavedName = suggestedName;
        Saved = new KeepOpenStream();
        return Task.FromResult<Stream?>(Saved);
    }

    /// <summary>Files created in Downloads or for a preview, by path (not on disk).</summary>
    public Dictionary<string, MemoryStream> Created { get; } = [];

    public List<string> Launched { get; } = [];

    public List<string> DeletedPreviews { get; } = [];

    /// <summary>No application can open the file.</summary>
    public bool LaunchFails { get; set; }

    public Task<CreatedFile?> CreateInDownloadsAsync(string fileName, CancellationToken cancellationToken) => Create(Path.Combine("Downloads", fileName));

    public Task<CreatedFile?> CreatePreviewFileAsync(string fileName, CancellationToken cancellationToken) =>
        Create(Path.Combine(Path.GetTempPath(), "ShirmailTestPreview", fileName));

    public void DeletePreviewFile(string path) => DeletedPreviews.Add(path);

    /// <summary>Files whose writing failed, removed by the app.</summary>
    public List<string> DeletedIncomplete { get; } = [];

    public void DeleteIncompleteFile(CreatedFile file)
    {
        DeletedIncomplete.Add(file.Path);
        Created.Remove(file.Path);
    }

    public Task<bool> LaunchFileAsync(string path, CancellationToken cancellationToken)
    {
        Launched.Add(path);
        return Task.FromResult(!LaunchFails);
    }

    private Task<CreatedFile?> Create(string path)
    {
        var stream = new KeepOpenStream();
        Created[path] = stream;
        return Task.FromResult<CreatedFile?>(new CreatedFile(path, stream));
    }

    private sealed class KeepOpenStream : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            // Keep the content readable by the test after the app disposes the stream.
        }
    }
}

internal sealed class MemoryPreferencesStore : IPreferencesStore
{
    public UserPreferences? Saved { get; private set; }

    public int SaveCount { get; private set; }

    public Task<UserPreferences> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved ?? new UserPreferences());

    public Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken)
    {
        Saved = preferences;
        SaveCount++;
        return Task.CompletedTask;
    }
}

/// <summary>Remote images for the tests: answers from memory and records every requested address.</summary>
internal sealed class TestImageFetcher : Shirmail.Infrastructure.Mail.IRemoteImageFetcher
{
    /// <summary>A 1×1 PNG.</summary>
    public const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public System.Collections.Concurrent.ConcurrentQueue<Uri> Requested { get; } = new();

    /// <summary>Every download fails (server down, not an image…).</summary>
    public bool Broken { get; set; }

    public Task<string?> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        Requested.Enqueue(address);
        return Task.FromResult<string?>(Broken ? null : Png);
    }
}

/// <summary>One-click unsubscribe requests, recorded instead of sent.</summary>
internal sealed class RecordingUnsubscriber : IOneClickUnsubscriber
{
    private readonly List<Uri> _requests = [];

    /// <summary>Requests sent so far (the background queue sends them from another thread).</summary>
    public IReadOnlyList<Uri> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The list refuses every request (the queue tries again, then gives up).</summary>
    public bool Refuse { get; set; }

    /// <summary>When set, requests wait for it: the queue is then busy, as with a slow server.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public async Task<bool> PostAsync(Uri url, CancellationToken cancellationToken)
    {
        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        lock (_requests)
        {
            _requests.Add(url);
        }

        return !Refuse;
    }
}

/// <summary>Account pictures kept in memory.</summary>
internal sealed class TestPictureStore : IAccountPictureStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, StoredPicture> _items = new();

    public IReadOnlyDictionary<string, StoredPicture> Items => _items;

    public Task<StoredPicture?> ReadAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(_items.TryGetValue(key, out var stored) ? stored : null);

    public Task WriteAsync(string key, byte[] image, CancellationToken cancellationToken)
    {
        _items[key] = new StoredPicture(image, DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        _items.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>Pictures "on the network": none unless a test sets them.</summary>
internal sealed class TestPictureSource : IAccountPictureSource
{
    public byte[]? DomainIcon { get; set; }

    public byte[]? ProviderPhoto { get; set; }

    public byte[]? Gravatar { get; set; }

    public Task<byte[]?> FetchDomainIconAsync(string domain, CancellationToken cancellationToken) => Task.FromResult(DomainIcon);

    public Task<byte[]?> FetchProviderPhotoAsync(OAuthProvider provider, string accessToken, CancellationToken cancellationToken) => Task.FromResult(ProviderPhoto);

    public Task<byte[]?> FetchGravatarAsync(string emailAddress, CancellationToken cancellationToken) => Task.FromResult(Gravatar);
}
