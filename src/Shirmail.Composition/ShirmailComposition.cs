// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Application.Storage;
using Shirmail.Application.Updates;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Mail.Discovery;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Mail.Smime;
using Shirmail.Application.Smime;
using Shirmail.Infrastructure.Platform.Logging;
using Shirmail.Infrastructure.Platform.OAuth;
using Shirmail.Infrastructure.Platform.Secrets;
using Shirmail.Infrastructure.Platform.Updates;
using Shirmail.Infrastructure.Platform.Assistants;
using Shirmail.Mcp;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Composition;

/// <summary>Services and startup shared by every host of Shirmail (desktop, Android, iOS).</summary>
public static class ShirmailComposition
{
    /// <summary>
    /// Registers every platform-neutral service. The host adds its own adapters afterwards: <see cref="ISecretVault"/>,
    /// <see cref="IDesktopNotifier"/>, <see cref="INetworkMonitor"/>, <see cref="IStartupRegistration"/> and <see cref="IFileDialogs"/>;
    /// it may register its own <see cref="IOAuthClient"/> before this call.
    /// </summary>
    /// <param name="bundleDirectory">Folder of the files shipped with the application (languages, oauth).</param>
    public static IServiceCollection AddShirmailCore(this IServiceCollection services, AppDataPaths paths, string bundleDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(bundleDirectory);
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Information);
            logging.AddDebug();
            logging.AddProvider(new FileLoggerProvider(paths.LogsDirectory));
        });

        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);

        // Infrastructure
        services.AddSingleton<IPreferencesStore, JsonPreferencesStore>();
        services.AddSingleton<LocalDatabaseKey>();
        // The local database is encrypted with a key kept in the credential store.
        services.AddSingleton(sp => new SqliteDatabase(
            paths.DatabaseFile,
            sp.GetRequiredService<ILogger<SqliteDatabase>>(),
            sp.GetRequiredService<LocalDatabaseKey>().GetOrCreateAsync));
        services.AddSingleton<IAccountRepository, SqliteAccountRepository>();
        services.AddSingleton<SqliteMailStore>();
        services.AddSingleton<IMailStore>(sp => sp.GetRequiredService<SqliteMailStore>());
        services.AddSingleton<IMessageSearch, SqliteMessageSearch>();
        services.AddSingleton<IPendingOperationStore, SqlitePendingOperationStore>();
        services.AddSingleton<IDraftStore, SqliteDraftStore>();
        services.AddSingleton<ITemplateStore, SqliteTemplateStore>();
        // One calendar store, shared by its three interfaces.
        services.AddSingleton<SqliteCalendarStore>();
        services.AddSingleton<ICalendarStore>(sp => sp.GetRequiredService<SqliteCalendarStore>());
        services.AddSingleton<IReminderStateStore>(sp => sp.GetRequiredService<SqliteCalendarStore>());
        services.AddSingleton<ICalendarSyncStore>(sp => sp.GetRequiredService<SqliteCalendarStore>());
        services.AddSingleton<IRecurrenceExpander, IcalRecurrenceExpander>();
        services.AddSingleton<ICalendarCodec, IcalCalendarCodec>();
        services.AddSingleton<ISenderListStore, SqliteSenderListStore>();
        services.AddSingleton<IContactStore, SqliteContactStore>();
        services.AddSingleton<IOutboxStore, SqliteOutboxStore>();
        services.AddSingleton<IMimeComposer, MimeKitComposer>();
        services.AddSingleton(sp => new FileSmimeKeyStore(sp.GetRequiredService<AppDataPaths>().SmimeDirectory, sp.GetRequiredService<ISecretVault>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISmimeKeyStore>(sp => sp.GetRequiredService<FileSmimeKeyStore>());
        services.AddSingleton(sp => new MimeKitSmime(sp.GetRequiredService<FileSmimeKeyStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISmimeProtector>(sp => sp.GetRequiredService<MimeKitSmime>());
        services.AddSingleton<ISmimeReader>(sp => sp.GetRequiredService<MimeKitSmime>());
        services.AddSingleton<ISmtpSender, MailKitSmtpSender>();
        services.AddSingleton(new MailConnectionOptions());
        services.AddSingleton<IMailServerProbe, MailKitServerProbe>();
        services.AddSingleton<IImapSessionFactory, MailKitImapSessionFactory>();
        services.AddSingleton<IRemoteImages, RemoteImageLoader>();
        services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        // A platform whose resolver cannot find the name servers by itself (Android) registers its own first.
        services.TryAddSingleton(new DnsResolver());
        services.TryAddSingleton<IOAuthClient>(sp => new OAuthHttpClient(
            OAuthClientRegistrations.Load(Path.Combine(bundleDirectory, "oauth")),
            sp.GetRequiredService<HttpClient>(),
            sp.GetService<IBrowserLauncher>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<OAuthHttpClient>>()));
        services.AddSingleton<IAccountPictureStore>(sp => new FileAccountPictureStore(sp.GetRequiredService<AppDataPaths>().PicturesDirectory));
        services.AddSingleton<IAccountPictureSource, HttpAccountPictureSource>();
        services.AddSingleton(sp => new CalDavServer(
            new HttpClient(CalDavServer.CreateHandler()) { Timeout = TimeSpan.FromSeconds(60) },
            () => sp.GetRequiredService<DnsResolver>().Current,
            sp.GetRequiredService<ILogger<CalDavServer>>()));
        services.AddSingleton(sp => new GraphCalendarServer(
            new HttpClient { Timeout = TimeSpan.FromSeconds(60) },
            sp.GetRequiredService<ICalendarCodec>(),
            sp.GetRequiredService<ILogger<GraphCalendarServer>>()));
        services.AddSingleton<ICalendarServer, CalendarServerRouter>();
        services.AddSingleton<IMailRuleStore, SqliteMailRuleStore>();
        services.AddSingleton<IOneClickUnsubscriber, HttpOneClickUnsubscriber>();
        // A package is tens of megabytes: its download gets the time a slow line needs.
        services.AddSingleton<IReleaseFeed>(_ => new GitHubReleaseFeed(new HttpClient { Timeout = TimeSpan.FromMinutes(20) }));
        services.TryAddSingleton<IUpdateTarget>(sp => UpdateTargets.ForThisCopy(sp.GetRequiredService<AppDataPaths>()));
        services.AddSingleton(sp => new AppUpdates(sp.GetRequiredService<IReleaseFeed>(), sp.GetService<IUpdateTarget>(), sp.GetRequiredService<ILogger<AppUpdates>>()));
        services.AddSingleton<IUnsubscribeQueueStore, SqliteUnsubscribeQueueStore>();

        // Application use cases
        services.AddSingleton<IMailSettingsLookup>(sp => new MailSettingsLookup(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<DnsResolver>(),
            sp.GetRequiredService<ILogger<MailSettingsLookup>>()));
        services.AddTransient<DiscoverAccountSettings>();
        services.AddTransient<TestAccountConnection>();
        services.AddTransient<AddAccount>();
        services.AddTransient<ManageAccounts>();
        services.AddTransient<AccountTransfer>();
        services.AddTransient<EditAccountConnection>();
        services.AddSingleton<AccountPictures>();
        services.AddSingleton<AccountCredentials>();
        services.AddTransient<OAuthSignIn>();
        services.AddSingleton<AccountQueries>();
        // A phone says when nobody looks, and on which network; a computer never does.
        services.TryAddSingleton<MailPace>();
        services.AddSingleton<MailAccess>();
        services.AddSingleton<MailQueries>();
        services.AddSingleton<AccountLocks>();
        services.AddSingleton<OperationProcessor>();
        services.AddSingleton<SynchronizeAccount>();
        services.AddSingleton<InboxMarks>();
        // A device that falls asleep (a phone) registers how to keep it awake first.
        services.TryAddSingleton<IDeviceAwake>(AlwaysAwake.Instance);
        services.AddSingleton<WatchInbox>();
        services.AddSingleton<MessageActions>();
        services.AddSingleton<SearchMessages>();
        services.AddSingleton<AttachmentDownloads>();
        services.AddSingleton<MessageImages>();
        services.AddSingleton<Composer>();
        services.AddSingleton<MessageTemplates>();
        services.AddSingleton<CalendarQueries>();
        services.AddSingleton<ManageEvents>();
        services.AddSingleton<CalendarSetup>();
        services.AddSingleton<EventReminders>();
        services.AddSingleton<MeetingInvitations>();
        services.AddSingleton<CalendarFiles>();
        services.AddSingleton<CalendarSync>();
        services.AddSingleton<SenderLists>();
        services.AddSingleton<MailboxCleanup>();
        services.AddSingleton<DeviceStorage>();
        services.AddSingleton<IRuleScriptEngine, Shirmail.Infrastructure.Scripting.JintRuleScriptEngine>();
        services.AddSingleton<LocalizedQuoteTexts>();
        services.AddSingleton<IQuoteTexts>(sp => sp.GetRequiredService<LocalizedQuoteTexts>());
        services.AddSingleton<RuleMail>();
        services.AddSingleton<MailRules>();
        services.AddSingleton<SnoozeMessages>();
        services.AddSingleton<SynchronizeAndSort>();
        services.AddSingleton<MessageHeaders>();
        services.AddSingleton<ManageFolders>();
        services.AddSingleton<Unsubscriber>();
        services.AddSingleton<UnsubscribeWorker>();
        services.AddSingleton<OutboxProcessor>();
        services.AddSingleton<SendMessage>();
        services.AddSingleton<OutboxActions>();
        services.AddSingleton(sp => new ContactBook(sp.GetRequiredService<IContactStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new RecipientSuggestions(sp.GetRequiredService<IMailStore>(), sp.GetRequiredService<IAccountRepository>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ContactBook>(), sp.GetService<ContactNames>()));
        // A platform with contacts of its own (a phone) registers how to read them first.
        if (services.Any(d => d.ServiceType == typeof(IDeviceContacts)))
        {
            services.AddSingleton<ContactNames>();
        }

        // Presentation
        services.AddSingleton(sp => new LanguageCatalog(
            [Path.Combine(bundleDirectory, "languages"), paths.LanguagesDirectory],
            sp.GetRequiredService<ILogger<LanguageCatalog>>()));
        services.AddSingleton<AppearanceService>();
        return services;
    }

    /// <summary>
    /// The formatted editor runs in the system web view. It is offered when the editor page
    /// ships with the application and the platform backend registers; a runtime failure later falls

    /// <summary>Everything the interface needs at startup. Blocks once to read the preferences: call it before the UI thread runs.</summary>
    public static DesktopStartup CreateStartup(IServiceProvider services, HtmlEditorSupport htmlEditor)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(htmlEditor);
        UiTasks.Logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Shirmail.Desktop.UiTasks");
        StartupTimeline.Logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Shirmail.Startup");
        StartupTimeline.Mark("services ready");
        var store = services.GetRequiredService<IPreferencesStore>();
        // Startup runs before the UI thread exists; blocking once here is intentional.
        var preferences = store.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        var localizer = new Localizer(services.GetRequiredService<LanguageCatalog>().Discover(), preferences.Language);
        var session = new PreferencesSession(preferences with { Language = localizer.CurrentLanguage });
        services.GetRequiredService<LocalizedQuoteTexts>().Localizer = localizer;
        var appearance = services.GetRequiredService<AppearanceService>();
        var names = services.GetService<ContactNames>();
        if (names is not null)
        {
            // Read now, while the window is being made; dropped or read again as soon as the setting changes.
            names.IsWanted = session.Current.DeviceContactNames;
            session.Changed += (_, _) => names.IsWanted = session.Current.DeviceContactNames;
        }

        var pace = services.GetRequiredService<MailPace>();
        pace.ListensOnMobileData = session.Current.InstantMailOnMobileData;
        session.Changed += (_, _) => pace.ListensOnMobileData = session.Current.InstantMailOnMobileData;

        var updates = new UpdateViewModel(services.GetRequiredService<AppUpdates>(), session, localizer, UpdateViewModel.AppVersion(), services.GetRequiredService<TimeProvider>());

        var assistants = CreateAssistants(services, session, localizer);

        AddAccountViewModel CreateAddAccount() => new(
            services.GetRequiredService<DiscoverAccountSettings>(),
            services.GetRequiredService<TestAccountConnection>(),
            services.GetRequiredService<AddAccount>(),
            services.GetRequiredService<OAuthSignIn>(),
            localizer);
        SettingsViewModel CreateSettings() => new(
            session,
            localizer,
            appearance,
            store,
            services.GetRequiredService<ILogger<SettingsViewModel>>())
        {
            Startup = services.GetRequiredService<IStartupRegistration>(),
            Updates = updates,
            Storage = services.GetRequiredService<DeviceStorage>(),
            AccountTransfer = services.GetRequiredService<AccountTransfer>(),
            LanguageCatalog = services.GetRequiredService<LanguageCatalog>(),
            AssistantActivity = assistants.Activity,
            AssistantProgram = AssistantProgram(),
            Permissions = services.GetService<IDevicePermissions>(),
        };

        var shellServices = new ShellServices(
            services.GetRequiredService<AccountQueries>(),
            services.GetRequiredService<MailQueries>(),
            services.GetRequiredService<SynchronizeAccount>(),
            services.GetRequiredService<WatchInbox>(),
            services.GetRequiredService<MessageActions>(),
            services.GetRequiredService<SearchMessages>(),
            services.GetRequiredService<ManageAccounts>(),
            services.GetRequiredService<OAuthSignIn>(),
            services.GetRequiredService<AttachmentDownloads>(),
            services.GetRequiredService<MessageImages>(),
            services.GetRequiredService<Composer>(),
            services.GetRequiredService<SendMessage>(),
            services.GetRequiredService<OutboxActions>(),
            services.GetRequiredService<OutboxProcessor>(),
            services.GetRequiredService<IFileDialogs>(),
            services.GetRequiredService<IDesktopNotifier>(),
            services.GetRequiredService<INetworkMonitor>(),
            session,
            localizer,
            services.GetRequiredService<TimeProvider>(),
            CreateAddAccount,
            CreateSettings)
        {
            PreferencesStore = store,
            ShowsWelcome = true,
            Recipients = services.GetRequiredService<RecipientSuggestions>(),
            Contacts = services.GetRequiredService<ContactBook>(),
            ContactNames = names,
            Permissions = services.GetService<IDevicePermissions>(),
            Templates = services.GetRequiredService<MessageTemplates>(),
            Calendar = new CalendarServices(services.GetRequiredService<CalendarQueries>(), services.GetRequiredService<ManageEvents>(), services.GetRequiredService<CalendarSetup>()) { Reminders = services.GetRequiredService<EventReminders>(), Meetings = services.GetRequiredService<MeetingInvitations>(), Sync = services.GetRequiredService<CalendarSync>(), Recipients = services.GetRequiredService<RecipientSuggestions>(), Files = services.GetRequiredService<CalendarFiles>() },
            Senders = services.GetRequiredService<SenderLists>(),
            Cleanup = services.GetRequiredService<MailboxCleanup>(),
            Rules = services.GetRequiredService<MailRules>(),
            Snooze = services.GetRequiredService<SnoozeMessages>(),
            Awake = services.GetRequiredService<IDeviceAwake>(),
            Pace = pace,
            Access = services.GetRequiredService<MailAccess>(),
            SyncAndSort = services.GetRequiredService<SynchronizeAndSort>(),
            Headers = services.GetRequiredService<MessageHeaders>(),
            SmimeReader = services.GetRequiredService<ISmimeReader>(),
            SmimeKeys = services.GetRequiredService<ISmimeKeyStore>(),
            SmimeProtector = services.GetRequiredService<ISmimeProtector>(),
            Folders = services.GetRequiredService<ManageFolders>(),
            Connection = services.GetRequiredService<EditAccountConnection>(),
            Pictures = services.GetRequiredService<AccountPictures>(),
            Unsubscriber = services.GetRequiredService<Unsubscriber>(),
            UnsubscribeWorker = services.GetRequiredService<UnsubscribeWorker>(),
            HtmlEditor = htmlEditor,
            Updates = updates,
        };
        return new DesktopStartup(localizer, session, appearance, () =>
        {
            var shell = new ShellViewModel(shellServices);
            assistants.Gate.Shell = shell;
            return shell;
        }, services.GetRequiredService<IDesktopNotifier>() as ISystemTray);
    }

    /// <summary>
    /// The MCP server assistants reach Shirmail through: the tools over the same use cases as the windows, and the
    /// local pipe, listened to only while the user allows assistants (never on a phone).
    /// </summary>
    private static (AssistantGate Gate, AssistantActivity Activity) CreateAssistants(IServiceProvider services, PreferencesSession session, Localizer localizer)
    {
        var time = services.GetRequiredService<TimeProvider>();
        var gate = new AssistantGate(session, localizer);
        var activity = new AssistantActivity(time);
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
        {
            return (gate, activity);
        }

        var mailbox = new MailboxServices(
            services.GetRequiredService<AccountQueries>(),
            services.GetRequiredService<MailQueries>(),
            services.GetRequiredService<MessageActions>(),
            services.GetRequiredService<ManageFolders>(),
            services.GetRequiredService<SearchMessages>(),
            services.GetRequiredService<SynchronizeAccount>(),
            services.GetRequiredService<Composer>(),
            services.GetRequiredService<SendMessage>(),
            services.GetRequiredService<IQuoteTexts>(),
            services.GetRequiredService<SnoozeMessages>(),
            services.GetRequiredService<SenderLists>(),
            services.GetRequiredService<Unsubscriber>(),
            services.GetRequiredService<AttachmentDownloads>(),
            services.GetRequiredService<MailRules>(),
            services.GetService<IRuleScriptEngine>(),
            gate,
            gate,
            time);
        var mailTools = new MailboxTools(mailbox);
        var server = new McpServer(
            [.. mailTools.All(), .. new RuleTools(mailbox, mailTools).All()],
            gate,
            activity,
            UpdateViewModel.AppVersion().ToString(3),
            services.GetRequiredService<ILogger<McpServer>>());
        var host = new AssistantPipeHost(
            services.GetRequiredService<AppDataPaths>().Root,
            (pipe, cancellationToken) => server.RunAsync(pipe, pipe, cancellationToken),
            services.GetRequiredService<ILogger<AssistantPipeHost>>());
        void Apply() => UiTasks.Observe(host.SetListeningAsync(session.Current.AssistantsEnabled));
        session.Changed += (_, _) => Apply();
        Apply();
        return (gate, activity);
    }

    /// <summary>The command an assistant starts: the AppImage, the command of a system package, or this program.</summary>
    private static string AssistantProgram()
    {
        if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage)
        {
            return appImage;
        }

        var program = Environment.ProcessPath ?? string.Empty;
        return program.StartsWith("/opt/shirmail/", StringComparison.Ordinal) && File.Exists("/usr/bin/shirmail") ? "/usr/bin/shirmail" : program;
    }
}
