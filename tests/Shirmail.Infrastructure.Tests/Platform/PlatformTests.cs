// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Platform.Logging;

namespace Shirmail.Infrastructure.Tests.Platform;

public sealed class PlatformTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shirmail-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private JsonPreferencesStore Store() => new(new AppDataPaths(_root), NullLogger<JsonPreferencesStore>.Instance);

    [Fact]
    public async Task Missing_file_gives_defaults() =>
        Assert.Equal(new UserPreferences(), await Store().LoadAsync(TestContext.Current.CancellationToken));

    [Fact]
    public async Task Preferences_round_trip_and_leave_no_temporary_file()
    {
        var saved = new UserPreferences { Theme = AppTheme.Dark, Language = "fr", TextScale = 1.2, Density = UiDensity.Compact, NavigationCollapsed = true, NotificationDetail = NotificationDetail.Sender, ImageSenders = ["news@example.org"], PinnedStacks = ["Sender:maya@example.org"], StacksGrouping = Shirmail.Application.Mail.StackGrouping.Kind, AssistantAccountLimits = [new AssistantAccountLimit(Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100"), AssistantAccess.Read), new AssistantAccountLimit(Guid.Parse("1f1e1d1c-1b1a-1918-1716-151413121110"), null)] };
        await Store().SaveAsync(saved, TestContext.Current.CancellationToken);

        var loaded = await Store().LoadAsync(TestContext.Current.CancellationToken);
        // A list is compared by its content, the rest of the record by value.
        Assert.Equal(saved.ImageSenders, loaded.ImageSenders);
        Assert.Equal(saved.PinnedStacks, loaded.PinnedStacks);
        Assert.Equal(saved.AssistantAccountLimits, loaded.AssistantAccountLimits);
        Assert.Equal(saved, loaded with { ImageSenders = saved.ImageSenders, PinnedStacks = saved.PinnedStacks, AssistantAccountLimits = saved.AssistantAccountLimits, Shortcuts = saved.Shortcuts });
        Assert.Equal(["preferences.json"], Directory.GetFiles(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Preferences_saved_before_the_privacy_settings_keep_their_safe_defaults()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "preferences.json"), """{ "theme": "Dark", "language": "fr", "notificationsEnabled": true }""", TestContext.Current.CancellationToken);

        var loaded = await Store().LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.False(loaded.LoadRemoteImages);
        Assert.True(loaded.BlockTrackingPixels);
        Assert.True(loaded.WarnTrackingPixels);
    }

    [Fact]
    public async Task Corrupted_file_falls_back_to_defaults()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "preferences.json"), "{ not json", TestContext.Current.CancellationToken);
        Assert.Equal(new UserPreferences(), await Store().LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Oversized_file_is_ignored()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "preferences.json"), new string(' ', 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(new UserPreferences(), await Store().LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Out_of_range_values_are_normalized_on_load()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "preferences.json"), """{"textScale": 40, "theme": "Dark"}""", TestContext.Current.CancellationToken);
        var loaded = await Store().LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1.5, loaded.TextScale);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
    }

    [Theory]
    [InlineData("login for ada@example.org failed", "login for <email> failed")]
    [InlineData("password=hunter2 used", "password=<redacted> used")]
    [InlineData("Authorization: Bearer abc", "Authorization=<redacted> abc")]
    [InlineData("IMAP probe succeeded for imap.example.org:993", "IMAP probe succeeded for imap.example.org:993")]
    public void Redactor_masks_addresses_and_secrets(string input, string expected) =>
        Assert.Equal(expected, LogRedactor.Redact(input));

    [Fact]
    public void A_line_not_checked_in_time_is_left_out_and_never_stops_Shirmail()
    {
        var written = LogRedactor.Checked("login for ada@example.org failed", m => throw new System.Text.RegularExpressions.RegexMatchTimeoutException(m, "pattern", TimeSpan.FromMilliseconds(200)));
        Assert.Equal(LogRedactor.Withheld, written);
        Assert.DoesNotContain("ada", written, StringComparison.Ordinal);
    }

    [Fact]
    public void File_logger_writes_redacted_lines_without_exception_messages()
    {
        var logs = Path.Combine(_root, "logs");
        using (var provider = new FileLoggerProvider(logs))
        {
            var logger = provider.CreateLogger("Test");
            logger.LogWarning(new InvalidOperationException("secret detail ada@example.org"), "Failed for {User}", "bob@example.org");
            logger.LogDebug("below minimum level");
        }

        var content = File.ReadAllText(Directory.GetFiles(logs).Single());
        Assert.Contains("Failed for <email>", content, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", content, StringComparison.Ordinal);
        Assert.DoesNotContain("secret detail", content, StringComparison.Ordinal);
        Assert.DoesNotContain("example.org", content, StringComparison.Ordinal);
        Assert.DoesNotContain("below minimum", content, StringComparison.Ordinal);
    }
}
