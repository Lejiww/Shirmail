// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;

namespace Shirmail.Core.Tests.Application;

/// <summary>What is fetched for a message, from the settings and the user's choices for that message.</summary>
public sealed class MessageImagesTests
{
    [Theory]
    // auto-load, block trackers, images asked, trackers asked → images, trackers
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, false, false, false, false, false)]
    [InlineData(false, true, true, false, true, false)]
    [InlineData(false, true, false, true, false, true)]
    [InlineData(true, true, false, false, true, false)]
    [InlineData(true, false, false, false, true, true)]
    [InlineData(false, false, true, false, true, true)]
    public void Policy_follows_the_settings_and_the_choices_for_the_message(bool autoLoad, bool blockTrackers, bool imagesAsked, bool trackersAsked, bool images, bool trackers)
    {
        var preferences = new UserPreferences { LoadRemoteImages = autoLoad, BlockTrackingPixels = blockTrackers };

        Assert.Equal(new RemoteImagePolicy(images, trackers), MessageImages.PolicyFor(preferences, imagesAsked, trackersAsked));
    }

    [Fact]
    public void Defaults_load_nothing_and_block_trackers()
    {
        var preferences = new UserPreferences();
        Assert.False(preferences.LoadRemoteImages);
        Assert.True(preferences.BlockTrackingPixels);
        Assert.True(preferences.WarnTrackingPixels);
        Assert.False(MessageImages.PolicyFor(preferences, false, false).LoadsAnything);
    }
}
