// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Shirmail.Mobile.Controls;

namespace Shirmail.Desktop.Tests;

/// <summary>The clock a gliding page follows: even steps from uneven times, without falling behind.</summary>
public sealed class FrameClockTests
{
    /// <summary>Milliseconds between the frames of a glide, as read on a phone at 120 frames per second.</summary>
    private static readonly double[] Recorded =
    [
        6.6, 8.5, 8.9, 10.2, 8.6, 6.1, 8.2, 9.9, 8.9, 6.4, 7.9, 8.8, 9.2, 8.9, 7.1, 7.3, 8.4, 8.3, 9.6, 8.5, 7.2, 7.9, 9.8, 7.7, 8.7, 6.9, 8.4, 8.1, 9.4, 9.0,
        6.8, 8.6, 8.1, 8.9, 8.6, 9.3, 6.4, 8.1, 8.4, 9.3, 8.0, 8.7, 7.6, 8.1, 8.4, 8.1, 9.8, 8.5, 6.9, 8.2, 8.7, 7.8, 8.3, 8.3, 8.6, 9.2, 8.7, 6.6, 9.6, 7.2,
    ];

    [Fact]
    public void Uneven_times_give_even_steps()
    {
        var (steps, late) = Play(Recorded);
        Assert.All(steps.Skip(1), s => Assert.InRange(s, 7.6, 9.0));
        Assert.InRange(late, -4, 4);
    }

    [Fact]
    public void Missed_frames_are_made_up_at_once()
    {
        var (steps, late) = Play([.. Recorded[..20], 25.0, .. Recorded[20..]]);
        Assert.InRange(steps[20], 23, 27);
        Assert.All(steps.Skip(21), s => Assert.InRange(s, 7.6, 9.0));
        Assert.InRange(late, -4, 4);
    }

    [Theory]
    [InlineData(1000.0 / 60)]
    [InlineData(1000.0 / 90)]
    public void Another_pace_of_the_screen_is_followed(double pace)
    {
        var (steps, late) = Play([.. Recorded, .. Enumerable.Repeat(pace, 60)]);
        Assert.All(steps.TakeLast(30), s => Assert.InRange(s, pace * 0.93, pace * 1.07));
        Assert.InRange(late, -5, 5);
    }

    [Fact]
    public void A_glide_goes_as_far_as_the_toolkit_makes_it()
    {
        // Speed 1000 per second, slowed to 15 % of it each second: about 448 after one second, never more than 527.
        Assert.Equal(448, SmoothGlide.Travelled(new Vector(0, 1000), 1000).Y, 0);
        Assert.Equal(527, SmoothGlide.Travelled(new Vector(0, 1000), 60_000).Y, 0);
        Assert.Equal(default, SmoothGlide.Travelled(new Vector(0, 1000), 0));
    }

    private static (List<double> Steps, double Late) Play(double[] gaps)
    {
        var clock = new FrameClock();
        var now = 0.0;
        for (var i = 0; i < 9; i++)
        {
            clock.Observe(now += 1000.0 / 120);
        }

        var time = clock.Start(now);
        var steps = new List<double>();
        foreach (var gap in gaps)
        {
            var next = clock.Next(now += gap);
            steps.Add(next - time);
            time = next;
        }

        return (steps, now - time);
    }
}
