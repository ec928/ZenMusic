using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Numerics;
using Windows.Foundation;
using Windows.UI;

namespace ZenMusic.UI;

/// <summary>
/// Lightweight 5-star interactive rating cell for virtualized track rows (supports 0.5–5.0★)
/// with automatic Light/Dark theme legibility.
/// </summary>
public sealed class StarRatingCell : Grid
{
    private const double StarWidth = 14.0;
    private static readonly SolidColorBrush DarkDimBrush = new(Color.FromArgb(52, 255, 255, 255));
    private static readonly SolidColorBrush DarkGoldBrush = new(Color.FromArgb(255, 255, 200, 59));
    private static readonly SolidColorBrush DarkHoverBrush = new(Color.FromArgb(220, 255, 222, 110));

    private static readonly SolidColorBrush LightDimBrush = new(Color.FromArgb(72, 96, 96, 96));
    private static readonly SolidColorBrush LightAmberBrush = new(Color.FromArgb(255, 217, 119, 6));
    private static readonly SolidColorBrush LightHoverBrush = new(Color.FromArgb(225, 180, 83, 9));

    private readonly TextBlock[] _bgs = new TextBlock[5];
    private readonly Border[] _shadowHosts = new Border[5];
    private readonly ContainerVisual?[] _shadowVisuals = new ContainerVisual?[5];
    private readonly TextBlock[] _fills = new TextBlock[5];
    private readonly Grid[] _fillHosts = new Grid[5];
    private double? _hoverValue;
    private bool _forceDarkPalette;
    private bool _dropShadow;

    /// <summary>Adds a tight per-glyph dark drop shadow behind each star for legibility over bright album art.</summary>
    public bool DropShadow
    {
        get => _dropShadow;
        set
        {
            if (_dropShadow == value) return;
            _dropShadow = value;
            if (value) EnsureStarShadows();
            UpdateVisuals();
        }
    }

    public bool ForceDarkPalette
    {
        get => _forceDarkPalette;
        set
        {
            if (_forceDarkPalette == value) return;
            _forceDarkPalette = value;
            UpdateVisuals();
        }
    }

    private static readonly SolidColorBrush DarkQuietBrush = new(Color.FromArgb(228, 250, 198, 62));
    private static readonly SolidColorBrush LightQuietBrush = new(Color.FromArgb(232, 217, 119, 6));
    private bool _quiet;
    private bool _hideUnratedWhenIdle;
    private bool _isRowHovered;

    /// <summary>Slightly softened fill for dense lists; full colour returns while the pointer is over the cell.</summary>
    public bool Quiet
    {
        get => _quiet;
        set
        {
            if (_quiet == value) return;
            _quiet = value;
            UpdateVisuals();
        }
    }

    /// <summary>Hides empty background star slots when idle so unrated rows stay clean and rated counts pop.</summary>
    public bool HideUnratedWhenIdle
    {
        get => _hideUnratedWhenIdle;
        set
        {
            if (_hideUnratedWhenIdle == value) return;
            _hideUnratedWhenIdle = value;
            UpdateVisuals();
        }
    }

    public bool IsRowHovered
    {
        get => _isRowHovered;
        set
        {
            if (_isRowHovered == value) return;
            _isRowHovered = value;
            UpdateVisuals();
        }
    }

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(
            nameof(Value),
            typeof(double?),
            typeof(StarRatingCell),
            new PropertyMetadata(null, (d, _) => ((StarRatingCell)d).UpdateVisuals()));

    public double? Value
    {
        get => (double?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public event EventHandler<double?>? RatingSelected;

    public StarRatingCell()
    {
        Width = StarWidth * 5;
        Height = 24;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        for (int i = 0; i < 5; i++)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(StarWidth) });

            var bgWrap = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var shadowHost = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            var bg = new TextBlock
            {
                Text = "★",
                FontSize = 12,
                Foreground = DarkDimBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            // Screen readers get one "Rating" name for the cell, not ten star glyphs.
            AutomationProperties.SetAccessibilityView(bg, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            bgWrap.Children.Add(shadowHost);
            bgWrap.Children.Add(bg);
            SetColumn(bgWrap, i);
            Children.Add(bgWrap);
            _shadowHosts[i] = shadowHost;
            _bgs[i] = bg;

            var fill = new TextBlock
            {
                Text = "★",
                FontSize = 12,
                Foreground = DarkGoldBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            // Clip the full-column host rather than the centered TextBlock so x = StarWidth * 0.5
            // bisects the star glyph instead of clipping ~70% of its intrinsic text width.
            var fillHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            AutomationProperties.SetAccessibilityView(fill, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            fillHost.Children.Add(fill);
            SetColumn(fillHost, i);
            Children.Add(fillHost);
            _fills[i] = fill;
            _fillHosts[i] = fillHost;
        }

        PointerPressed += StarRatingCell_PointerPressed;
        PointerMoved += StarRatingCell_PointerMoved;
        PointerExited += StarRatingCell_PointerExited;
        Loaded += (_, _) => UpdateVisuals();
        ActualThemeChanged += (_, _) => UpdateVisuals();
    }

    private double ComputeRatingAtX(double x)
    {
        int slot = Math.Clamp((int)(x / StarWidth), 0, 4);
        bool half = (x - slot * StarWidth) < (StarWidth * 0.5);
        return slot + (half ? 0.5 : 1.0);
    }

    private void StarRatingCell_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        double hovered = ComputeRatingAtX(e.GetCurrentPoint(this).Position.X);
        if (!Nullable.Equals(_hoverValue, hovered))
        {
            _hoverValue = hovered;
            UpdateVisuals();
        }
    }

    private void StarRatingCell_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_hoverValue != null)
        {
            _hoverValue = null;
            UpdateVisuals();
        }
    }

    private void StarRatingCell_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;
        double clicked = ComputeRatingAtX(pt.Position.X);
        double? next = Nullable.Equals(Value, clicked) ? null : clicked;
        _hoverValue = null;
        RatingSelected?.Invoke(this, next);
    }

    private void EnsureStarShadows()
    {
        for (int i = 0; i < 5; i++)
        {
            if (_shadowVisuals[i] != null) continue;
            try
            {
                var host = _shadowHosts[i];
                var text = _bgs[i];
                var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
                var container = compositor.CreateContainerVisual();

                var tightShadow = compositor.CreateDropShadow();
                tightShadow.Color = Color.FromArgb(245, 0, 0, 0);
                tightShadow.BlurRadius = 2.6f;
                tightShadow.Offset = new Vector3(0f, 0.5f, 0f);
                tightShadow.Mask = text.GetAlphaMask();
                var tightSprite = compositor.CreateSpriteVisual();
                tightSprite.Shadow = tightShadow;

                var softShadow = compositor.CreateDropShadow();
                softShadow.Color = Color.FromArgb(175, 0, 0, 0);
                softShadow.BlurRadius = 5.5f;
                softShadow.Offset = new Vector3(0f, 1.5f, 0f);
                softShadow.Mask = text.GetAlphaMask();
                var softSprite = compositor.CreateSpriteVisual();
                softSprite.Shadow = softShadow;

                container.Children.InsertAtTop(softSprite);
                container.Children.InsertAtTop(tightSprite);

                void SyncSize(double w, double h)
                {
                    if (w <= 0 || h <= 0) return;
                    var sz = new Vector2((float)w, (float)h);
                    tightSprite.Size = sz;
                    softSprite.Size = sz;
                }

                SyncSize(text.ActualWidth, text.ActualHeight);
                text.SizeChanged += (_, e) => SyncSize(e.NewSize.Width, e.NewSize.Height);

                ElementCompositionPreview.SetElementChildVisual(host, container);
                _shadowVisuals[i] = container;
            }
            catch { }
        }
    }

    private void UpdateVisuals()
    {
        bool useDark = _forceDarkPalette || ActualTheme != ElementTheme.Light;
        var dim = useDark ? DarkDimBrush : LightDimBrush;
        var active = useDark ? DarkGoldBrush : LightAmberBrush;
        var hover = useDark ? DarkHoverBrush : LightHoverBrush;

        AutomationProperties.SetName(this, Value is double v && v > 0
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "Rating {0:0.#} stars", v)
            : "Not rated");

        double r = _hoverValue ?? Value ?? 0;
        bool hideEmpty = _hideUnratedWhenIdle && r <= 0 && !_isRowHovered && !_hoverValue.HasValue;
        var brush = _hoverValue.HasValue ? hover
            : (_quiet && !_isRowHovered) ? (useDark ? DarkQuietBrush : LightQuietBrush)
            : active;
        for (int i = 0; i < 5; i++)
        {
            _bgs[i].Foreground = dim;
            _bgs[i].Visibility = hideEmpty ? Visibility.Collapsed : Visibility.Visible;
            _fills[i].Foreground = brush;
            double threshold = i + 1;
            bool hasFill = r >= threshold - 0.5;
            if (r >= threshold)
            {
                _fillHosts[i].Visibility = Visibility.Visible;
                _fillHosts[i].Clip = null;
            }
            else if (r >= threshold - 0.5)
            {
                _fillHosts[i].Visibility = Visibility.Visible;
                _fillHosts[i].Clip = new RectangleGeometry { Rect = new Rect(0, 0, StarWidth * 0.5, Height) };
            }
            else
            {
                _fillHosts[i].Visibility = Visibility.Collapsed;
                _fillHosts[i].Clip = null;
            }
            if (_shadowVisuals[i] is { } sv)
                sv.Opacity = (_dropShadow && !hideEmpty) ? (hasFill ? 1f : 0.45f) : 0f;
        }
    }
}
