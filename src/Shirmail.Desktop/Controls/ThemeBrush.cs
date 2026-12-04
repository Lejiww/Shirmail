// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// Attached properties binding a brush to a theme token chosen at runtime
/// (<c>ui:ThemeBrush.Background="{Binding AvatarBrushKey}"</c>). The brush follows light/dark switches.
/// </summary>
public sealed class ThemeBrush : AvaloniaObject
{
    public static readonly AttachedProperty<string?> BackgroundProperty =
        AvaloniaProperty.RegisterAttached<ThemeBrush, Control, string?>("Background");

    public static readonly AttachedProperty<string?> ForegroundProperty =
        AvaloniaProperty.RegisterAttached<ThemeBrush, Control, string?>("Foreground");

    public static readonly AttachedProperty<string?> BorderBrushProperty =
        AvaloniaProperty.RegisterAttached<ThemeBrush, Control, string?>("BorderBrush");

    static ThemeBrush()
    {
        BackgroundProperty.Changed.AddClassHandler<Control>((control, e) => Bind(control, e.NewValue as string, background: true));
        ForegroundProperty.Changed.AddClassHandler<Control>((control, e) => Bind(control, e.NewValue as string, background: false));
        BorderBrushProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (control is Border && e.NewValue is string { Length: > 0 } key)
            {
                control.Bind(Border.BorderBrushProperty, control.GetResourceObservable(key));
            }
        });
    }

    private ThemeBrush()
    {
    }

    public static string? GetBackground(Control control) => control.GetValue(BackgroundProperty);

    public static void SetBackground(Control control, string? value) => control.SetValue(BackgroundProperty, value);

    public static string? GetForeground(Control control) => control.GetValue(ForegroundProperty);

    public static void SetForeground(Control control, string? value) => control.SetValue(ForegroundProperty, value);

    public static string? GetBorderBrush(Control control) => control.GetValue(BorderBrushProperty);

    public static void SetBorderBrush(Control control, string? value) => control.SetValue(BorderBrushProperty, value);

    private static void Bind(Control control, string? key, bool background)
    {
        AvaloniaProperty? target = (background, control) switch
        {
            (true, Border) => Border.BackgroundProperty,
            (true, Panel) => Panel.BackgroundProperty,
            (true, TemplatedControl) => TemplatedControl.BackgroundProperty,
            (false, TextBlock) => TextBlock.ForegroundProperty,
            (false, TemplatedControl) => TemplatedControl.ForegroundProperty,
            _ => null,
        };
        if (target is null)
        {
            return;
        }

        // No key (a row reused for an item without a colour): the control's style applies again.
        if (string.IsNullOrEmpty(key))
        {
            control.ClearValue(target);
            return;
        }

        control.Bind(target, control.GetResourceObservable(key));
    }
}
