// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Mobile.Controls;

/// <summary>
/// The time of the frames on the screen, from the time at which each one is worked out. That work starts a little
/// sooner or later from one frame to the next, while the screen shows them at a steady pace: a movement worked out from
/// the raw times goes too far on one frame and not far enough on the next, which the eye sees as a tremble.
/// </summary>
internal sealed class FrameClock
{
    private const double Shortest = 4;
    private const double Longest = 34;

    // Share of a gap with the real time made up on each frame, and what the pace learns from it: together they settle
    // without swinging around the right value.
    private const double CatchUp = 0.1;
    private const double Learning = CatchUp * CatchUp / 4;

    /// <summary>From this many steps behind, frames were missed: below, the work only started late.</summary>
    private const double Missed = 1.7;

    /// <summary>The screen changed its pace (60, 90, 120 frames per second) when the last steps differ this much from it.</summary>
    private const double AnotherPace = 0.25;

    private readonly double[] _recent = new double[9];
    private readonly double[] _sorted = new double[9];
    private int _count;
    private double _last = double.NaN;
    private double _pace = 1000.0 / 60;
    private double _time;

    /// <summary>Milliseconds between two frames.</summary>
    public double Pace => _pace;

    /// <summary>Notes that a frame was worked out at <paramref name="now"/> (milliseconds), to learn the pace of the screen.</summary>
    public void Observe(double now)
    {
        var step = now - _last;
        _last = now;
        if (step is >= Shortest and <= Longest)
        {
            _recent[_count++ % _recent.Length] = step;
        }
    }

    /// <summary>A movement starts at <paramref name="now"/>: gives its starting time, one frame before the first one to come.</summary>
    public double Start(double now)
    {
        _pace = RecentStep() ?? _pace;
        _last = now;
        return _time = now - _pace;
    }

    /// <summary>The time of the frame worked out at <paramref name="now"/>: one step after the previous one, or several when frames were missed.</summary>
    public double Next(double now)
    {
        Observe(now);
        if (_count >= _recent.Length && RecentStep() is { } step && Math.Abs(step - _pace) > _pace * AnotherPace)
        {
            _pace = step;
        }

        var gap = now - _time;
        var steps = gap > Missed * _pace ? Math.Round(gap / _pace) : 1;
        var late = gap - (steps * _pace);
        _time += (steps * _pace) + (late * CatchUp);
        if (steps <= 1)
        {
            _pace = Math.Clamp(_pace + (Math.Clamp(late, -1, 1) * Learning), Shortest, Longest);
        }

        return _time;
    }

    /// <summary>The middle one of the last steps: a late frame does not count.</summary>
    private double? RecentStep()
    {
        var known = Math.Min(_count, _recent.Length);
        if (known == 0)
        {
            return null;
        }

        Array.Copy(_recent, _sorted, known);
        Array.Sort(_sorted, 0, known);
        return _sorted[known / 2];
    }
}
