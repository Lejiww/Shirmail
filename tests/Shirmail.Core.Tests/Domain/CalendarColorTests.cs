// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Core.Tests.Domain;

/// <summary>New calendars take the colours of the palette in turn, never one outside it.</summary>
public sealed class CalendarColorTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(6, 0)]
    [InlineData(13, 1)]
    [InlineData(-1, 5)]
    public void A_calendar_colour_stays_in_the_palette(int index, int slot)
    {
        Assert.Equal(slot, CalendarInfo.ColorSlot(index));
        Assert.InRange(CalendarInfo.ColorSlot(index), 0, Account.ColorCount - 1);
    }
}
