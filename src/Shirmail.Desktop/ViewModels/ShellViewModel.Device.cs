// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What the phone lends to Shirmail, its contacts and its permissions: what is on screen follows at once.</summary>
public sealed partial class ShellViewModel
{
    private void OnContactNamesChanged(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_lifetime.IsCancellationRequested)
            {
                return;
            }

            Mailbox?.RefreshSenders();
            StacksPage?.RefreshNames();
        });

    /// <summary>An update stopped because the phone did not let Shirmail install applications: allowed since, it goes on.</summary>
    private void OnPermissionChanged(object? sender, DevicePermission permission) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (permission == DevicePermission.InstallUpdates
                && !_lifetime.IsCancellationRequested
                && _services.Permissions?.StateOf(permission) == DevicePermissionState.Granted
                && _services.Updates is { Stage: UpdateStage.Ready, Problem: UpdateProblem.Declined } updates
                && updates.InstallCommand.CanExecute(null))
            {
                updates.InstallCommand.Execute(null);
            }
        });
}
