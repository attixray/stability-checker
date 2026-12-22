global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Input;
global using Avalonia.Layout;
global using Avalonia.Media;
global using Avalonia.Media.Imaging;
global using Avalonia.Threading;
global using static StabilityChecker.Desktop.UI;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls.Shapes;
using Avalonia.Media.Immutable;

namespace StabilityChecker.Desktop;

static class UI
{
    internal static bool Light;
    internal static string Accent = "#FF983F";
    internal static string Bg => Light ? "#F2F4F7" : "#131518";
    internal static string Bar => Light ? "#FFFFFF" : "#101215";
    internal static string Card => Light ? "#FFFFFF" : "#1E2126";
    internal static string Hover => Light ? "#E8ECF1" : "#2A2F36";
    internal static string Line => Light ? "#D6DBE3" : "#34383F";
    internal static string Fg => Light ? "#1C242E" : "#F3F4F7";
    internal static string Sub => Light ? "#4E5967" : "#ADB5C1";
    internal static string Quiet => Light ? "#667380" : "#959EAC";
    internal static string Good => Light ? "#09785B" : "#4ED7A1";
    internal static string Hot => Light ? "#BF373E" : "#FF7377";
    // Fixed semantics across every theme and user-selected accent.
    internal static string MinColor => Light ? "#155FCA" : "#62AEFF";
    internal static string MaxColor => Light ? "#C1293D" : "#FF7078";
    internal static string Ink => Light ? Darken(Accent) : Accent;
    static readonly FontFamily Font = new("Segoe UI");
    internal static string Darken(string hex)
    {
        var c = Color.Parse(hex);
        return new Color(255, (byte)(c.R * .62), (byte)(c.G * .56), (byte)(c.B * .56)).ToString();
    }
    internal static string Tint(string hex, byte opacity)
    {
        var c = Color.Parse(hex); return new Color(opacity, c.R, c.G, c.B).ToString();
    }
    internal static string Tone(string hex) => Light ? (hex == "#BEC3CB" ? "#5E6671" : Darken(hex)) : hex;
    internal static IBrush B(string s) => new ImmutableSolidColorBrush(Color.Parse(s));
    internal static TextBlock Text(string text, double size = 13, string? color = null, int weight = 400) =>
        new()
        {
            Text = text,
            Foreground = B(color ?? Fg),
            FontFamily = Font,
            FontSize = size,
            FontWeight = (FontWeight)weight,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    internal static StackPanel H(double space, params Control[] c)
    {
        var p = new StackPanel { Spacing = space, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var x in c) p.Children.Add(x); return p;
    }
    internal static StackPanel V(double space, params Control[] c)
    {
        var p = new StackPanel { Spacing = space, VerticalAlignment = VerticalAlignment.Center };
        foreach (var x in c) p.Children.Add(x); return p;
    }
    internal static Grid Col(string sizes, params Control[] children)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(sizes) };
        for (int i = 0; i < children.Length; i++) { Grid.SetColumn(children[i], i); g.Children.Add(children[i]); }
        return g;
    }
    internal static Grid Row(string sizes, params Control[] children)
    {
        var g = new Grid { RowDefinitions = new RowDefinitions(sizes) };
        for (int i = 0; i < children.Length; i++) { Grid.SetRow(children[i], i); g.Children.Add(children[i]); }
        return g;
    }
    internal static Border Box(Control? child = null, string? fill = null, double radius = 0, string? border = null, Thickness pad = default) =>
        new()
        {
            Child = child,
            Background = fill == null ? Brushes.Transparent : B(fill),
            CornerRadius = new(radius),
            BorderBrush = border == null ? null : B(border),
            BorderThickness = border == null ? default : new Thickness(1),
            Padding = pad
        };
    // The title bar, footer and modal scrim must stay inside the same outline.
    internal static Border WindowFrame(Control content, string fill, Thickness padding = default, bool square = false)
    {
        var frame = Box(content, fill, square ? 0 : 12, Line, padding);
        frame.ClipToBounds = true;
        return frame;
    }

    internal static void ConfigureWindow(Window window)
    {
        window.SystemDecorations = SystemDecorations.None;
        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        window.Background = Brushes.Transparent;
    }

    internal static Border Dot(string color, double n = 8) => new() { Background = B(color), CornerRadius = new(10), Width = n, Height = n, VerticalAlignment = VerticalAlignment.Center };
    internal static Border Rule(bool upright = false) => upright ? new Border { Background = B(Line), Width = 1, Height = 19, VerticalAlignment = VerticalAlignment.Center }
        : new Border { Height = 1, Background = B(Line) };
    internal static T Pad<T>(this T c, double x, double y = 0) where T : Control { c.Margin = new(x, y); return c; }
    internal static T Middle<T>(this T c) where T : Control { c.VerticalAlignment = VerticalAlignment.Center; c.HorizontalAlignment = HorizontalAlignment.Center; return c; }
    internal static T Right<T>(this T c) where T : Control { c.HorizontalAlignment = HorizontalAlignment.Right; c.VerticalAlignment = VerticalAlignment.Center; return c; }
    internal static T Left<T>(this T c) where T : Control { c.HorizontalAlignment = HorizontalAlignment.Left; c.VerticalAlignment = VerticalAlignment.Center; return c; }
    internal static T Tip<T>(this T c, string s) where T : Control { ToolTip.SetTip(c, s); AutomationProperties.SetName(c, s); return c; }
    internal static Border Tap(Border el, Action action, string? hint = null, string? over = null, Action? ctrlAction = null)
    {
        void Invoke(KeyModifiers keys)
        {
            if (ctrlAction != null && keys.HasFlag(KeyModifiers.Control)) ctrlAction();
            else action();
        }
        var normal = el.Background;
        el.Focusable = true;
        el.Cursor = new Cursor(StandardCursorType.Hand);
        if (hint != null) el.Tip(hint);
        el.PointerEntered += (_, _) => el.Background = B(over ?? Hover);
        el.PointerExited += (_, _) => el.Background = normal;
        var regular = el.BorderBrush;
        el.GotFocus += (_, e) => { if (e.NavigationMethod == NavigationMethod.Tab) el.BorderBrush = B(Ink); };
        el.LostFocus += (_, _) => el.BorderBrush = regular;
        el.PointerPressed += (_, e) => { if (e.GetCurrentPoint(el).Properties.IsLeftButtonPressed) e.Handled = true; };
        el.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || !new Rect(el.Bounds.Size).Contains(e.GetPosition(el))) return;
            e.Handled = true; Invoke(e.KeyModifiers);
        };
        el.KeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { e.Handled = true; Invoke(e.KeyModifiers); } };
        return el;
    }
    internal static Border Button(string icon, string caption, Action action, bool primary = false, string? hint = null)
    {
        var col = primary ? "#18130F" : Fg;
        var child = H(8, Icon(icon, 16, col), Text(caption, 13, col, 600)).Middle();
        var box = Box(child, primary ? Accent : Card, 6, primary ? null : Line, new(13, 0));
        box.Height = 34; box.VerticalAlignment = VerticalAlignment.Center;
        return Tap(box, action, hint, primary ? ColorShade(Accent) : Hover);
    }
    static string ColorShade(string c)
    {
        var a = Color.Parse(c); return Color.FromRgb((byte)(a.R * .84 + 40), (byte)(a.G * .84 + 40), (byte)(a.B * .84 + 40)).ToString();
    }
    static readonly Dictionary<string, string> Paths = new()
    {
        ["peak"] = "M2 19H22M3 15L8 9L12 13L20 4M14 4H20V10",
        ["usage"] = "M3 19V13M9 19V6M15 19V10M21 19V3",
        ["cpu"] = "M6 4H18Q20 4 20 6V18Q20 20 18 20H6Q4 20 4 18V6Q4 4 6 4ZM8 8H16V16H8ZM8 1V4M12 1V4M16 1V4M8 20V23M12 20V23M16 20V23M1 8H4M1 12H4M1 16H4M20 8H23M20 12H23M20 16H23",
        ["bolt"] = "M13.5 2L3.5 14H11L10 22L20.5 9.5H13Z",
        ["gpu"] = "M3 5H21V18H3ZM1 3H3V21M6 18V20H14V18M10 11.5A3 3 0 1 1 4 11.5A3 3 0 1 1 10 11.5M19 11.5A3 3 0 1 1 13 11.5A3 3 0 1 1 19 11.5",
        ["fan"] = "M14 12A2 2 0 1 1 10 12A2 2 0 1 1 14 12M11 10C5 6 10 1 14 2Q17 3 13 10M14 11C18 5 23 10 22 14Q21 17 14 13M13 14C19 18 14 23 10 22Q7 21 11 14M10 13C6 19 1 14 2 10Q3 7 10 11",
        ["gear"] = "M10 2H14L14.8 4.5L17 5.5L19.6 4.8L21.6 8.2L20 10.3V13.7L21.6 15.8L19.6 19.2L17 18.5L14.8 19.5L14 22H10L9.2 19.5L7 18.5L4.4 19.2L2.4 15.8L4 13.7V10.3L2.4 8.2L4.4 4.8L7 5.5L9.2 4.5ZM15.5 12A3.5 3.5 0 1 1 8.5 12A3.5 3.5 0 1 1 15.5 12",
        ["thermo"] = "M9 14V5A3 3 0 0 1 15 5V14A5 5 0 1 1 9 14M12 9V18M18 5H21M18 9H20",
        ["warning"] = "M10.3 4Q12 1 13.7 4L22 18Q23 21 20 21H4Q1 21 2 18ZM12 9V13M12 16V17",
        ["reload"] = "M3 4V10H9M3 10A9 9 0 1 1 5 18",
        ["erase"] = "M3 14L14 3Q15 2 16 3L21 8Q22 9 21 10L11 20H8L3 15ZM8 9L15 16M11 20H22",
        ["history"] = "M3 4V10H9M3 10A9 9 0 1 1 5 18M12 7V12L15.5 14",
        ["home"] = "M3 3H10V12H3ZM14 3H21V8H14ZM14 12H21V21H14ZM3 16H10V21H3Z",
        ["time"] = "M21.5 12A9.5 9.5 0 1 1 2.5 12A9.5 9.5 0 1 1 21.5 12M12 7V12L16 14",
        ["export"] = "M12 3V15M7 10L12 15L17 10M3 15V20H21V15",
        ["pause"] = "M6 4H9V20H6ZM15 4H18V20H15Z",
        ["play"] = "M6 4L20 12L6 20Z",
        ["arrow"] = "M4 12H20M14 6L20 12L14 18",
        ["down"] = "M6 9L12 15L18 9",
        ["left"] = "M15 6L9 12L15 18",
        ["right"] = "M9 6L15 12L9 18",
        ["close"] = "M5 5L19 19M19 5L5 19",
        ["min"] = "M4 12H20",
        ["max"] = "M5 5H19V19H5Z",
        ["restore"] = "M5 8H16V19H5ZM8 5H19V16",
        ["plug"] = "M7 4V9M17 4V9M4 9H20M6 9V12A6 6 0 0 0 18 12V9M12 18V22",
        ["pulse"] = "M2 12H7L10 4L14 20L17 12H22",
        ["table"] = "M3 4H21V20H3ZM3 9H21M3 14.5H21M10 9V20",
        ["off"] = "M12 2V11M6 5A9 9 0 1 0 18 5",
        ["tray"] = "M3 5H21V19H3ZM3 15H21M17 11L14 8L11 11",
        ["check"] = "M4 12L10 18L20 6",
        ["info"] = "M21 12A9 9 0 1 1 3 12A9 9 0 1 1 21 12M12 11V16M12 7.5V8",
        ["back"] = "M20 12H4M10 6L4 12L10 18",
        ["window"] = "M3 4H21V20H3ZM3 9H21",
        ["list"] = "M4 6H5M4 12H5M4 18H5M9 6H20M9 12H20M9 18H20"
    };
    internal static Control Icon(string name, double size = 17, string? color = null)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(Paths[name]),
            Stroke = B(color ?? Sub),
            StrokeThickness = size > 15 ? 1.85 : 2.1,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 24,
            Height = 24
        };
        return new Viewbox { Child = path, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    }
    internal static Control Mark(double n = 24)
    {
        var box = Box(Icon("pulse", n * .84, "#1C1710"), Accent, n * .245);
        box.Width = n; box.Height = n; box.VerticalAlignment = VerticalAlignment.Center; return box;
    }
    internal static FormattedText Label(string s, string color, double size = 12, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Font, FontStyle.Normal, weight), size, B(color));
}
