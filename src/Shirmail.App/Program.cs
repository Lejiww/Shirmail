// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Storage;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Mail.Discovery;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Platform.Logging;
using Shirmail.Infrastructure.Platform.OAuth;
using Shirmail.Infrastructure.Platform.Secrets;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.App;

/// <summary>Composition root: the only place that knows every layer.</summary>
internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var paths = AppDataPaths.ForCurrentUser();

        // Taken before anything opens the logs, the credential store or the database: a second launch
        // touches none of them. It shows the running Shirmail instead, unless the system made it at sign-in.
        var background = args.Contains(StartupRegistration.BackgroundArgument, StringComparer.OrdinalIgnoreCase);
        using var instance = SingleInstance.Acquire(paths.Root, activateRunning: !background);
        if (instance is null)
        {
            return 0;
        }

        using var services = ConfigureServices(paths);

        // Compiles the HTML parser and sanitizer while the window opens (first message shown at once).
        _ = MailContentWarmUp.RunAsync();
        var startup = CreateStartup(services) with { Activation = instance, StartsInBackground = background };
        StartupTimeline.Mark("preferences and languages loaded");
        return BuildAvaloniaApp(() => new ShirmailApp(startup)).StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Used by the Avalonia previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(() => new ShirmailApp());

    internal static AppBuilder BuildAvaloniaApp(Func<ShirmailApp> factory) =>
        AppBuilder.Configure(factory)
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .AfterSetup(_ => CaptionCursor.Install())
            .LogToTrace();

    internal static ServiceProvider ConfigureServices(AppDataPaths paths)
    {
        var services = new ServiceCollection();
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
        services.AddSingleton(SecretVaultFactory.CreateForCurrentPlatform());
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
        services.AddSingleton<ISmtpSender, MailKitSmtpSender>();
        services.AddSingleton(new MailConnectionOptions());
        services.AddSingleton<IMailServerProbe, MailKitServerProbe>();
        services.AddSingleton<IImapSessionFactory, MailKitImapSessionFactory>();
        services.AddSingleton<IRemoteImages, RemoteImageLoader>();
        services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        services.AddSingleton<IOAuthClient>(sp => new OAuthHttpClient(
            OAuthClientRegistrations.Load(Path.Combine(AppContext.BaseDirectory, "oauth")),
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<OAuthHttpClient>>()));
        services.AddSingleton<IAccountPictureStore>(sp => new FileAccountPictureStore(sp.GetRequiredService<AppDataPaths>().PicturesDirectory));
        services.AddSingleton<IAccountPictureSource, HttpAccountPictureSource>();
        services.AddSingleton(sp => new CalDavServer(
            new HttpClient(CalDavServer.CreateHandler()) { Timeout = TimeSpan.FromSeconds(60) },
            MailSettingsLookup.CreateResolver(),
            sp.GetRequiredService<ILogger<CalDavServer>>()));
        services.AddSingleton(sp => new GraphCalendarServer(
            new HttpClient { Timeout = TimeSpan.FromSeconds(60) },
            sp.GetRequiredService<ICalendarCodec>(),
            sp.GetRequiredService<ILogger<GraphCalendarServer>>()));
        services.AddSingleton<ICalendarServer, CalendarServerRouter>();
        services.AddSingleton<IMailRuleStore, SqliteMailRuleStore>();
        services.AddSingleton<IOneClickUnsubscriber, HttpOneClickUnsubscriber>();
        services.AddSingleton<IUnsubscribeQueueStore, SqliteUnsubscribeQueueStore>();

        // Application use cases
        services.AddSingleton<IMailSettingsLookup>(sp => new MailSettingsLookup(
            sp.GetRequiredService<HttpClient>(),
            MailSettingsLookup.CreateResolver(),
            sp.GetRequiredService<ILogger<MailSettingsLookup>>()));
        services.AddTransient<DiscoverAccountSettings>();
        services.AddTransient<TestAccountConnection>();
        services.AddTransient<AddAccount>();
        services.AddTransient<ManageAccounts>();
        services.AddTransient<EditAccountConnection>();
        services.AddSingleton<AccountPictures>();
        services.AddSingleton<AccountCredentials>();
        services.AddTransient<OAuthSignIn>();
        services.AddSingleton<AccountQueries>();
        services.AddSingleton<MailAccess>();
        services.AddSingleton<MailQueries>();
        services.AddSingleton<AccountLocks>();
        services.AddSingleton<OperationProcessor>();
        services.AddSingleton<SynchronizeAccount>();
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
        services.AddSingleton(sp => new RecipientSuggestions(sp.GetRequiredService<IMailStore>(), sp.GetRequiredService<IAccountRepository>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ContactBook>()));

        // Presentation
        services.AddSingleton(sp => new LanguageCatalog(
            [Path.Combine(AppContext.BaseDirectory, "languages"), paths.LanguagesDirectory],
            sp.GetRequiredService<ILogger<LanguageCatalog>>()));
        services.AddSingleton<AppearanceService>();
        services.AddSingleton<IFileDialogs, AvaloniaFileDialogs>();
        services.AddSingleton(Shirmail.Infrastructure.Platform.Notifications.DesktopNotifierFactory.CreateForCurrentPlatform());
        services.AddSingleton<INetworkMonitor, SystemNetworkMonitor>();
        services.AddSingleton(StartupRegistration.CreateForCurrentPlatform());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>
    /// The formatted editor runs in the system web view. It is offered when the editor page
    /// ships with the application and the platform backend registers; a runtime failure later falls
    /// back to plain text for that message. SHIRMAIL_PLAIN_EDITOR=1 forces plain text.
    /// </summary>
    private static HtmlEditorSupport CreateHtmlEditorSupport(AppDataPaths paths, ILogger logger)
    {
        var page = Path.Combine(AppContext.BaseDirectory, "editor", "editor.html");
        if (Environment.GetEnvironmentVariable("SHIRMAIL_PLAIN_EDITOR") == "1" || !File.Exists(page)
            || !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
        {
            return HtmlEditorSupport.Unavailable;
        }

        try
        {
            NativeWebView.Core.NativeWebViewRuntime.EnsureCurrentPlatformRegistered();
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or DllNotFoundException or TypeLoadException or System.Reflection.TargetInvocationException)
        {
            LogEditorUnavailable(logger, ex.GetType().Name);
            return HtmlEditorSupport.Unavailable;
        }

        // Received messages too; SHIRMAIL_HTML_RENDERER=1 keeps the built-in renderer.
        var reader = Path.Combine(AppContext.BaseDirectory, "reader", "reader.html");
        var useReader = File.Exists(reader) && Environment.GetEnvironmentVariable("SHIRMAIL_HTML_RENDERER") != "1";
        return new HtmlEditorSupport(true, page, Path.Combine(paths.Root, "WebView"), useReader ? reader : null);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Formatted editor unavailable: web view platform not registered ({ExceptionType})")]
    private static partial void LogEditorUnavailable(ILogger logger, string exceptionType);

    private static DesktopStartup CreateStartup(IServiceProvider services)
    {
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
            Templates = services.GetRequiredService<MessageTemplates>(),
            Calendar = new CalendarServices(services.GetRequiredService<CalendarQueries>(), services.GetRequiredService<ManageEvents>(), services.GetRequiredService<CalendarSetup>()) { Reminders = services.GetRequiredService<EventReminders>(), Meetings = services.GetRequiredService<MeetingInvitations>(), Sync = services.GetRequiredService<CalendarSync>(), Recipients = services.GetRequiredService<RecipientSuggestions>(), Files = services.GetRequiredService<CalendarFiles>() },
            Senders = services.GetRequiredService<SenderLists>(),
            Cleanup = services.GetRequiredService<MailboxCleanup>(),
            Rules = services.GetRequiredService<MailRules>(),
            Snooze = services.GetRequiredService<SnoozeMessages>(),
            SyncAndSort = services.GetRequiredService<SynchronizeAndSort>(),
            Headers = services.GetRequiredService<MessageHeaders>(),
            Folders = services.GetRequiredService<ManageFolders>(),
            Connection = services.GetRequiredService<EditAccountConnection>(),
            Pictures = services.GetRequiredService<AccountPictures>(),
            Unsubscriber = services.GetRequiredService<Unsubscriber>(),
            UnsubscribeWorker = services.GetRequiredService<UnsubscribeWorker>(),
            HtmlEditor = CreateHtmlEditorSupport(services.GetRequiredService<AppDataPaths>(), services.GetRequiredService<ILoggerFactory>().CreateLogger("Shirmail.App.HtmlEditor")),
        };
        return new DesktopStartup(localizer, session, appearance, () => new ShellViewModel(shellServices), services.GetRequiredService<IDesktopNotifier>() as ISystemTray);
    }
}
