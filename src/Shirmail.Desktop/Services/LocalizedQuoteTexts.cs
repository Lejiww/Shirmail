// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Services;

/// <summary>
/// The lines above a message forwarded by a rule, in the user's language, as the mail list writes them. The
/// localizer is given once the preferences are read (<see cref="Localizer"/>); before that, the current one is used.
/// </summary>
public sealed class LocalizedQuoteTexts : IQuoteTexts
{
    public Localizer? Localizer { get; set; }

    public QuoteTexts Quote(MessageSummary original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var localizer = Localizer ?? Localization.Localizer.Current
            ?? throw new InvalidOperationException("No language is loaded yet.");
        return MeetingTexts.Quote(original, original.Subject, localizer);
    }
}
