// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Smime;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A personal certificate of the account, with what it is used for.</summary>
public sealed partial class SmimeIdentityRow(SmimeIdentity identity, string summary, string details, string roles, string trust, bool trustWarning) : ObservableObject
{
    public SmimeIdentity Identity { get; } = identity;

    public string Summary { get; } = summary;

    public string Details { get; } = details;

    public string Roles { get; } = roles;

    public string Trust { get; } = trust;

    public bool HasTrustWarning { get; } = trustWarning;

    public bool CanSign => Identity.Certificate.CanSign && !Identity.SignsNewMessages;

    public bool CanReceive => Identity.Certificate.CanEncrypt && !Identity.ReceivesEncryptedMessages;

    public bool CanRetire => !Identity.IsRetired;
}

/// <summary>A correspondent's certificate, or an authority trusted in Shirmail.</summary>
public sealed record SmimeCertificateRow(string Title, string Details, string Trust, bool HasTrustWarning, string Key);

/// <summary>
/// The S/MIME section of an account: its personal certificates (import with a preview, roles, renewal, retirement and
/// deletion), whether new messages start signed or encrypted, and the certificates kept for correspondents and the
/// authorities trusted in Shirmail (shared by every account).
/// </summary>
public sealed partial class SmimeSettingsViewModel : ObservableObject
{
    private readonly ISmimeKeyStore _keys;
    private readonly IShellFeedback _feedback;
    private readonly IFileDialogs? _files;
    private readonly Localizer _localizer;
    private byte[]? _pendingFile;
    private bool _loading;

    public SmimeSettingsViewModel(Account account, ISmimeKeyStore keys, IShellFeedback feedback, IFileDialogs? files, Localizer localizer)
    {
        Account = account;
        _keys = keys;
        _feedback = feedback;
        _files = files;
        _localizer = localizer;
    }

    public Account Account { get; set; }

    public ObservableCollection<SmimeIdentityRow> Identities { get; } = [];

    public ObservableCollection<SmimeCertificateRow> Recipients { get; } = [];

    public ObservableCollection<SmimeCertificateRow> Authorities { get; } = [];

    public bool HasIdentities => Identities.Count > 0;

    public bool HasRecipients => Recipients.Count > 0;

    public bool HasAuthorities => Authorities.Count > 0;

    [ObservableProperty]
    public partial bool SignByDefault { get; set; }

    [ObservableProperty]
    public partial bool EncryptByDefault { get; set; }

    /// <summary>A .p12/.pfx file chosen and waiting for its password and the user's validation.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImporting))]
    public partial string? PendingFileName { get; private set; }

    public bool IsImporting => PendingFileName is not null;

    /// <summary>The password of the file being imported: used once to read it, then cleared; never saved.</summary>
    [ObservableProperty]
    public partial string ImportPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial string PreviewText { get; private set; } = string.Empty;

    public bool HasPreview => PreviewText.Length > 0;

    /// <summary>What deserves attention before importing (another address, no trusted authority…).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewWarning))]
    public partial string PreviewWarning { get; private set; } = string.Empty;

    public bool HasPreviewWarning => PreviewWarning.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmImportCommand))]
    public partial bool CanConfirmImport { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; private set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    /// <summary>How many personal certificates the account has (0 when they cannot be read).</summary>
    public async Task<int> CountIdentitiesAsync()
    {
        try
        {
            return (await _keys.ListIdentitiesAsync(Account.Id, CancellationToken.None)).Count;
        }
        catch (SmimeKeysUnavailableException)
        {
            return 0;
        }
    }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        _loading = true;
        try
        {
            ErrorText = string.Empty;
            var defaults = await _keys.GetDefaultsAsync(Account.Id, cancellationToken);
            SignByDefault = defaults.Sign;
            EncryptByDefault = defaults.Encrypt;
            Identities.Clear();
            foreach (var identity in (await _keys.ListIdentitiesAsync(Account.Id, cancellationToken)).OrderByDescending(i => i.AddedAt))
            {
                Identities.Add(Row(identity));
            }

            Recipients.Clear();
            foreach (var recipient in (await _keys.ListRecipientsAsync(cancellationToken)).OrderBy(r => r.Address, StringComparer.Ordinal))
            {
                Recipients.Add(new SmimeCertificateRow(
                    recipient.Address,
                    SmimeStatusViewModel.CertificateDetails(recipient.Certificate, null, _localizer),
                    TrustText(recipient.Trust),
                    !recipient.Trust.IsTrusted,
                    recipient.Address));
            }

            Authorities.Clear();
            foreach (var authority in await _keys.ListAuthoritiesAsync(cancellationToken))
            {
                Authorities.Add(new SmimeCertificateRow(authority.Subject, SmimeStatusViewModel.CertificateDetails(authority, null, _localizer), string.Empty, false, authority.Sha256));
            }
        }
        catch (SmimeKeysUnavailableException)
        {
            ErrorText = _localizer["smime.settings.keysLocked"];
        }
        finally
        {
            _loading = false;
            OnPropertyChanged(nameof(HasIdentities));
            OnPropertyChanged(nameof(HasRecipients));
            OnPropertyChanged(nameof(HasAuthorities));
        }
    }

    private SmimeIdentityRow Row(SmimeIdentity identity)
    {
        var roles = new List<string>();
        if (identity.SignsNewMessages)
        {
            roles.Add(_localizer["smime.settings.role.signs"]);
        }

        if (identity.ReceivesEncryptedMessages)
        {
            roles.Add(_localizer["smime.settings.role.receives"]);
        }

        if (identity.IsRetired)
        {
            roles.Add(_localizer["smime.settings.role.retired"]);
        }

        return new SmimeIdentityRow(
            identity,
            identity.Certificate.Addresses.FirstOrDefault() ?? identity.Certificate.Subject,
            SmimeStatusViewModel.CertificateDetails(identity.Certificate, null, _localizer) + "\n" + Usages(identity.Certificate),
            string.Join(" · ", roles),
            TrustText(identity.Trust),
            !identity.Trust.IsTrusted);
    }

    private string Usages(SmimeCertificate certificate) =>
        _localizer.Format("smime.details.usages", ("value", string.Join(", ", new[]
        {
            certificate.CanSign ? _localizer["smime.usage.sign"] : null,
            certificate.CanEncrypt ? _localizer["smime.usage.encrypt"] : null,
        }.Where(u => u is not null))));

    private string TrustText(SmimeTrustReport trust)
    {
        var text = trust.IsTrusted ? _localizer["smime.settings.trusted"] : _localizer[$"smime.trust.{trust.Trust}"];
        return trust.IsTrusted && !trust.RevocationChecked ? text + " " + _localizer["smime.settings.revocationUnchecked"] : text;
    }

    partial void OnSignByDefaultChanged(bool value) => SaveDefaults();

    partial void OnEncryptByDefaultChanged(bool value) => SaveDefaults();

    private void SaveDefaults()
    {
        if (!_loading)
        {
            UiTasks.Observe(_keys.SetDefaultsAsync(Account.Id, new SmimeDefaults(SignByDefault, EncryptByDefault), CancellationToken.None));
        }
    }

    // ---- Personal certificate: choose, check with the password, then import -------------------

    [RelayCommand]
    private async Task ChooseIdentityFileAsync()
    {
        if (_files is null || (await _files.PickFilesAsync(_localizer["smime.settings.import.pick"], CancellationToken.None)).FirstOrDefault() is not { } file)
        {
            return;
        }

        CancelImport();
        _pendingFile = file.Content;
        PendingFileName = file.Name;
    }

    /// <summary>Reads the chosen file with the password: what it holds is shown, nothing is saved yet.</summary>
    [RelayCommand]
    private async Task CheckIdentityFileAsync()
    {
        if (_pendingFile is not { } file)
        {
            return;
        }

        var preview = await _keys.InspectAsync(file, ImportPassword, CancellationToken.None);
        CanConfirmImport = false;
        PreviewWarning = string.Empty;
        if (!preview.IsValid || preview.Kind != SmimeFileKind.PersonalIdentity || preview.Certificate is not { } certificate)
        {
            PreviewText = string.Empty;
            ErrorText = _localizer[$"smime.file.{(preview.Error == SmimeFileError.None ? SmimeFileError.NoPrivateKey : preview.Error)}"];
            return;
        }

        ErrorText = string.Empty;
        PreviewText = SmimeStatusViewModel.CertificateDetails(certificate, null, _localizer) + "\n" + Usages(certificate) + "\n" + TrustText(preview.Trust!);
        var warnings = new List<string>();
        if (!certificate.Covers(Account.EmailAddress))
        {
            warnings.Add(_localizer.Format("smime.settings.import.otherAddress", ("address", Account.EmailAddress)));
        }

        if (!preview.Trust!.IsTrusted)
        {
            warnings.Add(_localizer["smime.settings.import.untrusted"]);
        }

        PreviewWarning = string.Join("\n", warnings);
        CanConfirmImport = true;
    }

    [RelayCommand(CanExecute = nameof(CanConfirmImport))]
    private async Task ConfirmImportAsync()
    {
        if (_pendingFile is not { } file)
        {
            return;
        }

        try
        {
            var identity = await _keys.AddIdentityAsync(Account.Id, file, ImportPassword, CancellationToken.None);
            _feedback.Notify(_localizer.Format("smime.settings.import.done", ("address", identity.Certificate.Addresses.FirstOrDefault() ?? identity.Certificate.Subject)));
            CancelImport();
            await LoadAsync(CancellationToken.None);
        }
        catch (SmimeImportException ex)
        {
            ErrorText = _localizer[$"smime.file.{ex.Error}"];
        }
        catch (SmimeKeysUnavailableException)
        {
            ErrorText = _localizer["smime.settings.keysLocked"];
        }
    }

    [RelayCommand]
    private void CancelImport()
    {
        if (_pendingFile is { } file)
        {
            Array.Clear(file);
        }

        _pendingFile = null;
        PendingFileName = null;
        ImportPassword = string.Empty;
        PreviewText = string.Empty;
        PreviewWarning = string.Empty;
        CanConfirmImport = false;
        ErrorText = string.Empty;
    }

    // ---- Roles, retirement, deletion ---------------------------------------------------------

    [RelayCommand]
    private Task UseForSigningAsync(SmimeIdentityRow? row) =>
        row is null ? Task.CompletedTask : SetRolesAsync(row.Identity.Certificate.Sha256, Current(i => i.ReceivesEncryptedMessages));

    [RelayCommand]
    private Task UseForEncryptionAsync(SmimeIdentityRow? row) =>
        row is null ? Task.CompletedTask : SetRolesAsync(Current(i => i.SignsNewMessages), row.Identity.Certificate.Sha256);

    /// <summary>No longer used for new messages; kept to read older encrypted messages.</summary>
    [RelayCommand]
    private Task RetireAsync(SmimeIdentityRow? row) =>
        row is null ? Task.CompletedTask : SetRolesAsync(
            Current(i => i.SignsNewMessages) is { } signing && signing != row.Identity.Certificate.Sha256 ? signing : null,
            Current(i => i.ReceivesEncryptedMessages) is { } receiving && receiving != row.Identity.Certificate.Sha256 ? receiving : null);

    private string? Current(Func<SmimeIdentity, bool> role) => Identities.FirstOrDefault(r => role(r.Identity))?.Identity.Certificate.Sha256;

    private async Task SetRolesAsync(string? signing, string? encryption)
    {
        await _keys.SetRolesAsync(Account.Id, signing, encryption, CancellationToken.None);
        await LoadAsync(CancellationToken.None);
    }

    /// <summary>Deletes a private key for good, after saying that the messages encrypted for it become unreadable here.</summary>
    [RelayCommand]
    private async Task DeleteIdentityAsync(SmimeIdentityRow? row)
    {
        if (row is null || !await _feedback.ConfirmAsync(
                _localizer["smime.settings.delete.title"],
                _localizer.Format("smime.settings.delete.message", ("fingerprint", SmimeStatusViewModel.Fingerprint(row.Identity.Certificate.Sha256))),
                _localizer["smime.settings.delete.confirm"],
                destructive: true))
        {
            return;
        }

        await _keys.DeleteIdentityAsync(Account.Id, row.Identity.Certificate.Sha256, CancellationToken.None);
        await LoadAsync(CancellationToken.None);
    }

    // ---- Correspondents, authorities, revocation lists ----------------------------------------

    [RelayCommand]
    private async Task AddRecipientAsync()
    {
        if (_files is null || (await _files.PickFilesAsync(_localizer["smime.settings.recipients.pick"], CancellationToken.None)).FirstOrDefault() is not { } file)
        {
            return;
        }

        var preview = await _keys.InspectAsync(file.Content, null, CancellationToken.None);
        if (!preview.IsValid || preview.Certificate is not { } certificate || certificate.Addresses.Count == 0)
        {
            ErrorText = _localizer[$"smime.file.{(preview.Error == SmimeFileError.None ? SmimeFileError.NoCertificate : preview.Error)}"];
            return;
        }

        var address = certificate.Addresses[0];
        var import = await _keys.AddRecipientAsync(address, certificate.Der, replace: false, CancellationToken.None);
        if (import.Status == SmimeRecipientImportStatus.NeedsConfirmation && import.Existing is { } existing)
        {
            if (!await _feedback.ConfirmAsync(
                    _localizer["smime.replace.title"],
                    _localizer.Format("smime.replace.message", ("address", address), ("old", SmimeStatusViewModel.Fingerprint(existing.Certificate.Sha256)), ("new", SmimeStatusViewModel.Fingerprint(certificate.Sha256))),
                    _localizer["smime.replace.confirm"],
                    destructive: true))
            {
                return;
            }

            import = await _keys.AddRecipientAsync(address, certificate.Der, replace: true, CancellationToken.None);
        }

        ErrorText = import.Status == SmimeRecipientImportStatus.NotUsable ? _localizer["smime.settings.recipients.notUsable"] : string.Empty;
        await LoadAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task RemoveRecipientAsync(SmimeCertificateRow? row)
    {
        if (row is null)
        {
            return;
        }

        await _keys.RemoveRecipientAsync(row.Key, CancellationToken.None);
        await LoadAsync(CancellationToken.None);
    }

    /// <summary>Trusts an authority in Shirmail only, after showing its fingerprint (never on its own).</summary>
    [RelayCommand]
    private async Task AddAuthorityAsync()
    {
        if (_files is null || (await _files.PickFilesAsync(_localizer["smime.settings.authorities.pick"], CancellationToken.None)).FirstOrDefault() is not { } file)
        {
            return;
        }

        var preview = await _keys.InspectAsync(file.Content, null, CancellationToken.None);
        if (!preview.IsValid || preview.Certificate is not { } certificate)
        {
            ErrorText = _localizer["smime.file.Unreadable"];
            return;
        }

        if (!await _feedback.ConfirmAsync(
                _localizer["smime.settings.authorities.title"],
                _localizer.Format("smime.settings.authorities.message", ("name", certificate.Subject), ("fingerprint", SmimeStatusViewModel.Fingerprint(certificate.Sha256))),
                _localizer["smime.settings.authorities.confirm"],
                destructive: false))
        {
            return;
        }

        ErrorText = await _keys.AddAuthorityAsync(file.Content, CancellationToken.None) ? string.Empty : _localizer["smime.settings.authorities.notAuthority"];
        await LoadAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task RemoveAuthorityAsync(SmimeCertificateRow? row)
    {
        if (row is null)
        {
            return;
        }

        await _keys.RemoveAuthorityAsync(row.Key, CancellationToken.None);
        await LoadAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task AddRevocationListAsync()
    {
        if (_files is null || (await _files.PickFilesAsync(_localizer["smime.settings.revocation.pick"], CancellationToken.None)).FirstOrDefault() is not { } file)
        {
            return;
        }

        if (await _keys.AddRevocationListAsync(file.Content, CancellationToken.None))
        {
            _feedback.Notify(_localizer["smime.settings.revocation.done"]);
            ErrorText = string.Empty;
            await LoadAsync(CancellationToken.None);
        }
        else
        {
            ErrorText = _localizer["smime.file.Unreadable"];
        }
    }
}
