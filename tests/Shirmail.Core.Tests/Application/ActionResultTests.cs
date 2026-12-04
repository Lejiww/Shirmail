// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class ActionResultTests
{
    [Theory]
    [InlineData(ActionStatus.Applied, true, true)]
    [InlineData(ActionStatus.Queued, true, true)]
    [InlineData(ActionStatus.NothingToDo, false, true)]
    [InlineData(ActionStatus.TargetFolderMissing, false, false)]
    [InlineData(ActionStatus.ConfirmationRequired, false, false)]
    public void A_state_already_reached_is_not_a_failure(ActionStatus status, bool succeeded, bool reached)
    {
        var result = new ActionResult(status);
        Assert.Equal(succeeded, result.Succeeded);
        Assert.Equal(reached, result.Reached);
    }
}
