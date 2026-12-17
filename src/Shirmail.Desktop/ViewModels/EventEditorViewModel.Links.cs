// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A web or mail address written in the place or the notes of an event: its text and the link it opens.</summary>
public sealed record EventLinkViewModel(string Text, string Address);

/// <summary>
/// The addresses written in the place and the notes (a meeting link received with an invitation), offered as
/// links under the fields: the fields stay plain text to edit, the links open in one click once agreed.
/// </summary>
public sealed partial class EventEditorViewModel
{
    /// <summary>Beyond this, the links are not all listed: the notes are not a list of links.</summary>
    private const int MaxLinks = 20;

    public IReadOnlyList<EventLinkViewModel> Links { get; private set; } = [];

    public bool HasLinks => Links.Count > 0;

    private void UpdateLinks()
    {
        var links = new List<EventLinkViewModel>();
        foreach (var text in new[] { Location, Description })
        {
            foreach (var link in TextLinks.Find(text))
            {
                if (links.Count < MaxLinks && !links.Exists(l => l.Address.Equals(link.Address, StringComparison.OrdinalIgnoreCase)))
                {
                    links.Add(new EventLinkViewModel(text.Substring(link.Start, link.Length), link.Address));
                }
            }
        }

        if (!links.SequenceEqual(Links))
        {
            Links = links;
            OnPropertyChanged(nameof(Links));
            OnPropertyChanged(nameof(HasLinks));
        }
    }

    [RelayCommand]
    private Task OpenLinkAsync(EventLinkViewModel? link) => link is null ? Task.CompletedTask : _host.OpenLinkAsync(link.Address);
}
