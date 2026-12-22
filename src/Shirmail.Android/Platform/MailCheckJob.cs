// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.Versioning;
using Android.App;
using Android.App.Job;
using Android.Content;
using Avalonia.Threading;

namespace Shirmail.Android.Platform;

/// <summary>
/// The mail is checked in the background, with no server of ours: Android wakes Shirmail up about every
/// <see cref="Interval"/> when a network is there (and after a restart of the phone), and the phone itself
/// asks the mail servers. Open on screen, Shirmail checks by itself and this pass is skipped. Started but out of
/// sight, the window's own synchronization runs (with its notifications); woken up with no window at all, a
/// check without window does the same work.
/// </summary>
[Service(Name = "io.github.lejiww.shirmail.MailCheckJob", Permission = "android.permission.BIND_JOB_SERVICE", Exported = false)]
public sealed class MailCheckJob : JobService
{
    /// <summary>The shortest period Android grants to a periodic job.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>A pass that has not finished by then gives way; the next one starts where this one stopped.</summary>
    public static readonly TimeSpan PassTimeout = TimeSpan.FromMinutes(8);

    private const int JobId = 1001;

    private CancellationTokenSource? _running;

    /// <summary>Asks Android for the periodic check (kept as it is when already asked).</summary>
    public static void Schedule(Context context)
    {
        if (context.GetSystemService(Context.JobSchedulerService) is not JobScheduler scheduler
            || scheduler.GetPendingJob(JobId) is not null)
        {
            return;
        }

        var builder = new JobInfo.Builder(JobId, new ComponentName(context, Java.Lang.Class.FromType(typeof(MailCheckJob))));
        builder.SetPeriodic((long)Interval.TotalMilliseconds);
        builder.SetRequiredNetworkType(NetworkType.Any);
        builder.SetPersisted(true);
        if (builder.Build() is { } job)
        {
            scheduler.Schedule(job);
        }
    }

    public override bool OnStartJob(JobParameters? @params)
    {
        var running = new CancellationTokenSource(PassTimeout);
        _running = running;
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAsync(running.Token);
            }
            catch (OperationCanceledException)
            {
                // Stopped by Android or out of time: the next pass goes on.
            }
#pragma warning disable CA1031 // Boundary of a background job: a failed pass never takes the application down.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                System.Diagnostics.Trace.TraceWarning("Background mail check failed: {0}", ex.GetType().FullName);
            }
            finally
            {
                running.Dispose();
                JobFinished(@params, false);
            }
        });
        return true;
    }

    public override bool OnStopJob(JobParameters? @params)
    {
        try
        {
            _running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Finished meanwhile.
        }

        return true;
    }

    /// <summary>From Wi-Fi to mobile data during the check: its connections are made again as they fail, nothing more to do.</summary>
    [SupportedOSPlatform("android34.0")]
    public override void OnNetworkChanged(JobParameters @params)
    {
    }

    internal static async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (AndroidComposition.Shell is { IsStarting: false } shell)
        {
            if (!shell.IsWindowActive)
            {
                await Dispatcher.UIThread.InvokeAsync(() => shell.CheckMailAsync(cancellationToken));
            }

            return;
        }

        if (AndroidComposition.CreateBackgroundCheck() is { } check)
        {
            await check.RunAsync(cancellationToken);
        }
    }
}
