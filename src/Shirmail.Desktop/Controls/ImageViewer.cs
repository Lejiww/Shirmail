// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// An image shown to be looked at: whole in its frame when it opens, then zoomed (wheel, + and -, double-click),
/// moved (drag, arrow keys) and turned a quarter at a time. The zoom is measured against the original image:
/// 100 % shows one pixel of the image on one pixel of the screen.
/// </summary>
public sealed class ImageViewer : Control
{
    public const double MinZoom = 0.02;
    public const double MaxZoom = 32;

    /// <summary>One notch of the wheel, or one press of + or -.</summary>
    public const double Step = 1.25;

    private const double KeyPan = 48;

    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<ImageViewer, Bitmap?>(nameof(Source));

    /// <summary>Size in pixels of the original image (the source may be decoded smaller).</summary>
    public static readonly StyledProperty<PixelSize> OriginalSizeProperty = AvaloniaProperty.Register<ImageViewer, PixelSize>(nameof(OriginalSize));

    public static readonly DirectProperty<ImageViewer, double> ZoomProperty =
        AvaloniaProperty.RegisterDirect<ImageViewer, double>(nameof(Zoom), v => v.Zoom);

    public static readonly DirectProperty<ImageViewer, bool> IsFittedProperty =
        AvaloniaProperty.RegisterDirect<ImageViewer, bool>(nameof(IsFitted), v => v.IsFitted);

    public static readonly DirectProperty<ImageViewer, int> RotationProperty =
        AvaloniaProperty.RegisterDirect<ImageViewer, int>(nameof(Rotation), v => v.Rotation);

    private double _zoom = 1;
    private bool _isFitted = true;
    private int _rotation;
    private Vector _offset;
    private Point? _dragFrom;
    private Cursor? _grab;

    static ImageViewer()
    {
        FocusableProperty.OverrideDefaultValue<ImageViewer>(true);
        ClipToBoundsProperty.OverrideDefaultValue<ImageViewer>(true);
        AffectsRender<ImageViewer>(SourceProperty);
    }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public PixelSize OriginalSize
    {
        get => GetValue(OriginalSizeProperty);
        set => SetValue(OriginalSizeProperty, value);
    }

    /// <summary>1: one pixel of the original image on one pixel of the screen.</summary>
    public double Zoom
    {
        get => _zoom;
        private set => SetAndRaise(ZoomProperty, ref _zoom, value);
    }

    /// <summary>The image follows the size of its frame, whole, never enlarged past 100 %.</summary>
    public bool IsFitted
    {
        get => _isFitted;
        private set => SetAndRaise(IsFittedProperty, ref _isFitted, value);
    }

    /// <summary>Quarter turns clockwise, in degrees: 0, 90, 180 or 270.</summary>
    public int Rotation
    {
        get => _rotation;
        private set => SetAndRaise(RotationProperty, ref _rotation, value);
    }

    /// <summary>The image can be moved: it is larger than its frame.</summary>
    public bool CanPan
    {
        get
        {
            var shown = Shown();
            return shown.Width > Bounds.Width + 0.5 || shown.Height > Bounds.Height + 0.5;
        }
    }

    public void ZoomIn() => ZoomAt(Zoom * Step, Center);

    public void ZoomOut() => ZoomAt(Zoom / Step, Center);

    /// <summary>The whole image in its frame, and it stays so when the frame changes size.</summary>
    public void Fit()
    {
        IsFitted = true;
        _offset = default;
        Zoom = FitZoom();
        Refresh();
    }

    /// <summary>One pixel of the image on one pixel of the screen, around the middle of the frame.</summary>
    public void ShowActualSize() => ZoomAt(1, Center);

    public void RotateClockwise()
    {
        Rotation = (Rotation + 90) % 360;
        _offset = default;
        if (IsFitted)
        {
            Zoom = FitZoom();
        }

        Refresh();
    }

    /// <summary>Zooms to <paramref name="zoom"/>, keeping the point of the image under <paramref name="anchor"/> where it is.</summary>
    public void ZoomAt(double zoom, Point anchor)
    {
        if (OriginalSize.Width <= 0)
        {
            return;
        }

        var next = Math.Clamp(zoom, Math.Min(MinZoom, FitZoom()), MaxZoom);
        var ratio = next / Zoom;
        var fromCenter = anchor - Center - _offset;
        _offset += fromCenter - (fromCenter * ratio);
        IsFitted = false;
        Zoom = next;
        Refresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty || change.Property == OriginalSizeProperty)
        {
            Rotation = 0;
            Fit();
        }
        else if (change.Property == BoundsProperty)
        {
            if (IsFitted)
            {
                Zoom = FitZoom();
            }

            Refresh();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Source is not { } source)
        {
            return;
        }

        var shown = Shown();
        // Drawn upright at the size it has once turned, then turned around the middle of the frame.
        var upright = Rotation % 180 == 0 ? shown : new Size(shown.Height, shown.Width);
        var middle = Center + _offset;
        var turn = Matrix.CreateTranslation(-middle.X, -middle.Y) * Matrix.CreateRotation(Rotation * Math.PI / 180)
                   * Matrix.CreateTranslation(middle.X, middle.Y);
        using (context.PushTransform(turn))
        {
            var target = new Rect(middle.X - (upright.Width / 2), middle.Y - (upright.Height / 2), upright.Width, upright.Height);
            context.DrawImage(source, new Rect(source.Size), target);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Source is null || e.Delta.Y == 0)
        {
            return;
        }

        ZoomAt(e.Delta.Y > 0 ? Zoom * Math.Pow(Step, e.Delta.Y) : Zoom / Math.Pow(Step, -e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        if (e.ClickCount == 2)
        {
            // Double-click: from the whole image to its real size at that place, and back.
            if (IsFitted && FitZoom() < 1)
            {
                ZoomAt(1, e.GetPosition(this));
            }
            else
            {
                Fit();
            }

            e.Handled = true;
            return;
        }

        if (CanPan)
        {
            _dragFrom = e.GetPosition(this);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is { } from)
        {
            var at = e.GetPosition(this);
            Pan(at - from);
            _dragFrom = at;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is not null)
        {
            _dragFrom = null;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragFrom = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Add or Key.OemPlus:
                ZoomIn();
                break;
            case Key.Subtract or Key.OemMinus:
                ZoomOut();
                break;
            case Key.D0 or Key.NumPad0:
                Fit();
                break;
            case Key.D1 or Key.NumPad1:
                ShowActualSize();
                break;
            case Key.R:
                RotateClockwise();
                break;
            case Key.Left when CanPan:
                Pan(new Vector(KeyPan, 0));
                break;
            case Key.Right when CanPan:
                Pan(new Vector(-KeyPan, 0));
                break;
            case Key.Up when CanPan:
                Pan(new Vector(0, KeyPan));
                break;
            case Key.Down when CanPan:
                Pan(new Vector(0, -KeyPan));
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private Point Center => new(Bounds.Width / 2, Bounds.Height / 2);

    private double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>The size of the image on the screen once turned, in device-independent pixels.</summary>
    private Size Shown()
    {
        var width = OriginalSize.Width * Zoom / Scaling;
        var height = OriginalSize.Height * Zoom / Scaling;
        return Rotation % 180 == 0 ? new Size(width, height) : new Size(height, width);
    }

    /// <summary>The zoom that shows the whole image in its frame, never above 100 %.</summary>
    private double FitZoom()
    {
        if (OriginalSize.Width <= 0 || OriginalSize.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return 1;
        }

        var (width, height) = Rotation % 180 == 0 ? (OriginalSize.Width, OriginalSize.Height) : (OriginalSize.Height, OriginalSize.Width);
        return Math.Min(1, Math.Min(Bounds.Width * Scaling / width, Bounds.Height * Scaling / height));
    }

    private void Pan(Vector by)
    {
        _offset += by;
        Refresh();
    }

    /// <summary>Keeps the image over its frame (no empty band beside a larger image), then draws it again.</summary>
    private void Refresh()
    {
        var shown = Shown();
        var roomX = Math.Max(0, (shown.Width - Bounds.Width) / 2);
        var roomY = Math.Max(0, (shown.Height - Bounds.Height) / 2);
        _offset = new Vector(Math.Clamp(_offset.X, -roomX, roomX), Math.Clamp(_offset.Y, -roomY, roomY));
        Cursor = CanPan ? _grab ??= new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
        InvalidateVisual();
    }
}
