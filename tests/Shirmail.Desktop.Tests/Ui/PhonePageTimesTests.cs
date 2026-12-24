// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Time from asking for a page of the phone to its first image, written to artifacts/screenshots/phone-*-times.txt: a
/// computer is faster than a phone, so the figures compare pages and versions, and fail nothing. Runs only when asked
/// for: SHIRMAIL_PHONE_SHOWCASE=1.
/// </summary>
public sealed class PhonePageTimesTests
{
    public static bool Requested => PhoneShowcaseScreenshotTests.Requested;

    private const string NotRequested = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1";

    private static string Shown(Window window, Action open, Func<bool>? isThere = null)
    {
        var started = Stopwatch.GetTimestamp();
        double Lap() => Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        open();
        if (isThere is not null)
        {
            while (!isThere() && Lap() < 10_000)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            Assert.True(isThere(), $"not shown; over the list: {(window.Content as PhoneShellView)?.DataContext is ShellViewModel { Overlay: var o } && o is not null}");
        }

        var asked = Lap();
        window.UpdateLayout();
        var laidOut = Lap();
        window.CaptureRenderedFrame();
        return string.Create(CultureInfo.InvariantCulture, $"{asked,6:0.0} {laidOut,6:0.0} {Lap(),6:0.0}");
    }

    private static void Write(string name, List<string> lines) =>
        File.WriteAllLines(Path.Combine(UiHarness.ScreenshotDirectory, name), ["asked, laid out, drawn (ms)", .. lines]);

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = NotRequested)]
    public void Settings()
    {
        var (harness, shell, window, view) = PhoneSettingsReadyTests.Open();
        using var _ = harness;
        PhoneSettingsReadyTests.Prepare(view);
        var lines = new List<string>();
        for (var round = 0; round < 2; round++)
        {
            foreach (var section in shell.ReadySettings!.Sections.Select(s => s.Section).ToList())
            {
                var list = Shown(window, () => shell.OpenSettingsAsync(null));
                var page = Shown(window, () => shell.ReadySettings!.Show(section));
                shell.CloseOverlayCommand.Execute(null);
                UiHarness.Settle(150);
                lines.Add($"{round} list {list}, {section} {page}");
            }
        }

        Write("phone-settings-times.txt", lines);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = NotRequested)]
    public void Other_pages()
    {
        var (harness, shell, window, view) = PhoneSettingsReadyTests.Open();
        using var _ = harness;
        PhoneSettingsReadyTests.Prepare(view);
        var lines = new List<string>();
        for (var round = 0; round < 3; round++)
        {
            void Page<T>(string name, Func<Task> open)
            {
                var opening = Task.CompletedTask;
                lines.Add($"{round} {name,-18} {Shown(window, () => opening = open(), () => shell.Overlay is T || opening.IsFaulted)}");
                UiHarness.Run(() => opening);
                UiHarness.Settle();
                Assert.True(view.GoBack());
                UiHarness.WaitUntil(() => shell.Overlay is null, name + " closed");
                UiHarness.Settle();
            }

            Page<AccountsSettingsViewModel>("accounts", () => shell.OpenAccountsCommand.ExecuteAsync(null));
            Page<AccountSettingsViewModel>("account settings", () => shell.OpenAccountSettingsAsync(shell.Accounts[0].Account.Id, AccountSettingsSection.General));
            Page<AddAccountViewModel>("add an account", () => { shell.OpenAddAccountCommand.Execute(null); return Task.CompletedTask; });
            Page<RulesViewModel>("rules", () => shell.OpenRulesAsync(null));
            Page<TemplatesViewModel>("templates", () => shell.OpenTemplatesCommand.ExecuteAsync(null));
            Page<SendersViewModel>("senders", () => shell.OpenSendersCommand.ExecuteAsync(null));
            Page<CleanupViewModel>("cleanup", () => shell.OpenCleanupCommand.ExecuteAsync(null));
            Page<SnoozedViewModel>("snoozed", () => shell.OpenSnoozedCommand.ExecuteAsync(null));

            lines.Add($"{round} {"new message",-18} {Shown(window, () => shell.NewMessageCommand.Execute(null), () => shell.ComposeWindows.Count > 0)}");
            UiHarness.Settle();
            view.GoBack();
            UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 0, "message closed");
            UiHarness.Settle();

            var mailbox = shell.Mailbox!;
            lines.Add($"{round} {"read a message",-18} {Shown(window, () => mailbox.SelectedMessage = mailbox.Messages[round], () => mailbox.SelectedMessage is not null)}");
            UiHarness.Settle();
            view.GoBack();
            UiHarness.Settle();
        }

        Write("phone-pages-times.txt", lines);
        window.Close();
    }
}
