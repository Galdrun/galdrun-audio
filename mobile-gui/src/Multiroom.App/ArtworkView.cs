using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Multiroom.App.Api;

namespace Multiroom.App;

public sealed class ArtworkView : Border
{
    public static readonly StyledProperty<string?> ReferenceProperty = AvaloniaProperty.Register<ArtworkView, string?>(nameof(Reference));
    public static readonly StyledProperty<ArtworkCache?> CacheProperty = AvaloniaProperty.Register<ArtworkView, ArtworkCache?>(nameof(Cache));
    // The item's artworkId (server phase 40).
    public string? Reference { get => GetValue(ReferenceProperty); set => SetValue(ReferenceProperty, value); }
    public ArtworkCache? Cache { get => GetValue(CacheProperty); set => SetValue(CacheProperty, value); }
    // The next picture fades in over the one shown, which stays until it has loaded (Now Playing's cover);
    // otherwise the placeholder shows while it loads.
    public static readonly StyledProperty<bool> CrossfadeProperty = AvaloniaProperty.Register<ArtworkView, bool>(nameof(Crossfade));
    public bool Crossfade { get => GetValue(CrossfadeProperty); set => SetValue(CrossfadeProperty, value); }
    // Nothing but its background while the picture loads; the placeholder only when there is none (a page's large
    // cover: the record's green centre, drawn that large, flashed like a big play button before the cover came).
    public static readonly StyledProperty<bool> PlainWhileLoadingProperty = AvaloniaProperty.Register<ArtworkView, bool>(nameof(PlainWhileLoading));
    public bool PlainWhileLoading { get => GetValue(PlainWhileLoadingProperty); set => SetValue(PlainWhileLoadingProperty, value); }
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(400);
    private static readonly IBrush Empty = Brush.Parse("#303C36");
    private CancellationTokenSource? _load;
    // A picture asked for while a list scrolls waits this long; one asked again meanwhile is not loaded at all.
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(150);
    private long _swapped;
    private bool _settle;
    // What is shown, newest last: during a crossfade, the pictures fading out beneath the new one.
    private readonly Grid _layers = new();
    private bool _attached;
    // Defaults, not local values: a style can square the corners (NowPlayingView's phone layout), and a size
    // set in a control template (the queue's rows) wins over them.
    static ArtworkView()
    {
        CornerRadiusProperty.OverrideDefaultValue<ArtworkView>(new CornerRadius(8));
        WidthProperty.OverrideDefaultValue<ArtworkView>(64);
        HeightProperty.OverrideDefaultValue<ArtworkView>(64);
    }
    public ArtworkView()
    {
        ClipToBounds = true;
        Background = Empty; Child = _layers; Show(Placeholder());
        AttachedToVisualTree += (_, _) => { _attached = true; if (Cache is { } cache) cache.Found += OnFound; Load(); };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false; if (Cache is { } cache) cache.Found -= OnFound; Cancel(); Show(Placeholder());
            if (_image?.Source is Bitmap bitmap) { _image.Source = null; bitmap.Dispose(); }
        };
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CacheProperty)
        {
            if (change.OldValue is ArtworkCache old) old.Found -= OnFound;
            if (_attached && change.NewValue is ArtworkCache cache) cache.Found += OnFound;
        }
        if (change.Property == ReferenceProperty && change.OldValue is string && change.NewValue is string)
        {
            // Another picture again so soon: a row of a list scrolling past. Its picture loads once it stays.
            var now = Environment.TickCount64;
            _settle = now - _swapped < SettleTime.TotalMilliseconds;
            _swapped = now;
        }
        if (change.Property == ReferenceProperty || change.Property == CacheProperty) Load();
    }
    // The server found this view's picture (artwork.changed): it is asked again.
    private void OnFound(string id)
    {
        if (id == Reference) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (id == Reference) Load(); });
    }
    // One per view, reused: a list recycling its rows shows it on every scroll, and building it each time stuttered.
    // A crossfade lays a new one over the picture shown, so it builds its own.
    private Control? _placeholder;
    private Control Placeholder() => Crossfade ? CreatePlaceholder() : _placeholder ??= CreatePlaceholder();
    private static Control CreatePlaceholder()
    {
        var record = new Grid { Width = 160, Height = 160 };
        record.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Fill = Brush.Parse("#202C27"), Stroke = Brush.Parse("#617568"), StrokeThickness = 2 });
        foreach (var size in new[] { 124, 100 })
            record.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = size, Height = size, Stroke = Brush.Parse("#405449"), StrokeThickness = 1,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        record.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 64, Height = 64, Fill = Brush.Parse("#CBEC97"),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        record.Children.Add(new TextBlock { Text = "♪", FontSize = 42, Foreground = Brush.Parse("#202C27"),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        // Opaque, so it covers a picture it fades in over.
        return new Border { Tag = nameof(Placeholder), Background = Empty, Child =new Viewbox { Margin = new Thickness(12), Child = new Border { Padding = new Thickness(24), Child = record } } };
    }
    // Rows of a list (no crossfade) keep their placeholder, plain panel and image, and only which one shows changes:
    // adding and removing them styled them anew for every row a list scrolled past.
    private Image? _image;
    private Panel? _plain;
    private void ShowStill(Control content)
    {
        if (!_layers.Children.Contains(content)) _layers.Children.Add(content);
        foreach (var layer in _layers.Children) layer.IsVisible = ReferenceEquals(layer, content);
    }
    private void ShowPicture(Bitmap bitmap)
    {
        if (Crossfade) { Show(new Image { Source = bitmap, Stretch = Stretch.UniformToFill }); return; }
        var image = _image ??= new Image { Stretch = Stretch.UniformToFill };
        var old = image.Source as Bitmap;
        image.Source = bitmap;
        ShowStill(image);
        if (!ReferenceEquals(old, bitmap)) old?.Dispose();
    }
    private void Show(Control content)
    {
        if (!Crossfade) { ShowStill(content); return; }
        if (content.Tag is nameof(Placeholder) && _layers.Children.Count > 0 && _layers.Children[^1].Tag is nameof(Placeholder)) return;
        if (!Crossfade || !_attached || _layers.Children.Count == 0)
        {
            while (_layers.Children.Count > 0) Remove(_layers.Children[0]);
            _layers.Children.Add(content);
            return;
        }
        content.Opacity = 0;
        content.Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = FadeTime }];
        _layers.Children.Add(content);
        content.Opacity = 1;
        // Once it covers them, what it faded in over goes (unless something newer replaced it all meanwhile).
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { while (_layers.Children.IndexOf(content) > 0) Remove(_layers.Children[0]); }, FadeTime);
    }
    private void Remove(Control layer)
    {
        _layers.Children.Remove(layer);
        if (layer is Image { Source: Bitmap bitmap }) bitmap.Dispose();
    }
    private void Cancel() { _load?.Cancel(); _load?.Dispose(); _load = null; }
    private async void Load()
    {
        Cancel();
        if (!Crossfade) Show(PlainWhileLoading && _attached && Reference is not null && Cache is not null ? _plain ??= new Panel() : Placeholder());
        if (!_attached || Reference is not { } reference || Cache is not { } cache) { if (Crossfade) Show(Placeholder()); return; }
        _load = new(); var token = _load.Token;
        var settle = _settle; _settle = false;
        try
        {
            if (settle) await Task.Delay(SettleTime, token);
            // Fetched at the size it is drawn (in device pixels), so a list row never decodes a 1200 px cover.
            var pixels = (double.IsFinite(Width) ? Width : 256) * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
            var bytes = await cache.GetAsync(reference, ArtworkCache.SizeFor(pixels), token);
            var decodeWidth = Math.Clamp((int)Math.Ceiling(pixels), 64, 1024);
            var bitmap = await Task.Run(() => { using var stream = new MemoryStream(bytes); return Bitmap.DecodeToWidth(stream, decodeWidth); }, token);
            if (token.IsCancellationRequested) { bitmap.Dispose(); return; }
            ShowPicture(bitmap);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or HttpRequestException or ApiException or ArgumentException or InvalidOperationException)
        { if (!token.IsCancellationRequested) Show(Placeholder()); }
    }
}
