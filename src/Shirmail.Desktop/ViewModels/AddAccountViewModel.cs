// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

public enum ConnectionTestState
{
    Idle,
    Testing,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// A certificate the server presented and Shirmail refused. The user may decide to trust exactly
/// this certificate after reading its details; nothing is trusted implicitly.
/// </summary>
public sealed partial class CertificatePromptViewModel : ObservableObject
{
    public CertificatePromptViewModel(ServerRole role, ServerCertificateInfo certificate, Localizer localizer)
    {
        Role = role;
        Certificate = certificate;
        Title = localizer[role == ServerRole.Incoming ? "account.cert.title.incoming" : "account.cert.title.outgoing"];
        Details = localizer.Format(
            "account.cert.details",
            ("subject", certificate.Subject),
            ("issuer", certificate.Issuer),
            ("from", certificate.NotBefore.ToString("d", localizer.Culture)),
            ("to", certificate.NotAfter.ToString("d", localizer.Culture)));
        Fingerprint = string.Join(':', Enumerable.Range(0, certificate.Sha256Fingerprint.Length / 2).Select(i => certificate.Sha256Fingerprint.Substring(i * 2, 2)));
    }

    public ServerRole Role { get; }

    public ServerCertificateInfo Certificate { get; }

    public string Title { get; }

    public string Details { get; }

    public string Fingerprint { get; }

    [ObservableProperty]
    public partial bool IsTrusted { get; set; }
}

/// <summary>
/// Add-account dialog. The user types an address (and a password unless the address belongs to
/// Google or Microsoft); Shirmail finds and tests the servers, shows "Configuration found" in green,
/// and keeps the technical settings behind a gear button, opened by itself when nothing is found.
/// </summary>
public sealed partial class AddAccountViewModel : ObservableObject, IDisposable, IOverlayPage
{
    void IOverlayPage.RequestClose() => Close();

    private readonly DiscoverAccountSettings _discover;
    private readonly TestAccountConnection _testConnection;
    private readonly AddAccount _addAccount;
    private readonly OAuthSignIn _oauth;
    private readonly Localizer _localizer;
    private ConnectionTestReport? _lastReport;
    private AddAccountStatus? _lastStatus;
    private AccountDiscoveryResult? _discovery;
    private DiscoveryStep? _step;
    private bool _discoveryCancelled;
    private bool _applyingDiscovery;
    private OAuthProvider _signInProvider;
    private OAuthSignInResult? _signInResult;
    private bool _signInCancelled;

    public AddAccountViewModel(
        DiscoverAccountSettings discover,
        TestAccountConnection testConnection,
        AddAccount addAccount,
        OAuthSignIn oauth,
        Localizer localizer)
    {
        _discover = discover;
        _testConnection = testConnection;
        _addAccount = addAccount;
        _oauth = oauth;
        _localizer = localizer;
        SecurityOptions = ServerSettingsForm.SecurityOptions(localizer);
        IncomingSecurity = SecurityOptions[0];
        OutgoingSecurity = SecurityOptions[0];
        IncomingPort = DefaultPort(ServerRole.Incoming, TransportSecurity.SslOnConnect);
        OutgoingPort = DefaultPort(ServerRole.Outgoing, TransportSecurity.SslOnConnect);
        _localizer.PropertyChanged += OnLocalizerChanged;
    }

    public event EventHandler? CloseRequested;

    public event EventHandler<Account>? AccountAdded;

    /// <summary>Google's app password page, to open in the browser.</summary>
    public event EventHandler<Uri>? OpenWebRequested;

    /// <summary>The user chose an app password instead of the browser sign-in: the password field takes the focus.</summary>
    public event EventHandler? AppPasswordRequested;

    /// <summary>Where a Google user creates an app password (2-Step Verification required).</summary>
    public static readonly Uri GoogleAppPasswordPage = new("https://myaccount.google.com/apppasswords");

    public IReadOnlyList<OptionItem<TransportSecurity>> SecurityOptions { get; }

    /// <summary>The technical settings (user name, servers, ports, security) are shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryText), nameof(ShowsSettingsButton))]
    public partial bool IsSettingsVisible { get; set; }

    /// <summary>A search finished for the current address: the primary button now adds the account.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryText))]
    public partial bool HasDiscovered { get; set; }

    /// <summary>The settings shown were found and both servers accepted them: the green panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSettingsButton))]
    public partial bool IsVerified { get; set; }

    [ObservableProperty]
    public partial string FoundIncomingText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FoundOutgoingText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FoundSourceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DiscoveryText { get; set; } = string.Empty;

    /// <summary>
    /// The address belongs to Google or Microsoft: no password, sign-in in the browser. A Google
    /// address with <see cref="UsesAppPassword"/> takes a password like any other account.
    /// </summary>
    public OAuthProvider? AddressProvider => MailDomains.ProviderOfDomain(MailDomains.DomainOf(EmailAddress)) is { } provider
        && !(UsesAppPassword && provider == OAuthProvider.Google) ? provider : null;

    /// <summary>
    /// A Google account (gmail.com, or a domain found hosted by Google): the user may sign in with
    /// a Google app password instead of the browser.
    /// </summary>
    public bool OffersAppPassword =>
        MailDomains.ProviderOfDomain(MailDomains.DomainOf(EmailAddress)) == OAuthProvider.Google
        || _discovery?.Provider == OAuthProvider.Google;

    /// <summary>Sign in to Google with an app password rather than in the browser.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddressProvider), nameof(IsOAuthAddress), nameof(IsPasswordNeeded), nameof(PrimaryText), nameof(ShowsSettingsButton), nameof(PasswordRejectedText))]
    public partial bool UsesAppPassword { get; set; }

    /// <summary>Under the password field once refused: an app password is meant for Google.</summary>
    public string PasswordRejectedText => _localizer[UsesAppPassword ? "account.appPassword.rejected" : "account.field.password.rejected"];

    public bool IsOAuthAddress => AddressProvider is not null;

    public bool IsPasswordNeeded => !IsOAuthAddress;

    /// <summary>The footer gear: hidden while the green panel shows its own.</summary>
    public bool ShowsSettingsButton => !IsVerified && !IsOAuthAddress;

    public string PrimaryText => AddressProvider is { } provider ? _localizer[$"oauth.signIn.{provider}"]
        : HasDiscovered || IsSettingsVisible ? _localizer["account.save"]
        : _localizer["account.continue"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsSigningIn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsDiscovering { get; set; }

    [ObservableProperty]
    public partial string SignInText { get; set; } = string.Empty;

    public ObservableCollection<CertificatePromptViewModel> CertificatePrompts { get; } = [];

    public bool HasCertificatePrompts => CertificatePrompts.Count > 0;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddressProvider), nameof(IsOAuthAddress), nameof(IsPasswordNeeded), nameof(PrimaryText), nameof(ShowsSettingsButton), nameof(OffersAppPassword))]
    public partial string EmailAddress { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsPasswordVisible { get; set; }

    [ObservableProperty]
    public partial string IncomingHost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal? IncomingPort { get; set; }

    [ObservableProperty]
    public partial OptionItem<TransportSecurity> IncomingSecurity { get; set; }

    [ObservableProperty]
    public partial string OutgoingHost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal? OutgoingPort { get; set; }

    [ObservableProperty]
    public partial OptionItem<TransportSecurity> OutgoingSecurity { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTesting), nameof(HasStatus), nameof(IsBusy))]
    public partial ConnectionTestState State { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string IncomingResultText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OutgoingResultText { get; set; } = string.Empty;

    public ObservableCollection<string> ValidationMessages { get; } = [];

    /// <summary>The last test reached a server that refused the password: the field is marked until it changes.</summary>
    [ObservableProperty]
    public partial bool IsPasswordRejected { get; set; }

    public bool IsTesting => State == ConnectionTestState.Testing;

    public bool IsBusy => IsTesting || IsSigningIn || IsDiscovering;

    /// <summary>The neutral result panel; the green panel replaces it once verified.</summary>
    public bool HasStatus => State != ConnectionTestState.Idle && !IsVerified;

    public void Dispose()
    {
        _localizer.PropertyChanged -= OnLocalizerChanged;
        foreach (var option in SecurityOptions)
        {
            option.Dispose();
        }
    }

    internal static decimal DefaultPort(ServerRole role, TransportSecurity security) => ServerSettingsForm.DefaultPort(role, security);

    internal ManualAccountSettings BuildSettings() => new(
        DisplayName,
        EmailAddress,
        string.IsNullOrWhiteSpace(UserName) ? EmailAddress.Trim() : UserName,
        new ServerEndpoint(IncomingHost, ServerSettingsForm.ToPort(IncomingPort), IncomingSecurity.Value, TrustedPin(ServerRole.Incoming)),
        new ServerEndpoint(OutgoingHost, ServerSettingsForm.ToPort(OutgoingPort), OutgoingSecurity.Value, TrustedPin(ServerRole.Outgoing)));

    /// <summary>
    /// The main button: sign in for a Google or Microsoft address, search the settings for any
    /// other address, then add the account once the settings are known.
    /// </summary>
    [RelayCommand]
    private async Task ContinueAsync()
    {
        if (AddressProvider is { } provider)
        {
            await SignInAsync(provider).ConfigureAwait(true);
        }
        else if (!HasDiscovered && !IsSettingsVisible)
        {
            await DiscoverCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        else
        {
            await SaveCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task DiscoverAsync(CancellationToken cancellationToken)
    {
        ClearResults();
        _discovery = null;
        _discoveryCancelled = false;
        _step = null;
        IsDiscovering = true;
        RefreshDiscoveryText();

        // The search is for this address and this way of signing in: once either changes, its result is dropped.
        var (address, appPassword) = (EmailAddress, UsesAppPassword);
        AccountDiscoveryResult? result = null;
        try
        {
            var progress = new Progress<DiscoveryStep>(step =>
            {
                if (IsDiscovering)
                {
                    _step = step;
                    RefreshDiscoveryText();
                }
            });
            result = await _discover.ExecuteAsync(address, Password, DisplayName, appPassword, progress, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _discoveryCancelled = IsDiscoveryFor(address, appPassword);
        }
        finally
        {
            IsDiscovering = false;
        }

        if (!IsDiscoveryFor(address, appPassword))
        {
            RefreshDiscoveryText();
            return;
        }

        _discovery = result;
        OnPropertyChanged(nameof(OffersAppPassword));
        RefreshDiscoveryText();
        if (result is null)
        {
            return;
        }

        switch (result.Status)
        {
            case DiscoveryStatus.Invalid:
                _lastReport = result.Report;
                State = ConnectionTestState.Failed;
                break;
            case DiscoveryStatus.UseOAuth:
                await SignInAsync(result.Provider!.Value).ConfigureAwait(true);
                return;
            default:
                Apply(result);
                break;
        }

        UpdateCertificatePrompts();
        RefreshTexts();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task TestConnectionAsync(CancellationToken cancellationToken)
    {
        await RunAsync(async ct =>
        {
            _lastReport = await _testConnection.ExecuteAsync(BuildSettings(), Password, ct);
            _lastStatus = null;
            return _lastReport.Succeeded;
        }, cancellationToken);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        Account? added = null;
        await RunAsync(async ct =>
        {
            var result = await _addAccount.ExecuteAsync(BuildSettings(), Password, ct);
            _lastReport = result.Report;
            _lastStatus = result.Status;
            added = result.Account;
            return result.Status == AddAccountStatus.Added;
        }, cancellationToken);

        if (added is not null)
        {
            Password = string.Empty;
            AccountAdded?.Invoke(this, added);
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SignInWithProviderAsync(OAuthProvider provider, CancellationToken cancellationToken)
    {
        _signInProvider = provider;
        _signInResult = null;
        _signInCancelled = false;
        IsSigningIn = true;
        RefreshSignInText();
        try
        {
            _signInResult = await _oauth.AddAsync(provider, OAuthTexts.BrowserPage(_localizer), cancellationToken, string.IsNullOrWhiteSpace(EmailAddress) ? null : EmailAddress.Trim()).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _signInCancelled = true;
        }
        finally
        {
            IsSigningIn = false;
        }

        RefreshSignInText();
        if (_signInResult is { Status: OAuthSignInStatus.Added, Account: { } added })
        {
            AccountAdded?.Invoke(this, added);
        }
    }

    [RelayCommand]
    private void ToggleSettings() => IsSettingsVisible = !IsSettingsVisible;

    [RelayCommand]
    private void CancelRunning()
    {
        if (DiscoverCommand.IsRunning)
        {
            DiscoverCommand.Cancel();
        }

        if (TestConnectionCommand.IsRunning)
        {
            TestConnectionCommand.Cancel();
        }

        if (SaveCommand.IsRunning)
        {
            SaveCommand.Cancel();
        }

        if (SignInWithProviderCommand.IsRunning)
        {
            SignInWithProviderCommand.Cancel();
        }
    }

    [RelayCommand]
    private void Close()
    {
        CancelRunning();
        Password = string.Empty;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private Task SignInAsync(OAuthProvider provider) => SignInWithProviderCommand.ExecuteAsync(provider);

    private void Apply(AccountDiscoveryResult result)
    {
        _lastReport = result.Report;
        _lastStatus = null;
        if (result.Settings is { } settings)
        {
            _applyingDiscovery = true;
            try
            {
                UserName = string.Equals(settings.UserName, settings.EmailAddress, StringComparison.OrdinalIgnoreCase) ? string.Empty : settings.UserName;
                IncomingHost = settings.Incoming.Host;
                IncomingSecurity = SecurityOptions.First(o => o.Value == settings.Incoming.Security);
                IncomingPort = settings.Incoming.Port;
                OutgoingHost = settings.Outgoing.Host;
                OutgoingSecurity = SecurityOptions.First(o => o.Value == settings.Outgoing.Security);
                OutgoingPort = settings.Outgoing.Port;
            }
            finally
            {
                _applyingDiscovery = false;
            }
        }

        HasDiscovered = true;
        IsVerified = result.Status == DiscoveryStatus.Verified;
        State = IsVerified ? ConnectionTestState.Succeeded : ConnectionTestState.Failed;

        // Nothing usable, or a failure the user can only fix in the settings: open them.
        var onlyPasswordRefused = result.Report is { } report
            && (report.Incoming is null || report.Incoming.Outcome is ProbeOutcome.Success or ProbeOutcome.AuthenticationFailed)
            && (report.Outgoing is null || report.Outgoing.Outcome is ProbeOutcome.Success or ProbeOutcome.AuthenticationFailed);
        if (result.Status == DiscoveryStatus.NotFound || (result.Status == DiscoveryStatus.NeedsAttention && !onlyPasswordRefused))
        {
            IsSettingsVisible = true;
        }
    }

    private void ClearResults()
    {
        IsVerified = false;
        _lastReport = null;
        _lastStatus = null;
        State = ConnectionTestState.Idle;
        RefreshTexts();
    }

    private void RefreshSignInText()
    {
        SignInText =
            IsSigningIn ? OAuthTexts.Waiting(_signInProvider, _localizer)
            : _signInCancelled ? _localizer["oauth.cancelled"]
            : _signInResult is { } result ? OAuthTexts.Describe(result, _signInProvider, _localizer)
            : string.Empty;
        OnPropertyChanged(nameof(ShowsAppPasswordFallback));
        OnPropertyChanged(nameof(AppPasswordFallbackText));
        OnPropertyChanged(nameof(ShowsMicrosoftApprovalHint));
    }

    /// <summary>
    /// While the Microsoft sign-in waits: a work or school account may need its administrator's approval of the
    /// application first (unverified publisher), which Microsoft asks for in the browser.
    /// </summary>
    public bool ShowsMicrosoftApprovalHint => _signInProvider == OAuthProvider.Microsoft && IsSigningIn;

    /// <summary>
    /// The Google sign-in is under way, was cancelled or was refused (Google caps the number of users of an
    /// unverified app, and shows its refusal in the browser without coming back): an app password is offered.
    /// </summary>
    public bool ShowsAppPasswordFallback =>
        _signInProvider == OAuthProvider.Google && !UsesAppPassword
        && (IsSigningIn || _signInCancelled || _signInResult is { Status: OAuthSignInStatus.AuthorizationFailed });

    public string AppPasswordFallbackText => _localizer[IsSigningIn ? "account.appPassword.fallback.waiting" : "account.appPassword.fallback.failed"];

    /// <summary>Stops the Google sign-in in the browser and asks for an app password instead.</summary>
    [RelayCommand]
    private async Task UseAppPasswordInsteadAsync()
    {
        if (SignInWithProviderCommand.IsRunning)
        {
            SignInWithProviderCommand.Cancel();
            if (SignInWithProviderCommand.ExecutionTask is { } running)
            {
                try
                {
                    await running.ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        UsesAppPassword = true;
        AppPasswordRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshDiscoveryText() => DiscoveryText =
        IsDiscovering ? _localizer[$"account.discover.{_step ?? DiscoveryStep.DomainSettings}"]
        : _discoveryCancelled ? _localizer["account.discover.cancelled"]
        : string.Empty;

    private async Task RunAsync(Func<CancellationToken, Task<bool>> operation, CancellationToken cancellationToken)
    {
        // From now on the result shown is this test's, not the search's.
        _discovery = null;
        IsVerified = false;
        State = ConnectionTestState.Testing;
        _lastReport = null;
        _lastStatus = null;
        RefreshTexts();
        try
        {
            State = await operation(cancellationToken) ? ConnectionTestState.Succeeded : ConnectionTestState.Failed;
        }
        catch (OperationCanceledException)
        {
            State = ConnectionTestState.Cancelled;
        }

        UpdateCertificatePrompts();
        RefreshTexts();
    }

    private bool IsDiscoveryFor(string address, bool appPassword) =>
        string.Equals(EmailAddress, address, StringComparison.Ordinal) && UsesAppPassword == appPassword;

    partial void OnEmailAddressChanged(string value)
    {
        // Another address: the previous search, finished or running, no longer applies.
        StopDiscovery();
        HasDiscovered = false;
        _discovery = null;
        ClearResults();
    }

    partial void OnUsesAppPasswordChanged(bool value)
    {
        // Another way to sign in: the previous search and sign-in no longer apply.
        StopDiscovery();
        HasDiscovered = false;
        _signInResult = null;
        _signInCancelled = false;
        RefreshSignInText();
        ClearResults();
    }

    private void StopDiscovery()
    {
        if (DiscoverCommand.IsRunning)
        {
            DiscoverCommand.Cancel();
        }
    }

    /// <summary>Opens Google's page where the user creates an app password.</summary>
    [RelayCommand]
    private void OpenAppPasswordPage() => OpenWebRequested?.Invoke(this, GoogleAppPasswordPage);

    partial void OnPasswordChanged(string value)
    {
        IsPasswordRejected = false;
        ForgetVerification();
    }

    partial void OnUserNameChanged(string value) => ForgetVerification();

    partial void OnIncomingPortChanged(decimal? value) => ForgetVerification();

    partial void OnOutgoingPortChanged(decimal? value) => ForgetVerification();

    partial void OnIsVerifiedChanged(bool value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnIncomingSecurityChanged(OptionItem<TransportSecurity> oldValue, OptionItem<TransportSecurity> newValue)
    {
        if (!_applyingDiscovery)
        {
            IncomingPort = ServerSettingsForm.SwapDefaultPort(ServerRole.Incoming, oldValue, newValue, IncomingPort);
        }

        ForgetVerification();
    }

    partial void OnOutgoingSecurityChanged(OptionItem<TransportSecurity> oldValue, OptionItem<TransportSecurity> newValue)
    {
        if (!_applyingDiscovery)
        {
            OutgoingPort = ServerSettingsForm.SwapDefaultPort(ServerRole.Outgoing, oldValue, newValue, OutgoingPort);
        }

        ForgetVerification();
    }

    partial void OnIncomingHostChanged(string value)
    {
        ForgetPrompt(ServerRole.Incoming);
        ForgetVerification();
    }

    partial void OnOutgoingHostChanged(string value)
    {
        ForgetPrompt(ServerRole.Outgoing);
        ForgetVerification();
    }

    /// <summary>A setting changed after the green result: it must be tested again.</summary>
    private void ForgetVerification()
    {
        if (_applyingDiscovery || !IsVerified)
        {
            return;
        }

        IsVerified = false;
        State = ConnectionTestState.Idle;
        RefreshTexts();
    }


    private string? TrustedPin(ServerRole role) =>
        CertificatePrompts.FirstOrDefault(p => p.Role == role && p.IsTrusted)?.Certificate.Sha256Fingerprint;

    private void ForgetPrompt(ServerRole role)
    {
        var prompt = CertificatePrompts.FirstOrDefault(p => p.Role == role);
        if (prompt is not null)
        {
            CertificatePrompts.Remove(prompt);
            OnPropertyChanged(nameof(HasCertificatePrompts));
        }
    }

    private void UpdateCertificatePrompts()
    {
        if (_lastReport is null)
        {
            return;
        }

        Sync(ServerRole.Incoming, _lastReport.Incoming);
        Sync(ServerRole.Outgoing, _lastReport.Outgoing);
        OnPropertyChanged(nameof(HasCertificatePrompts));

        void Sync(ServerRole role, ProbeResult? result)
        {
            var existing = CertificatePrompts.FirstOrDefault(p => p.Role == role);
            if (result?.RejectedCertificate is { Sha256Fingerprint.Length: > 0 } certificate)
            {
                if (existing?.Certificate.Sha256Fingerprint != certificate.Sha256Fingerprint)
                {
                    if (existing is not null)
                    {
                        CertificatePrompts.Remove(existing);
                    }

                    CertificatePrompts.Add(new CertificatePromptViewModel(role, certificate, _localizer));
                }
            }
            else if (existing is not null && result is not null && result.Outcome != ProbeOutcome.CertificateRejected && !existing.IsTrusted)
            {
                CertificatePrompts.Remove(existing);
            }
        }
    }

    private string Server(ServerEndpoint endpoint) => _localizer.Format(
        "account.discover.server",
        ("host", endpoint.Host),
        ("port", endpoint.Port.ToString(_localizer.Culture)),
        ("security", _localizer[$"account.security.{endpoint.Security}"]));

    private void RefreshFoundTexts()
    {
        if (!IsVerified || _discovery?.Settings is not { } settings)
        {
            FoundIncomingText = string.Empty;
            FoundOutgoingText = string.Empty;
            FoundSourceText = string.Empty;
            return;
        }

        FoundIncomingText = Server(settings.Incoming);
        FoundOutgoingText = Server(settings.Outgoing);
        FoundSourceText = _discovery.Source is { } source
            ? _localizer.Format($"account.discover.source.{source}", ("domain", MailDomains.DomainOf(settings.EmailAddress) ?? string.Empty))
            : string.Empty;
    }

    private void RefreshTexts()
    {
        RefreshFoundTexts();
        IsPasswordRejected = State == ConnectionTestState.Failed && _lastReport is { } tested
            && (tested.Incoming?.Outcome == ProbeOutcome.AuthenticationFailed || tested.Outgoing?.Outcome == ProbeOutcome.AuthenticationFailed);
        ValidationMessages.Clear();
        IncomingResultText = string.Empty;
        OutgoingResultText = string.Empty;
        switch (State)
        {
            case ConnectionTestState.Cancelled:
                StatusText = _localizer["account.test.cancelled"];
                return;
            case ConnectionTestState.Testing:
                StatusText = _localizer["account.test.running"];
                return;
            case ConnectionTestState.Idle:
                StatusText = string.Empty;
                return;
        }

        if (_lastStatus == AddAccountStatus.SecretVaultUnavailable)
        {
            StatusText = _localizer["account.vault.unavailable"];
            return;
        }

        if (_lastStatus is null && _discovery is { Status: DiscoveryStatus.NotFound })
        {
            StatusText = _localizer.Format("account.discover.notFound", ("domain", MailDomains.DomainOf(EmailAddress) ?? string.Empty));
            return;
        }

        if (_lastReport is null)
        {
            return;
        }

        foreach (var message in ServerSettingsForm.ValidationTexts(_lastReport, _localizer))
        {
            ValidationMessages.Add(message);
        }

        (IncomingResultText, OutgoingResultText) = ServerSettingsForm.ResultTexts(_lastReport, _localizer);

        StatusText = _lastStatus == AddAccountStatus.Added ? _localizer["account.saved"]
            : _lastStatus is null && _discovery is { Status: DiscoveryStatus.NeedsAttention } ? _localizer["account.discover.attention"]
            : !_lastReport.IsValid ? string.Empty
            : _localizer[_lastReport.Succeeded ? "account.test.success" : "account.test.failed"];
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshTexts();
        RefreshSignInText();
        RefreshDiscoveryText();
        OnPropertyChanged(nameof(PrimaryText));
        OnPropertyChanged(nameof(PasswordRejectedText));
    }
}
