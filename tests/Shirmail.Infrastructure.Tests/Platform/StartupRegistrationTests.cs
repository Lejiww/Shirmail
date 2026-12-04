// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.Versioning;
using Microsoft.Win32;
using Shirmail.Infrastructure.Platform;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>The launch at sign-in on Windows, written under a key of its own instead of the real one.</summary>
[SupportedOSPlatform("windows")]
public sealed class StartupRegistrationTests : IDisposable
{
    private const string Executable = @"C:\Users\Zoé Martin\AppData\Local\Programs\Shirmail\Shirmail.exe";

    private readonly string _root = @"Software\Shirmail.Tests\" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\Shirmail.Tests");
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
            {
                Registry.CurrentUser.DeleteSubKey(@"Software\Shirmail.Tests", throwOnMissingSubKey: false);
            }
        }
    }

    [Fact]
    public void Enabling_registers_the_quoted_path_with_the_background_argument()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows registry only");
        var startup = new WindowsStartupRegistration(Executable, _root);
        Assert.True(startup.IsSupported);
        Assert.False(startup.IsEnabled);

        Assert.True(startup.TrySetEnabled(true));
        Assert.True(startup.IsEnabled);
        using (var run = Registry.CurrentUser.OpenSubKey(_root + @"\Run"))
        {
            Assert.Equal($"\"{Executable}\" --background", run!.GetValue(WindowsStartupRegistration.ValueName));
        }

        Assert.True(startup.TrySetEnabled(false));
        Assert.False(startup.IsEnabled);
        using var after = Registry.CurrentUser.OpenSubKey(_root + @"\Run");
        Assert.Null(after!.GetValue(WindowsStartupRegistration.ValueName));
    }

    [Fact]
    public void An_entry_switched_off_in_the_system_list_counts_as_disabled_and_enabling_switches_it_back_on()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows registry only");
        var startup = new WindowsStartupRegistration(Executable, _root);
        Assert.True(startup.TrySetEnabled(true));
        using (var approved = Registry.CurrentUser.CreateSubKey(_root + @"\Explorer\StartupApproved\Run"))
        {
            approved.SetValue(WindowsStartupRegistration.ValueName, new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, RegistryValueKind.Binary);
            Assert.False(startup.IsEnabled);

            approved.SetValue(WindowsStartupRegistration.ValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.True(startup.IsEnabled);

            approved.SetValue(WindowsStartupRegistration.ValueName, new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, RegistryValueKind.Binary);
        }

        Assert.True(startup.TrySetEnabled(true));
        Assert.True(startup.IsEnabled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe")]
    public void A_copy_that_cannot_be_launched_by_its_path_is_not_offered(string? executable)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows registry only");
        var startup = new WindowsStartupRegistration(executable, _root);
        Assert.False(startup.IsSupported);
        Assert.False(startup.TrySetEnabled(true));
        Assert.False(startup.IsEnabled);
    }
}
