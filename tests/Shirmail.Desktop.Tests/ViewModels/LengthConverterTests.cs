// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Desktop.Controls;

namespace Shirmail.Desktop.Tests.ViewModels;

public sealed class LengthConverterTests
{
    [Fact]
    public void A_share_becomes_a_length_never_below_the_minimum()
    {
        var bar = new LengthConverter { Unit = 320, Minimum = 4 };

        Assert.Equal(160d, bar.Convert(0.5, typeof(double), null, CultureInfo.InvariantCulture));
        Assert.Equal(320d, bar.Convert(1.0, typeof(double), null, CultureInfo.InvariantCulture));
        Assert.Equal(4d, bar.Convert(0.0, typeof(double), null, CultureInfo.InvariantCulture));
        Assert.Equal(4d, bar.Convert(-1.0, typeof(double), null, CultureInfo.InvariantCulture));
        Assert.Equal(4d, bar.Convert(double.NaN, typeof(double), null, CultureInfo.InvariantCulture));
        Assert.Equal(4d, bar.Convert(null, typeof(double), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_depth_becomes_one_step_per_level()
    {
        var indent = new LengthConverter { Unit = 14 };

        Assert.Equal(0d, indent.Convert(0, typeof(double), null, CultureInfo.InvariantCulture));
        Assert.Equal(42d, indent.Convert(3, typeof(double), null, CultureInfo.InvariantCulture));
    }
}
