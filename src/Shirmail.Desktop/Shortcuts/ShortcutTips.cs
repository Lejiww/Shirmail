// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.Shortcuts;

/// <summary>
/// Tooltips that name the shortcut of their action as it is now: <c>ToolTip.Tip="{sc:Tip reading.reply.tip, mail.reply}"</c>
/// gives "Reply (Ctrl+R)", "Reply (Ctrl+Alt+R)" once changed, and "Reply" once turned off. The text follows the language
/// and the settings without a restart.
/// </summary>
public sealed class TipExtension : MarkupExtension
{
    public TipExtension()
    {
    }

    public TipExtension(string key, string action)
    {
        Key = key;
        Action = action;
    }

    /// <summary>The translated name of the action.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The identifier of the action in the registry.</summary>
    public string Action { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => new Binding
    {
        Source = ShortcutTips.Shared,
        Path = $"[{Key}|{Action}]",
        Mode = BindingMode.OneWay,
    };
}

/// <summary>The tooltips of <see cref="TipExtension"/>, on the shortcuts of the running application.</summary>
public sealed class ShortcutTips : INotifyPropertyChanged
{
    private ShortcutService? _service;

    private ShortcutTips()
    {
    }

    public static ShortcutTips Shared { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string keyAndAction]
    {
        get
        {
            var split = (keyAndAction ?? string.Empty).Split('|', 2);
            var key = split[0];
            if (_service is { } service && split.Length == 2)
            {
                return service.Tip(key, split[1]);
            }

            return Localizer.Current?[key] ?? key;
        }
    }

    /// <summary>The shortcuts the tooltips name (the last shell created; one per running application).</summary>
    internal void Use(ShortcutService service)
    {
        if (ReferenceEquals(_service, service))
        {
            return;
        }

        _service = service;
        service.PropertyChanged += (_, _) => Raise();
        Raise();
    }

    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}
