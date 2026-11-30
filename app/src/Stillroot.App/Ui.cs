using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace Stillroot.App;

/// <summary>Motion follows the Windows setting "Animation effects": when it is off, values jump and pages cut.</summary>
public static class Motion
{
    private static readonly UISettings Settings = new();
    private static readonly Dictionary<object, Tween> Active = [];
    private static bool _hooked;

    public static bool Enabled
    {
        get
        {
            try
            {
                return Settings.AnimationsEnabled;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static NavigationTransitionInfo PageTransition =>
        Enabled ? new EntranceNavigationTransitionInfo() : new SuppressNavigationTransitionInfo();

    /// <summary>Eases a value from where it is to <paramref name="to"/>; one tween per key, the newest wins.</summary>
    public static void Animate(object key, double from, double to, Action<double> apply, int milliseconds = 500)
    {
        if (!Enabled || Math.Abs(to - from) < 1e-9)
        {
            Active.Remove(key);
            apply(to);
            return;
        }

        Active[key] = new Tween(from, to, apply, TimeSpan.FromMilliseconds(milliseconds));
        if (!_hooked)
        {
            CompositionTarget.Rendering += OnFrame;
            _hooked = true;
        }
    }

    /// <summary>A storyboard on a render transform (runs off the UI thread); skipped when motion is off.</summary>
    public static void To(DependencyObject target, string property, double to, int milliseconds = 500)
    {
        if (!Enabled)
        {
            target.SetValue(property switch
            {
                "ScaleX" => ScaleTransform.ScaleXProperty,
                "ScaleY" => ScaleTransform.ScaleYProperty,
                _ => UIElement.OpacityProperty,
            }, to);
            return;
        }

        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    /// <summary>Fades and lifts new content in; does nothing when motion is off.</summary>
    public static void Reveal(UIElement element)
    {
        if (!Enabled)
        {
            element.Opacity = 1;
            return;
        }

        element.Opacity = 0;
        To(element, "Opacity", 1, 350);
    }

    private static void OnFrame(object? sender, object e)
    {
        DateTime now = DateTime.UtcNow;
        foreach ((object key, Tween tween) in Active.ToList())
        {
            double progress = Math.Clamp((now - tween.Start) / tween.Duration, 0, 1);
            double eased = 1 - Math.Pow(1 - progress, 3);
            tween.Apply(tween.From + ((tween.To - tween.From) * eased));
            if (progress >= 1)
            {
                Active.Remove(key);
            }
        }

        if (Active.Count == 0)
        {
            CompositionTarget.Rendering -= OnFrame;
            _hooked = false;
        }
    }

    private sealed record Tween(double From, double To, Action<double> Apply, TimeSpan Duration)
    {
        public DateTime Start { get; } = DateTime.UtcNow;
    }
}

public static class Theme
{
    public static Brush Brush(string key, string fallbackKey = "TextFillColorPrimaryBrush")
    {
        var resources = Application.Current.Resources;
        if (resources.TryGetValue(key, out object? value) && value is Brush brush)
        {
            return brush;
        }

        return resources.TryGetValue(fallbackKey, out object? fallback) && fallback is Brush other
            ? other
            : new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }

    public static Brush Accent => Brush("AccentFillColorDefaultBrush");

    public static Brush Muted => Brush("TextFillColorSecondaryBrush");

    public static Brush Track => Brush("ControlStrongFillColorDisabledBrush", "ControlStrongFillColorDefaultBrush");

    public static Brush Success => Brush("SystemFillColorSuccessBrush");

    public static Brush Caution => Brush("SystemFillColorCautionBrush");

    public static Brush Critical => Brush("SystemFillColorCriticalBrush");

    /// <summary>Chart colours that read on light and dark themes.</summary>
    public static readonly Windows.UI.Color[] Palette =
    [
        Windows.UI.Color.FromArgb(255, 0x00, 0x78, 0xD4),
        Windows.UI.Color.FromArgb(255, 0x00, 0x99, 0xBC),
        Windows.UI.Color.FromArgb(255, 0x10, 0x89, 0x3E),
        Windows.UI.Color.FromArgb(255, 0xCA, 0x50, 0x10),
        Windows.UI.Color.FromArgb(255, 0x88, 0x17, 0x98),
        Windows.UI.Color.FromArgb(255, 0xC2, 0x39, 0xB3),
        Windows.UI.Color.FromArgb(255, 0x98, 0x6F, 0x0B),
        Windows.UI.Color.FromArgb(255, 0x7A, 0x75, 0x74),
    ];
}

/// <summary>A horizontal meter whose fill scales smoothly (a render transform, so it stays fluid).</summary>
public sealed class Meter
{
    private readonly ScaleTransform _scale = new() { ScaleX = 0 };
    private readonly Rectangle _fill;

    public Meter(double height = 6, Brush? fill = null)
    {
        Root = new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center };
        Root.Children.Add(new Rectangle { Fill = Theme.Track, RadiusX = height / 2, RadiusY = height / 2, Opacity = 0.5 });
        _fill = new Rectangle
        {
            Fill = fill ?? Theme.Accent,
            RadiusX = height / 2,
            RadiusY = height / 2,
            RenderTransform = _scale,
            RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
        };
        Root.Children.Add(_fill);
    }

    public Grid Root { get; }

    public double Value { get; private set; }

    public void Set(double fraction, Brush? fill = null)
    {
        Value = Math.Clamp(double.IsFinite(fraction) ? fraction : 0, 0, 1);
        if (fill is not null)
        {
            _fill.Fill = fill;
        }

        Motion.To(_scale, "ScaleX", Value);
    }
}

/// <summary>A ring gauge drawn with an ArcSegment; the sweep eases to each new value.</summary>
public sealed class Ring
{
    private readonly double _size;
    private readonly double _thickness;
    private readonly PathFigure _figure = new() { IsClosed = false, IsFilled = false };
    private readonly ArcSegment _arc = new() { SweepDirection = SweepDirection.Clockwise };
    private readonly Microsoft.UI.Xaml.Shapes.Path _path;
    private double _shown;

    public Ring(double size, double thickness)
    {
        _size = size;
        _thickness = thickness;
        Root = new Grid { Width = size, Height = size };
        Root.Children.Add(new Ellipse { Stroke = Theme.Track, StrokeThickness = thickness, Opacity = 0.45 });
        _figure.Segments.Add(_arc);
        var geometry = new PathGeometry();
        geometry.Figures.Add(_figure);
        _path = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Stroke = Theme.Accent,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        Root.Children.Add(_path);
        Draw(0);
    }

    public Grid Root { get; }

    public void Set(double fraction, Brush? stroke = null)
    {
        if (stroke is not null)
        {
            _path.Stroke = stroke;
        }

        Motion.Animate(this, _shown, Math.Clamp(fraction, 0, 1), Draw, 700);
    }

    private void Draw(double fraction)
    {
        _shown = fraction;
        double radius = (_size - _thickness) / 2;
        double center = _size / 2;
        double angle = Math.Min(fraction, 0.9999) * 2 * Math.PI;
        _figure.StartPoint = new Windows.Foundation.Point(center, center - radius);
        _arc.Size = new Windows.Foundation.Size(radius, radius);
        _arc.IsLargeArc = angle > Math.PI;
        _arc.Point = new Windows.Foundation.Point(center + (radius * Math.Sin(angle)), center - (radius * Math.Cos(angle)));
        _path.Opacity = fraction <= 0.0001 ? 0 : 1;
    }
}

public static class Ui
{
    public static TextBlock Text(string text, string? style = null, Brush? foreground = null, bool wrap = false)
    {
        var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        if (style is not null && Application.Current.Resources.TryGetValue(style, out object? value) && value is Style s)
        {
            block.Style = s;
        }

        if (foreground is not null)
        {
            block.Foreground = foreground;
        }

        if (wrap)
        {
            block.TextWrapping = TextWrapping.Wrap;
            block.TextTrimming = TextTrimming.None;
        }

        return block;
    }

    public static Border Card(UIElement child, Thickness? margin = null)
    {
        var border = new Border { Child = child };
        if (Application.Current.Resources.TryGetValue("CardStyle", out object? value) && value is Style style)
        {
            border.Style = style;
        }

        if (margin is { } m)
        {
            border.Margin = m;
        }

        return border;
    }

    public static FontIcon Icon(string glyph, double size = 16, Brush? foreground = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size };
        if (foreground is not null)
        {
            icon.Foreground = foreground;
        }

        return icon;
    }

    public static T Id<T>(this T element, string automationId, string? name = null)
        where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(element, automationId);
        if (name is not null)
        {
            AutomationProperties.SetName(element, name);
        }

        return element;
    }

    /// <summary>Opens Explorer with the item selected (a folder opens itself). Only existing absolute paths.</summary>
    public static string? RevealInExplorer(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path))
            {
                return "Not a full path.";
            }

            string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

            // Shell execute: the new process inherits none of our handles (engine pipes stay ours alone).
            var start = new ProcessStartInfo(explorer) { UseShellExecute = true };
            if (File.Exists(path))
            {
                start.Arguments = "/select,\"" + path + "\"";
            }
            else if (Directory.Exists(path))
            {
                start.Arguments = path.Length <= 3 ? "\"" + path + "\"" : "/select,\"" + path.TrimEnd('\\') + "\"";
            }
            else
            {
                return "It no longer exists.";
            }

            Process.Start(start)?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
