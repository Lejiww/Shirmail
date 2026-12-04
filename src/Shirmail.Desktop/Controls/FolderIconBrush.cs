// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Avalonia.Data.Converters;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Controls;

/// <summary>Theme key of a folder's icon in the navigation, for <see cref="ThemeBrush"/>.</summary>
public static class FolderIconBrush
{
    /// <summary>A user folder wears its colour; a special folder none, so the navigation's style colours it.</summary>
    public static readonly IValueConverter InNavigation = new FuncValueConverter<object?, string?>(
        value => value is FolderItemViewModel { Folder.IsSystem: false } folder ? folder.IconBrushKey : null);
}
