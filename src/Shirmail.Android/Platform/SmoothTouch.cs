// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.OS;
using Android.Views;

namespace Shirmail.Android.Platform;

/// <summary>
/// Asks the phone for its smooth refresh rate (up to <see cref="Highest"/>) while a finger moves the page and until
/// the page has stopped: phones often leave an application at 60 or 90 frames per second unless it asks. The rest
/// of the time the phone chooses, to spare the battery.
/// </summary>
internal sealed class SmoothTouch(Activity activity) : IDisposable
{
    /// <summary>Beyond it, nothing more is seen and the battery pays for it.</summary>
    private const float Highest = 121;

    /// <summary>A list thrown by the finger goes on for a while after it.</summary>
    private const long KeptFor = 3000;

    private readonly Handler _handler = new(Looper.MainLooper!);
    private Java.Lang.Runnable? _release;
    private bool _asked;

    public void OnTouch(MotionEvent? touch)
    {
        switch (touch?.ActionMasked)
        {
            case MotionEventActions.Down:
                Cancel();
                Ask(true);
                break;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                Cancel();
                _release = new Java.Lang.Runnable(() => Ask(false));
                _handler.PostDelayed(_release, KeptFor);
                break;
        }
    }

    /// <summary>Out of sight: nothing is asked any more.</summary>
    public void Stop()
    {
        Cancel();
        Ask(false);
    }

    public void Dispose()
    {
        Cancel();
        _handler.Dispose();
    }

    private void Cancel()
    {
        if (_release is { } waiting)
        {
            _handler.RemoveCallbacks(waiting);
            waiting.Dispose();
            _release = null;
        }
    }

    private void Ask(bool smooth)
    {
        if (smooth == _asked || activity.Window is not { Attributes: { } attributes } window)
        {
            return;
        }

        _asked = smooth;
        attributes.PreferredRefreshRate = smooth ? Rate(window) : 0;
        window.Attributes = attributes;
    }

    /// <summary>The highest rate of the screen, at the definition in use, within what is worth asking; 0 when it has only one.</summary>
    private static float Rate(Window window)
    {
#pragma warning disable CA1422 // The display of the window, on every version of Android supported.
        var display = OperatingSystem.IsAndroidVersionAtLeast(30) ? window.Context?.Display : window.WindowManager?.DefaultDisplay;
#pragma warning restore CA1422
        if (display?.GetMode() is not { } current || display.GetSupportedModes() is not { } modes)
        {
            return 0;
        }

        var rates = modes
            .Where(m => m.PhysicalWidth == current.PhysicalWidth && m.PhysicalHeight == current.PhysicalHeight && m.RefreshRate <= Highest)
            .Select(m => m.RefreshRate)
            .ToList();
        return rates.Count > 0 && rates.Max() > 61 ? rates.Max() : 0;
    }
}
