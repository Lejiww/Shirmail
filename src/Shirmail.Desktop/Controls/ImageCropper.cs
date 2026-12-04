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
/// Square cropping of an image for an account picture: the image always covers the frame,
/// the circle shows what the navigation will show. Drag or arrow keys move it, the wheel, + and - zoom.
/// </summary>
public sealed class ImageCropper : Control
{
    public const double MaxZoom = 5;

    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<ImageCropper, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<ImageCropper, double>(nameof(Zoom), 1, coerce: (_, value) => Math.Clamp(double.IsFinite(value) ? value : 1, 1, MaxZoom));

    private Vector _offset;
    private Point? _dragFrom;

    static ImageCropper()
    {
        FocusableProperty.OverrideDefaultValue<ImageCropper>(true);
        AffectsRender<ImageCropper>(SourceProperty, ZoomProperty);
    }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>1: the image just covers the frame; up to <see cref="MaxZoom"/>.</summary>
    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    /// <summary>The part inside the frame, as a square PNG of <paramref name="size"/> pixels.</summary>
    public byte[]? Export(int size = 256)
    {
        if (Source is null || Bounds.Width <= 0)
        {
            return null;
        }

        var shown = Frame(Bounds.Size);
        if (shown.Width <= 0)
        {
            return null;
        }

        // The circle shown becomes the whole picture: no margin around it, the offset at the picture's scale.
        using var target = new RenderTargetBitmap(new PixelSize(size, size));
        using (var context = target.CreateDrawingContext())
        {
            DrawImage(context, new Rect(0, 0, size, size), size / shown.Width);
        }

        using var stream = new MemoryStream();
        target.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var frame = Frame(Bounds.Size);
        if (Source is null || frame.Width <= 0)
        {
            return;
        }

        using (context.PushClip(new Rect(Bounds.Size)))
        {
            DrawImage(context, frame, 1);
        }

        // Outside the circle: dimmed; the circle: a thin light ring.
        var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(Bounds.Size)), new EllipseGeometry(frame));
        context.DrawGeometry(Resource("Brush.Surface.Overlay"), null, outside);
        context.DrawEllipse(null, new Pen(Resource("Brush.Avatar.Logo"), 2), frame.Center, frame.Width / 2, frame.Height / 2);
        if (IsFocused)
        {
            context.DrawRectangle(null, new Pen(Resource("Brush.Primary"), 2), new Rect(Bounds.Size).Deflate(1));
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            _offset = default;
            Zoom = 1;
        }
        else if (change.Property == ZoomProperty || change.Property == BoundsProperty)
        {
            Clamp();
        }
        else if (change.Property == IsFocusedProperty)
        {
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragFrom = e.GetPosition(this);
        e.Pointer.Capture(this);
        Focus();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from)
        {
            return;
        }

        var position = e.GetPosition(this);
        Move(position - from);
        _dragFrom = position;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragFrom = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y != 0)
        {
            Zoom *= e.Delta.Y > 0 ? 1.1 : 1 / 1.1;
        }
        else if (e.Delta.X != 0)
        {
            // A sideways scroll (touchpad, tilted wheel) moves the image, it does not zoom.
            Move(new Vector(e.Delta.X * WheelStep, 0));
        }

        e.Handled = true;
    }

    private const double WheelStep = 20;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        const double step = 10;
        switch (e.Key)
        {
            case Key.Left: Move(new Vector(step, 0)); break;
            case Key.Right: Move(new Vector(-step, 0)); break;
            case Key.Up: Move(new Vector(0, step)); break;
            case Key.Down: Move(new Vector(0, -step)); break;
            case Key.Add or Key.OemPlus: Zoom *= 1.1; break;
            case Key.Subtract or Key.OemMinus: Zoom /= 1.1; break;
            default: return;
        }

        e.Handled = true;
    }

    /// <summary>The square kept: centred, with a small margin around it.</summary>
    private static Rect Frame(Size size)
    {
        var side = Math.Max(0, Math.Min(size.Width, size.Height) - 16);
        return new Rect((size.Width - side) / 2, (size.Height - side) / 2, side, side);
    }

    /// <summary>Scale of the image at zoom 1: it just covers the frame.</summary>
    private double CoverScale(Rect frame) => Source is { } source
        ? Math.Max(frame.Width / source.Size.Width, frame.Height / source.Size.Height)
        : 1;

    private void DrawImage(DrawingContext context, Rect frame, double offsetScale)
    {
        var source = Source!;
        var scale = CoverScale(frame) * Zoom;
        var width = source.Size.Width * scale;
        var height = source.Size.Height * scale;
        var x = frame.Center.X - (width / 2) + (_offset.X * offsetScale);
        var y = frame.Center.Y - (height / 2) + (_offset.Y * offsetScale);
        context.DrawImage(source, new Rect(source.Size), new Rect(x, y, width, height));
    }

    private void Move(Vector delta)
    {
        _offset += delta;
        Clamp();
    }

    /// <summary>The image never leaves part of the frame empty.</summary>
    private void Clamp()
    {
        var frame = Frame(Bounds.Size);
        if (Source is { } source && frame.Width > 0)
        {
            var scale = CoverScale(frame) * Zoom;
            var maxX = Math.Max(0, ((source.Size.Width * scale) - frame.Width) / 2);
            var maxY = Math.Max(0, ((source.Size.Height * scale) - frame.Height) / 2);
            _offset = new Vector(Math.Clamp(_offset.X, -maxX, maxX), Math.Clamp(_offset.Y, -maxY, maxY));
        }

        InvalidateVisual();
    }

    private IBrush Resource(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Transparent;
}
