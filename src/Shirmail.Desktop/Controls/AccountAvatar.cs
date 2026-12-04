// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// The round picture in front of an account's name: its letter on its colour, or an image
/// filling the circle (photo, image chosen by the user), or a logo inset on a light disc (icon of the
/// domain, which must not be cut). Its size is the control's width and height.
/// </summary>
public sealed class AccountAvatar : Panel
{
    public static readonly StyledProperty<string?> InitialProperty = AvaloniaProperty.Register<AccountAvatar, string?>(nameof(Initial));

    public static readonly StyledProperty<string?> BrushKeyProperty = AvaloniaProperty.Register<AccountAvatar, string?>(nameof(BrushKey));

    public static readonly StyledProperty<IImage?> PictureProperty = AvaloniaProperty.Register<AccountAvatar, IImage?>(nameof(Picture));

    /// <summary>The picture is a logo: shown whole, inset on a light disc.</summary>
    public static readonly StyledProperty<bool> IsLogoProperty = AvaloniaProperty.Register<AccountAvatar, bool>(nameof(IsLogo));

    public static readonly StyledProperty<double> FontSizeProperty = TextBlock.FontSizeProperty.AddOwner<AccountAvatar>();

    private readonly Border _letterDisc = new() { CornerRadius = new CornerRadius(999) };
    private readonly TextBlock _letter = new() { FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _pictureDisc = new() { CornerRadius = new CornerRadius(999), ClipToBounds = true, IsVisible = false };
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };

    public AccountAvatar()
    {
        _letterDisc.Child = _letter;
        _pictureDisc.Child = _image;
        ThemeBrush.SetBackground(_pictureDisc, "Brush.Avatar.Logo");

        // A thin edge keeps the light disc of a logo visible on a light surface.
        _pictureDisc.Bind(Border.BorderBrushProperty, _pictureDisc.GetResourceObservable("Brush.Border"));
        Children.Add(_letterDisc);
        Children.Add(_pictureDisc);
        RenderOptions.SetBitmapInterpolationMode(_image, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
    }

    public string? Initial
    {
        get => GetValue(InitialProperty);
        set => SetValue(InitialProperty, value);
    }

    public string? BrushKey
    {
        get => GetValue(BrushKeyProperty);
        set => SetValue(BrushKeyProperty, value);
    }

    public IImage? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public bool IsLogo
    {
        get => GetValue(IsLogoProperty);
        set => SetValue(IsLogoProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InitialProperty)
        {
            _letter.Text = Initial;
        }
        else if (change.Property == BrushKeyProperty && BrushKey is { Length: > 0 } key)
        {
            ThemeBrush.SetBackground(_letterDisc, key);
            ThemeBrush.SetForeground(_letter, key + ".Foreground");
        }
        else if (change.Property == FontSizeProperty)
        {
            _letter.FontSize = FontSize;
        }
        else if (change.Property == PictureProperty || change.Property == IsLogoProperty || change.Property == BoundsProperty)
        {
            _image.Source = Picture;
            _image.Stretch = IsLogo ? Stretch.Uniform : Stretch.UniformToFill;
            var inset = IsLogo ? Math.Max(2, Bounds.Width * 0.16) : 0;
            _image.Margin = new Thickness(inset);
            _pictureDisc.BorderThickness = new Thickness(IsLogo ? 1 : 0);
            _pictureDisc.IsVisible = Picture is not null;
            _letterDisc.IsVisible = Picture is null;
        }
    }
}
