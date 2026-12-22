// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;

namespace Shirmail.Mobile.Controls;

/// <summary>
/// A page thrown by the finger glides at the pace of the screen (<see cref="FrameClock"/>). The gesture, its speed and
/// its slowing down stay those of the toolkit: only the length of each step is put right.
/// </summary>
internal sealed class SmoothGlide
{
    private static readonly ConditionalWeakTable<ScrollViewer, SmoothGlide> Attached = [];
    private static readonly double Slowing = Math.Log(ScrollGestureRecognizer.InertialResistance);

    private readonly ScrollViewer _scroller;
    private readonly FrameClock _clock = new();
    private int? _gliding;
    private Vector _speed;
    private double _startedAt;
    private Vector _done;

    private SmoothGlide(ScrollViewer scroller)
    {
        _scroller = scroller;
        scroller.AddHandler(InputElement.ScrollGestureInertiaStartingEvent, OnStarting, handledEventsToo: true);
        scroller.AddHandler(InputElement.ScrollGestureEvent, OnMoved, handledEventsToo: true);
        scroller.AddHandler(InputElement.ScrollGestureEndedEvent, OnEnded, handledEventsToo: true);
    }

    public static void Attach(ScrollViewer scroller) => Attached.GetValue(scroller, static s => new SmoothGlide(s));

    /// <summary>How far a page thrown at <paramref name="speed"/> (per second) has gone after <paramref name="milliseconds"/>.</summary>
    internal static Vector Travelled(Vector speed, double milliseconds) => speed * ((Math.Exp(Slowing * milliseconds / 1000) - 1) / Slowing);

    private static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private bool IsOwn(object? source) => ReferenceEquals(source, _scroller.Presenter);

    private void OnStarting(object? sender, ScrollGestureInertiaStartingEventArgs e)
    {
        if (!IsOwn(e.Source))
        {
            return;
        }

        _gliding = e.Id;
        _speed = e.Inertia;
        _done = default;
        _startedAt = _clock.Start(Now);
    }

    private void OnMoved(object? sender, ScrollGestureEventArgs e)
    {
        if (!IsOwn(e.Source))
        {
            return;
        }

        if (_gliding != e.Id)
        {
            // The finger moves the page: one step per frame, from which the pace of the screen is learnt.
            _clock.Observe(Now);
            return;
        }

        var reached = Travelled(_speed, _clock.Next(Now) - _startedAt);
        var correction = reached - _done - e.Delta;
        _done = reached;
        var offset = _scroller.Offset;
        var end = _scroller.Extent - _scroller.Viewport;
        _scroller.Offset = new Vector(Corrected(offset.X, correction.X, end.Width), Corrected(offset.Y, correction.Y, end.Height));
    }

    private void OnEnded(object? sender, ScrollGestureEndedEventArgs e)
    {
        if (_gliding == e.Id)
        {
            _gliding = null;
        }
    }

    /// <summary>At one end of the page, it stays there.</summary>
    private static double Corrected(double offset, double correction, double end) =>
        offset <= 0 || offset >= end ? offset : Math.Clamp(offset + correction, 0, end);
}
