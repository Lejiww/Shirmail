// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.InteropServices;
using Android.Content;
using Android.OS;
using AndroidX.Core.Content;
using Shirmail.Application.Updates;

namespace Shirmail.Android.Platform;

/// <summary>
/// The phone: the verified APK is handed to Android's own installer, which asks the user and replaces the
/// application (same signing key only). The first time, Android requires the user to allow Shirmail to install
/// applications: its settings page opens, and the user asks again once it is allowed.
/// </summary>
internal sealed class AndroidUpdateTarget(Context context, string downloadDirectory, Func<Context?> currentActivity) : IUpdateTarget
{
    /// <summary>Declared in the manifest, with the folders it shares (Resources/xml/update_paths.xml).</summary>
    private const string Authority = "io.github.lejiww.shirmail.updates";
    private const string ApkType = "application/vnd.android.package-archive";

    /// <summary>The published APK carries arm64 code only.</summary>
    public bool CanInstall => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    public UpdateInstallStyle Style => UpdateInstallStyle.SystemInstaller;

    public string DownloadDirectory { get; } = downloadDirectory;

    public string PackageName(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return $"Shirmail-{version.ToString(3)}-android.apk";
    }

    public Task<UpdateInstallResult> InstallAsync(string packagePath, CancellationToken cancellationToken)
    {
        var starter = currentActivity() ?? context;
        var flags = starter is global::Android.App.Activity ? 0 : ActivityFlags.NewTask;
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O && context.PackageManager?.CanRequestPackageInstalls() != true)
            {
                var allow = new Intent(global::Android.Provider.Settings.ActionManageUnknownAppSources, global::Android.Net.Uri.Parse("package:" + context.PackageName));
                allow.AddFlags(flags);
                starter.StartActivity(allow);
                return Task.FromResult(UpdateInstallResult.Declined);
            }

            var uri = FileProvider.GetUriForFile(context, Authority, new Java.IO.File(packagePath));
            var install = new Intent(Intent.ActionView);
            install.SetDataAndType(uri, ApkType);
            install.AddFlags(ActivityFlags.GrantReadUriPermission | flags);
            starter.StartActivity(install);
            return Task.FromResult(UpdateInstallResult.HandedOver);
        }
        catch (Exception exception) when (exception is ActivityNotFoundException or Java.Lang.IllegalArgumentException or Java.Lang.SecurityException)
        {
            return Task.FromResult(UpdateInstallResult.Failed);
        }
    }
}
