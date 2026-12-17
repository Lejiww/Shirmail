// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>One of the colours a palette is made of.</summary>
public enum PaletteField
{
    Background,
    Panels,
    Navigation,
    Text,
    SecondaryText,
    Accent,
    Selection,
}

/// <summary>A palette offered: its name and three swatches of each mode (background, panels, accent).</summary>
public sealed record PaletteOption(ColorPalette Palette, string Name, IReadOnlyList<IBrush> Light, IReadOnlyList<IBrush> Dark)
{
    public override string ToString() => Name;
}

/// <summary>A colour of the custom palette being edited: picked, or typed as <c>#RRGGBB</c>.</summary>
public sealed partial class PaletteColorRow : ObservableObject
{
    private readonly Action<PaletteField, string> _changed;
    private bool _showing;

    public PaletteColorRow(PaletteField field, string name, string value, Action<PaletteField, string> changed)
    {
        Field = field;
        Name = name;
        _changed = changed;
        Show(value);
    }

    public PaletteField Field { get; }

    public string Name { get; }

    [ObservableProperty]
    public partial Color Color { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    public partial string Hex { get; set; } = string.Empty;

    public bool IsValid => PaletteColors.IsColor(Hex?.Trim());

    /// <summary>Shows <paramref name="value"/> without counting it as a change.</summary>
    public void Show(string value)
    {
        _showing = true;
        Hex = value;
        Color = Color.Parse(value);
        _showing = false;
    }

    partial void OnColorChanged(Color value)
    {
        if (_showing)
        {
            return;
        }

        _showing = true;
        Hex = ThemePalettes.Hex(value);
        _showing = false;
        _changed(Field, Hex);
    }

    partial void OnHexChanged(string value)
    {
        if (_showing || !PaletteColors.IsColor(value?.Trim()))
        {
            return;
        }

        var hex = value!.Trim().ToUpperInvariant();
        _showing = true;
        Color = Color.Parse(hex);
        _showing = false;
        _changed(Field, hex);
    }
}

/// <summary>
/// Settings → Appearance → Colours: a palette chosen among the design's own, Ocean, Forest, Plum, or the user's, whose
/// seven colours per mode are picked or typed. The whole window shows the palette at once; Apply keeps it, Cancel (or
/// closing the settings) brings back the one in force, without touching any other setting. Pairs that cannot be read
/// well enough are named, with a fix; a palette is applied only once they read.
/// </summary>
public sealed partial class PaletteSettingsViewModel : ObservableObject
{
    private readonly AppearanceService _appearance;
    private readonly Func<UserPreferences> _saved;
    private readonly Action<Func<UserPreferences, UserPreferences>> _update;
    private readonly Localizer _localizer;
    private PaletteColors _light;
    private PaletteColors _dark;
    private bool _loading;

    public PaletteSettingsViewModel(AppearanceService appearance, Func<UserPreferences> saved, Action<Func<UserPreferences, UserPreferences>> update, Localizer localizer, bool darkShown)
    {
        _appearance = appearance;
        _saved = saved;
        _update = update;
        _localizer = localizer;
        Options = [.. Enum.GetValues<ColorPalette>().Select(Option)];
        Modes = [localizer["settings.palette.mode.light"], localizer["settings.palette.mode.dark"]];
        var current = saved();
        (_light, _dark) = current.CustomColors is { } custom ? (custom.Light, custom.Dark) : (StartColors(current.Palette, false), StartColors(current.Palette, true));
        _loading = true;
        Selected = Options.First(o => o.Palette == current.Palette);
        ModeIndex = darkShown ? 1 : 0;
        _loading = false;
        ShowRows();
    }

    public IReadOnlyList<PaletteOption> Options { get; }

    /// <summary>Light, Dark: which colours of the custom palette are edited.</summary>
    public IReadOnlyList<string> Modes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom), nameof(IsPending), nameof(CanApply), nameof(IsOriginal))]
    public partial PaletteOption Selected { get; set; }

    [ObservableProperty]
    public partial int ModeIndex { get; set; }

    public bool IsCustom => Selected.Palette == ColorPalette.Custom;

    public bool IsOriginal => Selected.Palette == ColorPalette.Original;

    public ObservableCollection<PaletteColorRow> Rows { get; } = [];

    public ObservableCollection<string> Problems { get; } = [];

    public bool HasProblems => Problems.Count > 0;

    /// <summary>Something shown is not in force yet.</summary>
    public bool IsPending => Pending() is var (palette, custom) && (palette != _saved().Palette || (palette == ColorPalette.Custom && custom != _saved().CustomColors));

    public bool CanApply => IsPending && !HasProblems && Rows.All(r => r.IsValid);

    /// <summary>The preferences as shown in the window: the saved ones with the palette being tried, when there is one.</summary>
    public UserPreferences Shown(UserPreferences saved) =>
        IsPending && Pending() is var (palette, custom) ? saved with { Palette = palette, CustomColors = custom ?? saved.CustomColors } : saved;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        var (palette, custom) = Pending();
        _update(p => p with { Palette = palette, CustomColors = custom ?? p.CustomColors });
        Notify();
    }

    /// <summary>Brings back the palette in force; the other settings stay as they are.</summary>
    [RelayCommand]
    public void Cancel()
    {
        var saved = _saved();
        _loading = true;
        Selected = Options.First(o => o.Palette == saved.Palette);
        if (saved.CustomColors is { } custom)
        {
            (_light, _dark) = (custom.Light, custom.Dark);
        }

        _loading = false;
        ShowRows();
        _appearance.Apply(saved);
        Notify();
    }

    /// <summary>Shirmail's own colours, tried at once; Apply keeps them.</summary>
    [RelayCommand]
    private void RestoreOriginal() => Selected = Options[0];

    /// <summary>The text, secondary text and accent moved until every pair reads; the surfaces do not change.</summary>
    [RelayCommand]
    private void FixContrast()
    {
        (_light, _dark) = (ThemePalettes.Fix(_light), ThemePalettes.Fix(_dark));
        ShowRows();
        Preview();
    }

    partial void OnSelectedChanged(PaletteOption value)
    {
        if (_loading)
        {
            return;
        }

        // A custom palette starts from the one chosen before, so that only what differs has to be set.
        if (value.Palette == ColorPalette.Custom && _saved().CustomColors is null)
        {
            var from = _saved().Palette;
            (_light, _dark) = (StartColors(from, false), StartColors(from, true));
        }

        ShowRows();
        Preview();
    }

    partial void OnModeIndexChanged(int value)
    {
        if (!_loading)
        {
            ShowRows();
        }
    }

    private (ColorPalette Palette, CustomPalette? Custom) Pending() =>
        (Selected.Palette, Selected.Palette == ColorPalette.Custom ? new CustomPalette(_light, _dark).Normalize() : null);

    private PaletteColors StartColors(ColorPalette palette, bool dark)
    {
        var colors = ThemePalettes.Builtin(palette, dark) ?? _appearance.OriginalColors(dark);
        return _saved().AccentColor is { } accent && PaletteColors.IsColor(accent) ? colors with { Accent = accent.ToUpperInvariant() } : colors;
    }

    private void ShowRows()
    {
        var colors = ModeIndex == 1 ? _dark : _light;
        string[] values = [.. colors.All];
        if (Rows.Count == 0)
        {
            foreach (var field in Enum.GetValues<PaletteField>())
            {
                Rows.Add(new PaletteColorRow(field, _localizer[$"palette.field.{field}"], values[(int)field], OnColorChanged));
            }
        }
        else
        {
            foreach (var row in Rows)
            {
                row.Show(values[(int)row.Field]);
            }
        }

        Check();
    }

    private void OnColorChanged(PaletteField field, string hex)
    {
        var colors = ModeIndex == 1 ? _dark : _light;
        colors = field switch
        {
            PaletteField.Background => colors with { Background = hex },
            PaletteField.Panels => colors with { Panels = hex },
            PaletteField.Navigation => colors with { Navigation = hex },
            PaletteField.Text => colors with { Text = hex },
            PaletteField.SecondaryText => colors with { SecondaryText = hex },
            PaletteField.Accent => colors with { Accent = hex },
            _ => colors with { Selection = hex },
        };
        if (ModeIndex == 1)
        {
            _dark = colors;
        }
        else
        {
            _light = colors;
        }

        Check();
        Preview();
    }

    // The pairs that read badly, in both modes of the palette being tried (the custom one; the others are made to read).
    private void Check()
    {
        Problems.Clear();
        if (IsCustom)
        {
            foreach (var (mode, colors) in new[] { (Modes[0], _light), (Modes[1], _dark) })
            {
                foreach (var problem in ThemePalettes.Check(colors))
                {
                    Problems.Add(_localizer.Format(
                        "settings.palette.problem",
                        ("mode", mode),
                        ("pair", _localizer[$"palette.pair.{problem.Pair}"]),
                        ("ratio", problem.Ratio.ToString("0.0", _localizer.Culture)),
                        ("required", problem.Required.ToString("0.0", _localizer.Culture))));
                }
            }
        }

        Notify();
    }

    private void Preview()
    {
        if (!_loading)
        {
            _appearance.Apply(Shown(_saved()));
            Notify();
        }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(CanApply));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private PaletteOption Option(ColorPalette palette)
    {
        IReadOnlyList<IBrush> Swatches(bool dark)
        {
            var colors = ThemePalettes.Builtin(palette, dark) ?? (palette == ColorPalette.Custom ? _saved().CustomColors is { } c ? dark ? c.Dark : c.Light : null : _appearance.OriginalColors(dark));
            return colors is null ? [] : [.. new[] { colors.Background, colors.Panels, colors.Accent }.Select(v => (IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(v)))];
        }

        return new PaletteOption(palette, _localizer[$"palette.{palette}"], Swatches(false), Swatches(true));
    }
}
