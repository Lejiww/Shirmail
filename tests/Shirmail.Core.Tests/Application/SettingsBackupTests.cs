// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shirmail.Application.Preferences;

namespace Shirmail.Core.Tests.Application;

public sealed class SettingsBackupTests
{
    [Fact]
    public void Settings_written_are_read_back()
    {
        var saved = new UserPreferences { Theme = AppTheme.Dark, Language = "fr", TextScale = 1.2, LoadRemoteImages = true, ImageSenders = ["news@example.org"], UndoSendSeconds = 20 };

        var read = SettingsBackup.Read(SettingsBackup.Write(saved), new UserPreferences());

        Assert.NotNull(read);
        Assert.Equal(AppTheme.Dark, read.Theme);
        Assert.Equal("fr", read.Language);
        Assert.Equal(1.2, read.TextScale);
        Assert.True(read.LoadRemoteImages);
        Assert.Equal(["news@example.org"], read.ImageSenders);
        Assert.Equal(20, read.UndoSendSeconds);
    }

    [Fact]
    public void What_belongs_to_the_device_is_kept()
    {
        var file = SettingsBackup.Write(new UserPreferences { NavigationCollapsed = true, MessageListWidth = 420, TrayHintShown = false });

        var read = SettingsBackup.Read(file, new UserPreferences { NavigationCollapsed = false, MessageListWidth = 360, TrayHintShown = true });

        Assert.NotNull(read);
        Assert.False(read.NavigationCollapsed);
        Assert.Equal(360, read.MessageListWidth);
        Assert.True(read.TrayHintShown);
    }

    [Fact]
    public void The_file_holds_no_address_and_no_secret_field()
    {
        var text = Encoding.UTF8.GetString(SettingsBackup.Write(new UserPreferences()));

        Assert.Contains("\"shirmail\": \"settings\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        Assert.DoesNotContain("server", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    [InlineData("{ \"theme\": \"Dark\" }")]
    [InlineData("{ \"shirmail\": \"other\", \"format\": 1, \"preferences\": {} }")]
    [InlineData("{ \"shirmail\": \"settings\", \"format\": 99, \"preferences\": {} }")]
    [InlineData("{ \"shirmail\": \"settings\", \"format\": 1 }")]
    [InlineData("{ \"shirmail\": \"settings\", \"format\": 1, \"preferences\": { \"theme\": \"Purple\" } }")]
    public void A_file_that_is_not_a_settings_file_is_refused(string content) =>
        Assert.Null(SettingsBackup.Read(Encoding.UTF8.GetBytes(content), new UserPreferences()));

    [Fact]
    public void A_file_too_large_is_refused() =>
        Assert.Null(SettingsBackup.Read(new byte[SettingsBackup.MaxBytes + 1], new UserPreferences()));

    [Fact]
    public void Values_out_of_range_are_brought_back_within_their_limits()
    {
        var content = Encoding.UTF8.GetBytes("{ \"shirmail\": \"settings\", \"format\": 1, \"preferences\": { \"syncWindow\": 99999999, \"downloadAheadParallelism\": 500 } }");

        var read = SettingsBackup.Read(content, new UserPreferences());

        Assert.NotNull(read);
        Assert.Equal(UserPreferences.MaxSyncWindow, read.SyncWindow);
        Assert.Equal(UserPreferences.MaxDownloadAheadParallelism, read.DownloadAheadParallelism);
    }

    [Fact]
    public void The_proposed_name_carries_the_day() =>
        Assert.Equal("shirmail-2026-12-12.shirmail-settings.json", SettingsBackup.FileName(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero)));
}
