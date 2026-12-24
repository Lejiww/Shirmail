// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>State of an account after its last synchronization.</summary>
public enum AccountHealth
{
    Ok,
    Offline,
    Error,
    SignInRequired,
    PasswordRequired,
}

/// <summary>
/// An account in the navigation (its section: header, unread count, state, folders) and in the
/// account switcher of the header.
/// </summary>
public sealed partial class AccountItemViewModel : ObservableObject
{
    private readonly Localizer _localizer;
    private readonly FolderExpansion _expansion;

    public AccountItemViewModel(Account account, Localizer localizer, FolderExpansion? expansion = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        _expansion = expansion ?? new FolderExpansion();
        _expansion.Changed += OnExpansionChanged;
        Account = account;
        Initial = DisplayFormat.Initial(account.Label, localizer.Culture);
        AvatarBrushKey = DisplayFormat.AccountBrushKey(account);
    }

    public Account Account { get; }

    public string Label => Account.Label;

    public string Address => Account.EmailAddress;

    public string Initial { get; }

    public string AvatarBrushKey { get; }

    /// <summary>The picture in front of the name; null: the letter on the colour.</summary>
    [ObservableProperty]
    public partial Avalonia.Media.IImage? Picture { get; set; }

    /// <summary>The picture is the icon of the domain: shown whole on a light disc.</summary>
    [ObservableProperty]
    public partial bool PictureIsLogo { get; set; }

    /// <summary>Shows what <see cref="Application.Accounts.AccountPictures"/> resolved for the account.</summary>
    public void ShowPicture(Application.Accounts.AccountPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);

        // The same image again (each refresh of the accounts) is not decoded again; the one replaced is released.
        if (!SameImage(picture.Image, _pictureShown))
        {
            var previous = Picture;
            _pictureShown = picture.Image;
            Picture = PictureImages.Decode(picture.Image);
            (previous as IDisposable)?.Dispose();
        }

        PictureIsLogo = Picture is not null && picture.Shown == AccountPictureKind.DomainIcon;
    }

    private byte[]? _pictureShown;

    private static bool SameImage(byte[]? a, byte[]? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.AsSpan().SequenceEqual(b));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread), nameof(AccessibleName))]
    public partial string UnreadText { get; set; } = string.Empty;

    public bool HasUnread => UnreadText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial bool IsCurrent { get; set; }

    /// <summary>Name and address of the account, its unread count and whether it is the one shown.</summary>
    public string AccessibleName => DisplayText.List(_localizer, new[]
    {
        Label,
        Address,
        HasUnread ? _localizer.Format("account.accessible.unread", ("count", UnreadText)) : null,
        IsCurrent ? _localizer["account.accessible.current"] : null,
        HealthText,
    }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>What the last synchronization said about the account.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(IsOffline), nameof(HealthText), nameof(AccessibleName))]
    public partial AccountHealth Health { get; set; }

    public bool HasProblem => Health != AccountHealth.Ok;

    public bool IsOffline => Health == AccountHealth.Offline;

    public string HealthText => Health == AccountHealth.Ok ? string.Empty : _localizer[$"account.health.{Health}"];

    public static AccountHealth HealthOf(Application.Mail.SyncReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Status switch
        {
            Application.Mail.SyncStatus.Success or Application.Mail.SyncStatus.AccountNotFound => AccountHealth.Ok,
            Application.Mail.SyncStatus.MissingPassword => AccountHealth.PasswordRequired,
            Application.Mail.SyncStatus.ReauthorizationRequired => AccountHealth.SignInRequired,
            Application.Mail.SyncStatus.ServerError when report.ServerOutcome is ProbeOutcome.Unreachable or ProbeOutcome.Timeout => AccountHealth.Offline,
            _ => AccountHealth.Error,
        };
    }

    /// <summary>Special folders of the account, for its section of the navigation.</summary>
    public ObservableCollection<FolderItemViewModel> SystemFolders { get; } = [];

    /// <summary>The user's own folders, under "Folders (n)" in its section.</summary>
    public ObservableCollection<FolderItemViewModel> UserFolders { get; } = [];

    public bool HasUserFolders => UserFolders.Count > 0;

    public string UserFoldersTitle => _localizer.Format("nav.account.folders", ("count", UserFolders.Count));

    /// <summary>The section shows its folders (the account shown always does).</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool ShowUserFolders { get; set; }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ToggleUserFolders() => ShowUserFolders = !ShowUserFolders;

    // The folders last shown, and in which language: the same again changes nothing.
    private IReadOnlyList<Domain.Mail.MailFolder> _shownFolders = [];
    private string? _shownLanguage;

    /// <summary>Updates the folders in place (counters change on every synchronization); the same folders again are left alone.</summary>
    public void ShowFolders(IReadOnlyList<Domain.Mail.MailFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (_shownLanguage == _localizer.CurrentLanguage && _shownFolders.SequenceEqual(folders))
        {
            return;
        }

        _shownFolders = [.. folders];
        _shownLanguage = _localizer.CurrentLanguage;
        var (system, user) = FolderLayout.Arrange(folders, _localizer);
        FolderLayout.Merge(SystemFolders, system, _localizer, _expansion);
        FolderLayout.Merge(UserFolders, user, _localizer, _expansion);
        OnPropertyChanged(nameof(HasUserFolders));
        OnPropertyChanged(nameof(UserFoldersTitle));
    }

    /// <summary>Stops following the shared folding state (the row is being thrown away).</summary>
    public void Detach() => _expansion.Changed -= OnExpansionChanged;

    private void OnExpansionChanged(object? sender, EventArgs e)
    {
        FolderLayout.ApplyExpansion(SystemFolders, _expansion);
        FolderLayout.ApplyExpansion(UserFolders, _expansion);
    }
}

/// <summary>
/// One account in the lists of the "Accounts" page and of Settings: its name, address and colour.
/// Its settings are in its own dialog (<see cref="AccountSettingsViewModel"/>).
/// </summary>
public sealed class AccountSettingsItemViewModel(Account account, Localizer localizer)
{
    public Account Account { get; } = account;

    public string Label => Account.Label;

    public string Address => Account.EmailAddress;

    public string Initial { get; } = DisplayFormat.Initial(account.Label, localizer.Culture);

    public string BrushKey => DisplayFormat.AccountBrushKey(Account);

    /// <summary>
    /// The account in the navigation, for its picture: read from there each time and never kept here, because an image is
    /// destroyed as soon as another takes its place. Null: the letter.
    /// </summary>
    public AccountItemViewModel? Shown { get; init; }

    /// <summary>The address, under the name, only when the name is not the address itself.</summary>
    public bool ShowsAddress => !string.Equals(Label, Address, StringComparison.OrdinalIgnoreCase);

    public string AccessibleName => DisplayText.List(localizer, Label, ShowsAddress ? Address : null);
}

/// <summary>A colour an account can take, as a swatch on its page.</summary>
public sealed partial class ColorChoiceViewModel(int? index, string brushKey, string name) : ObservableObject
{
    /// <summary>Index in the palette; null: chosen from the address.</summary>
    public int? Index { get; } = index;

    public string BrushKey { get; } = brushKey;

    public string Name { get; } = name;

    public bool IsAutomatic => Index is null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// The "Accounts" page: the accounts in their order, to reorder them, add one or open the
/// settings of one. Settings list them too.
/// </summary>
public sealed partial class AccountsSettingsViewModel : ObservableObject, IOverlayPage
{
    void IOverlayPage.RequestClose() => Close();

    private readonly AccountQueries _queries;
    private readonly ManageAccounts _manage;
    private readonly Localizer _localizer;
    private readonly Func<Task> _changed;
    private readonly Func<AccountId, AccountItemViewModel?>? _navigation;

    public AccountsSettingsViewModel(AccountQueries queries, ManageAccounts manage, Localizer localizer, Func<Task> changed, Func<AccountId, AccountItemViewModel?>? navigation = null)
    {
        _queries = queries;
        _manage = manage;
        _localizer = localizer;
        _changed = changed;
        _navigation = navigation;
    }

    public ObservableCollection<AccountSettingsItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand), nameof(MoveDownCommand))]
    public partial AccountSettingsItemViewModel? SelectedItem { get; set; }

    public bool HasSelection => SelectedItem is not null;

    public event EventHandler? CloseRequested;

    public event EventHandler? AddAccountRequested;

    /// <summary>Asks the shell to open the settings dialog of an account.</summary>
    public event EventHandler<AccountId>? ManageRequested;

    /// <summary>Raised once the accounts were read again and <see cref="Items"/> holds them all.</summary>
    public event EventHandler? ItemsLoaded;

    public async Task LoadAsync(CancellationToken cancellationToken, AccountId? select = null)
    {
        // Read first, then shown in one go: two readings at the same time never mix their rows.
        var accounts = await _queries.ListAsync(cancellationToken);
        var selected = select ?? SelectedItem?.Account.Id;
        Items.Clear();
        foreach (var account in accounts)
        {
            Items.Add(new AccountSettingsItemViewModel(account, _localizer) { Shown = _navigation?.Invoke(account.Id) });
        }

        SelectedItem = Items.FirstOrDefault(i => i.Account.Id == selected) ?? Items.FirstOrDefault();
        ItemsLoaded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void AddAccount() => AddAccountRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Manage(AccountSettingsItemViewModel? item)
    {
        if ((item ?? SelectedItem) is { } chosen)
        {
            SelectedItem = chosen;
            ManageRequested?.Invoke(this, chosen.Account.Id);
        }
    }

    private bool CanMoveUp() => SelectedItem is { } item && Items.IndexOf(item) > 0;

    private bool CanMoveDown() => SelectedItem is { } item && Items.IndexOf(item) < Items.Count - 1;

    /// <summary>The account chosen goes up one place (navigation, "From" list).</summary>
    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private Task MoveUpAsync() => MoveAsync(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private Task MoveDownAsync() => MoveAsync(+1);

    private Task MoveAsync(int delta) =>
        SelectedItem is { } item ? MoveToAsync(item, Items.IndexOf(item) + delta) : Task.CompletedTask;

    /// <summary>
    /// Puts an account at another place of the order (the arrows, or a row dragged to its new place) and keeps it
    /// selected, so that it can be moved again at once.
    /// </summary>
    public async Task MoveToAsync(AccountSettingsItemViewModel item, int target)
    {
        ArgumentNullException.ThrowIfNull(item);
        var index = Items.IndexOf(item);
        if (index < 0 || target < 0 || target >= Items.Count || target == index)
        {
            return;
        }

        Items.Move(index, target);
        SelectedItem = item;
        await _manage.ReorderAsync([.. Items.Select(i => i.Account.Id)], CancellationToken.None);
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        await _changed();

        // The list may have been read again meanwhile: the account moved stays the one selected.
        SelectedItem = Items.FirstOrDefault(i => i.Account.Id == item.Account.Id) ?? SelectedItem;
    }
}
