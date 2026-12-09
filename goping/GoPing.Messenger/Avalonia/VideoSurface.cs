using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace GoPing.Avalonia;

/// <summary>
/// Draws frames of a <see cref="NativeVideoPlayer"/>. Two modes:
/// an external player (<see cref="Player"/>, the media preview) or an internal
/// auto-managed one (<see cref="SourcePath"/>, inline chat previews that play
/// muted and looped while the tile is inside the viewport and are released
/// as soon as it leaves).
/// </summary>
public class VideoSurface : Control
{
    public static readonly StyledProperty<NativeVideoPlayer?> PlayerProperty =
        AvaloniaProperty.Register<VideoSurface, NativeVideoPlayer?>(nameof(Player));

    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<VideoSurface, string?>(nameof(SourcePath));

    public static readonly StyledProperty<bool> AutoPlayProperty =
        AvaloniaProperty.Register<VideoSurface, bool>(nameof(AutoPlay), true);

    public static readonly StyledProperty<bool> PlaybackEnabledProperty =
        AvaloniaProperty.Register<VideoSurface, bool>(nameof(PlaybackEnabled), true);

    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<VideoSurface, Stretch>(nameof(Stretch), Stretch.Uniform);

    /// <summary>Decoded frame width cap for the internal player (lower = cheaper).</summary>
    public static readonly StyledProperty<uint> DecodeWidthProperty =
        AvaloniaProperty.Register<VideoSurface, uint>(nameof(DecodeWidth), 480);

    private NativeVideoPlayer? _internalPlayer;
    private bool _inView;
    private string? _playingPath;
    private static readonly global::Avalonia.Media.Immutable.ImmutableSolidColorBrush DarkFallback =
        new(Color.FromRgb(0x18, 0x1C, 0x24));

    public NativeVideoPlayer? Player
    {
        get => GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>Local video file for the internal player (inline previews).</summary>
    public string? SourcePath
    {
        get => GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    public bool AutoPlay
    {
        get => GetValue(AutoPlayProperty);
        set => SetValue(AutoPlayProperty, value);
    }

    /// <summary>
    /// Gate for the internal (inline preview) player: false pauses and releases it,
    /// e.g. while the full media player overlay is open so its audio is not doubled.
    /// </summary>
    public bool PlaybackEnabled
    {
        get => GetValue(PlaybackEnabledProperty);
        set => SetValue(PlaybackEnabledProperty, value);
    }

    public Stretch Stretch
    {
        get => GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    public uint DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    private NativeVideoPlayer? ActivePlayer => Player ?? _internalPlayer;

    static VideoSurface()
    {
        AffectsRender<VideoSurface>(PlayerProperty, SourcePathProperty, StretchProperty);
        PlayerProperty.Changed.AddClassHandler<VideoSurface>((surface, _) => surface.OnPlayerChanged());
        SourcePathProperty.Changed.AddClassHandler<VideoSurface>((surface, _) => surface.UpdatePlayback());
        PlaybackEnabledProperty.Changed.AddClassHandler<VideoSurface>((surface, _) => surface.UpdatePlayback());
    }

    public VideoSurface()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            _inView = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            UpdatePlayback();
        };
    }

    private void OnPlayerChanged()
    {
        if (Player is not null)
        {
            Player.FrameInvalidated += InvalidateNow;
            Player.PlayStateChanged += OnExternalPlayStateChanged;
        }
        InvalidateNow();
    }

    private void OnExternalPlayStateChanged(bool _) => InvalidateNow();

    private void InvalidateNow() => InvalidateVisual();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdatePlayback();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ReleaseInternalPlayer();
    }

    private void UpdatePlayback()
    {
        if (Player is not null) return;
        string? path = SourcePath;
        if (_inView && PlaybackEnabled && this.GetVisualRoot() is not null
            && !string.IsNullOrWhiteSpace(path) && AutoPlay)
        {
            if (_internalPlayer is null)
            {
                _internalPlayer = new NativeVideoPlayer(maxDecodeWidth: DecodeWidth, muted: true) { Loop = true };
                _internalPlayer.FrameInvalidated += InvalidateNow;
            }
            // Switch media when SourcePath changes, not just when the player is idle:
            // otherwise swapping one looping background video for another keeps the old one.
            if (_playingPath != path || !_internalPlayer.IsPlaying)
            {
                _playingPath = path;
                _internalPlayer.Play(path);
            }
        }
        else
        {
            ReleaseInternalPlayer();
        }
    }

    private void ReleaseInternalPlayer()
    {
        if (_internalPlayer is null) return;
        _internalPlayer.FrameInvalidated -= InvalidateNow;
        _internalPlayer.Dispose();
        _internalPlayer = null;
        _playingPath = null;
        InvalidateVisual();
    }

    // A surface inside a vertically stretched StackPanel must report a real desired
    // size, otherwise the bubble collapses the video tile to zero width.
    protected override Size MeasureOverride(Size availableSize)
    {
        WriteableBitmap? bitmap = ActivePlayer?.Bitmap;
        double naturalWidth = bitmap?.PixelSize.Width ?? 320;
        double naturalHeight = bitmap?.PixelSize.Height ?? 180;

        double maxWidth = double.IsFinite(availableSize.Width) && availableSize.Width > 0
            ? availableSize.Width
            : naturalWidth;
        double maxHeight = double.IsFinite(availableSize.Height) && availableSize.Height > 0
            ? availableSize.Height
            : naturalHeight;

        double scale = Math.Min(Math.Min(maxWidth / naturalWidth, maxHeight / naturalHeight), 1);
        return new Size(Math.Max(1, naturalWidth * scale), Math.Max(1, naturalHeight * scale));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        WriteableBitmap? bitmap = ActivePlayer?.Bitmap;
        if (bitmap is null)
        {
            context.FillRectangle(DarkFallback, Bounds);
            return;
        }

        Rect dest = ComputeDestination(bitmap.PixelSize);
        context.DrawImage(bitmap, dest);
    }

    private Rect ComputeDestination(PixelSize size)
    {
        Rect bounds = new(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0 || size.Width == 0 || size.Height == 0)
            return bounds;

        double scaleX = bounds.Width / size.Width;
        double scaleY = bounds.Height / size.Height;
        return Stretch switch
        {
            Stretch.UniformToFill => Math.Max(scaleX, scaleY),
            Stretch.Fill => 0,
            _ => Math.Min(scaleX, scaleY),
        } switch
        {
            0 => bounds,
            double scale => Centered(bounds, size.Width * scale, size.Height * scale),
        };
    }

    private static Rect Centered(Rect bounds, double width, double height)
        => new(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height);
}
