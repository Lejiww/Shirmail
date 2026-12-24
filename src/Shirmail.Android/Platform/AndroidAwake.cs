// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.OS;
using Shirmail.Application.Mail;

namespace Shirmail.Android.Platform;

/// <summary>Keeps the processor of the phone running, screen off, while mail is fetched (a partial wake lock, always limited in time).</summary>
internal sealed class AndroidAwake(Context context) : IDeviceAwake
{
    public IDisposable Hold(TimeSpan atMost)
    {
        try
        {
            if (context.GetSystemService(Context.PowerService) is PowerManager power
                && power.NewWakeLock(WakeLockFlags.Partial, "shirmail:mail") is { } wake)
            {
                wake.SetReferenceCounted(false);
                wake.Acquire((long)atMost.TotalMilliseconds);
                return new Held(wake);
            }
        }
        catch (Java.Lang.RuntimeException ex)
        {
            System.Diagnostics.Trace.TraceWarning("The phone could not be kept awake: {0}", ex.GetType().FullName);
        }

        return AlwaysAwake.Instance.Hold(atMost);
    }

    private sealed class Held(PowerManager.WakeLock wake) : IDisposable
    {
        private PowerManager.WakeLock? _wake = wake;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _wake, null) is not { } held)
            {
                return;
            }

            try
            {
                if (held.IsHeld)
                {
                    held.Release();
                }
            }
            catch (Java.Lang.RuntimeException)
            {
                // Ended by its own time limit meanwhile.
            }

            held.Dispose();
        }
    }
}
