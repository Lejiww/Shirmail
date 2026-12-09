// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.OS;
using Shirmail.Infrastructure.Platform.OAuth;

namespace Shirmail.Android.Platform;

/// <summary>
/// Sign-in of Google and Microsoft on a phone: the provider's page opens in a browser tab over the
/// application (Custom Tab), where the password stays out of the application's reach (RFC 8252). The
/// provider sends the tab back to the application's loopback address, as on a computer; the application
/// then comes back over the tab. Without a browser that knows these tabs, the page opens in the browser.
/// </summary>
internal sealed class CustomTabBrowser : IBrowserLauncher
{
    // Extras of the Custom Tabs protocol, given without the support library.
    private const string SessionExtra = "android.support.customtabs.extra.SESSION";
    private const string TitleExtra = "android.support.customtabs.extra.TITLE_VISIBILITY";

    /// <summary>Address that opens the application, declared by <see cref="MainActivity"/>.</summary>
    internal const string ReturnScheme = "io.github.lejiww.shirmail";
    internal const string ReturnHost = "signin";

    private readonly Context _application;
    private readonly Func<Context?> _activity;

    public CustomTabBrowser(Context application, Func<Context?> activity)
    {
        _application = application;
        _activity = activity;
    }

    public bool Open(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(uri.AbsoluteUri));
        var extras = new Bundle();
        extras.PutBinder(SessionExtra, null);
        intent.PutExtras(extras);
        intent.PutExtra(TitleExtra, 1);

        // Started from the activity, the tab joins the application's task and leaves with it.
        var context = _activity();
        if (context is null)
        {
            context = _application;
            intent.AddFlags(ActivityFlags.NewTask);
        }

        try
        {
            context.StartActivity(intent);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// The tab leaves for the application as soon as the provider sends it back: Android lets only the browser,
    /// on screen, bring the application back. Only this application can take the address.
    /// </summary>
    public string? ReturnAddress =>
        $"intent://{ReturnHost}#Intent;scheme={ReturnScheme};package={_application.PackageName};end";

    /// <summary>The application comes back over the tab, which closes (the activity is the root of its task).</summary>
    public void SignInEnded()
    {
        var intent = new Intent(_application, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        try
        {
            _application.StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            // The application was closed meanwhile: nothing to bring back.
        }
    }
}
