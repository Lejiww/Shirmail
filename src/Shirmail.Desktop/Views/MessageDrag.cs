// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Input;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>Messages dragged from the list onto a folder; the data never leaves the process.</summary>
internal sealed record MessageDrag(IReadOnlyList<MessageItemViewModel> Messages)
{
    public static readonly DataFormat<MessageDrag> Format = DataFormat.CreateInProcessFormat<MessageDrag>("Shirmail.Messages");

    public IDataTransfer ToDataTransfer()
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(Format, this));
        return data;
    }
}
