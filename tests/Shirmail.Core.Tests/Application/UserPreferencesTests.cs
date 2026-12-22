// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

public sealed class UserPreferencesTests
{
    [Fact]
    public void Defaults_are_english_system_theme_and_full_size()
    {
        var preferences = new UserPreferences();
        Assert.Equal("en", preferences.Language);
        Assert.Equal(AppTheme.System, preferences.Theme);
        Assert.Equal(1.0, preferences.TextScale);
    }

    [Theory]
    [InlineData(0.1, 0.9)]
    [InlineData(9.0, 1.5)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(1.2, 1.2)]
    public void Text_scale_is_clamped(double input, double expected) =>
        Assert.Equal(expected, new UserPreferences { TextScale = input }.Normalize().TextScale);

    [Fact]
    public void Unknown_enum_values_and_blank_language_fall_back_to_defaults()
    {
        var normalized = new UserPreferences { Theme = (AppTheme)99, Density = (UiDensity)7, Language = " " }.Normalize();
        Assert.Equal(AppTheme.System, normalized.Theme);
        Assert.Equal(UiDensity.Comfortable, normalized.Density);
        Assert.Equal("en", normalized.Language);
    }

    [Fact]
    public void Each_kind_of_notification_has_its_own_switch_and_duration_kept_to_the_choices_offered()
    {
        var defaults = new UserPreferences().Normalize();
        Assert.Equal(NotificationStyle.Shirmail, defaults.NotificationStyle);
        Assert.Equal(TimeSpan.FromSeconds(10), defaults.NotificationDuration(NotificationKind.NewMail));
        Assert.Equal(TimeSpan.Zero, defaults.NotificationDuration(NotificationKind.Reminder));
        Assert.Equal(ReminderDetail.When, defaults.ReminderDetail);

        var odd = new UserPreferences
        {
            NewMailNotificationSeconds = 7,
            ReminderNotificationSeconds = -3,
            RuleNotificationSeconds = 60,
            NotificationStyle = (NotificationStyle)9,
            ReminderDetail = (ReminderDetail)9,
            ReminderNotificationsEnabled = false,
        }.Normalize();
        Assert.Equal((10, 0, 60), (odd.NewMailNotificationSeconds, odd.ReminderNotificationSeconds, odd.RuleNotificationSeconds));
        Assert.Equal(NotificationStyle.Shirmail, odd.NotificationStyle);
        Assert.Equal(ReminderDetail.When, odd.ReminderDetail);
        Assert.False(odd.Notifies(NotificationKind.Reminder));
        Assert.True(odd.Notifies(NotificationKind.Rule));
        Assert.True(odd.Notifies(NotificationKind.NewMail));
    }

    [Theory]
    [InlineData("#e8710a", "#E8710A")]
    [InlineData(" #0F766E ", "#0F766E")]
    [InlineData("#FFF", null)]
    [InlineData("#GG0000", null)]
    [InlineData("#FF0F766E", null)]
    [InlineData("teal", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_accent_is_a_six_digit_colour_or_that_of_the_design(string? input, string? expected) =>
        Assert.Equal(expected, new UserPreferences { AccentColor = input }.Normalize().AccentColor);

    [Fact]
    public void A_colour_saved_for_the_dialog_outline_becomes_the_accent()
    {
        var normalized = new UserPreferences { DialogOutlineColor = "#3366ff" }.Normalize();

        Assert.Equal("#3366FF", normalized.AccentColor);
        Assert.Null(normalized.DialogOutlineColor);
        Assert.Equal("#E8710A", new UserPreferences { AccentColor = "#E8710A", DialogOutlineColor = "#3366FF" }.Normalize().AccentColor);
    }

    private static readonly Account Account = Account.Create(
        new ManualAccountSettings("Ada", "ada@example.org", "ada", new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void An_account_without_settings_of_its_own_follows_those_of_all_accounts()
    {
        var shared = new UserPreferences { ReminderNotificationsEnabled = false, NewMailNotificationSeconds = 30 };
        Assert.Same(shared, shared.ForAccount(null));
        Assert.Same(shared, shared.ForAccount(Account));

        // Silenced from its own dialog: its new mail only.
        var silent = shared.ForAccount(Account with { NotifyNewMail = false });
        Assert.Equal(shared with { NotificationsEnabled = false }, silent);
        Assert.True(silent.Notifies(NotificationKind.Rule));
    }

    [Fact]
    public void The_settings_of_an_account_take_the_place_of_those_of_all_accounts()
    {
        var shared = new UserPreferences { NotificationsEnabled = false, ReminderNotificationsEnabled = false, RuleNotificationsEnabled = false, NotificationStyle = NotificationStyle.System, Language = "fr" };
        var own = new AccountNotifications
        {
            NewMailDetail = NotificationDetail.Everything,
            NewMailSeconds = 60,
            Reminders = true,
            ReminderDetail = ReminderDetail.Title,
            ReminderSeconds = 5,
            Rules = true,
            RuleSeconds = 0,
        };
        var applied = shared.ForAccount(Account with { Notifications = own });

        Assert.All(Enum.GetValues<NotificationKind>(), kind => Assert.True(applied.Notifies(kind)));
        Assert.Equal((NotificationDetail.Everything, ReminderDetail.Title), (applied.NewMailDetail, applied.ReminderDetail));
        Assert.Equal(TimeSpan.FromSeconds(60), applied.NotificationDuration(NotificationKind.NewMail));
        Assert.Equal(TimeSpan.FromSeconds(5), applied.NotificationDuration(NotificationKind.Reminder));
        Assert.Equal(TimeSpan.Zero, applied.NotificationDuration(NotificationKind.Rule));
        Assert.Equal((NotificationStyle.System, "fr"), (applied.NotificationStyle, applied.Language));
        Assert.Equal(own, applied.ToAccountNotifications());
        Assert.False(shared.ForAccount(Account with { Notifications = own, NotifyNewMail = false }).Notifies(NotificationKind.NewMail));
    }

    [Fact]
    public void Values_an_account_cannot_have_are_replaced_by_those_of_all_accounts()
    {
        var shared = new UserPreferences { NewMailNotificationSeconds = 20, ReminderDetail = ReminderDetail.Title };
        var applied = shared.ForAccount(Account with { Notifications = new AccountNotifications { NewMailSeconds = 7, NewMailDetail = (NotificationDetail)99, ReminderDetail = (ReminderDetail)(-1) } });
        Assert.Equal((20, shared.NewMailDetail, ReminderDetail.Title), (applied.NewMailNotificationSeconds, applied.NewMailDetail, applied.ReminderDetail));
    }
}
