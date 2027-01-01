using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace CiTong;

/// <summary>
/// CI 组件条：插件里每个 IComponent 出一个格子，横排贴在工作区顶部，
/// 自己画、自己拖（不用系统拖窗，避免吃掉点击），位置存下来。
/// </summary>
public sealed class CiBar : Window
{
    private readonly StackPanel _row;
    private bool _press;
    private bool _drag;
    private Point _from;
    private PixelPoint _winFrom;

    public CiBar()
    {
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "CI";

        _row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Content = new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.Parse("#CC14161A")),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
            Padding = new Thickness(10, 4),
            Child = _row
        };

        PointerPressed += OnDown;
        PointerMoved += OnMove;
        PointerReleased += OnUp;
    }

    public void Fill(IEnumerable<(string Pack, string Name, Control View)> items)
    {
        _row.Children.Clear();
        foreach (var (pack, name, view) in items)
        {
            if (view.Parent is Panel parentPanel) parentPanel.Children.Remove(view);
            else if (view.Parent is Decorator parentDecorator) parentDecorator.Child = null;
            else if (view.Parent is ContentControl parentContent) parentContent.Content = null;
            var slot = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            slot.Children.Add(view);
            slot.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(Color.Parse("#8AFFFFFF"))
            });
            ToolTip.SetTip(slot, pack);
            _row.Children.Add(slot);
        }
        InvalidateMeasure();
    }

    private void OnDown(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Pointer.Type != PointerType.Touch && e.Pointer.Type != PointerType.Pen)
            return;
        _press = true;
        _drag = false;
        _from = e.GetPosition(this);
        _winFrom = Position;
        e.Pointer.Capture(this);
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (!_press) return;
        var now = e.GetPosition(this);
        var dx = now.X - _from.X;
        var dy = now.Y - _from.Y;
        if (!_drag && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        _drag = true;
        var s = RenderScaling <= 0 ? 1 : RenderScaling;
        Position = new PixelPoint(_winFrom.X + (int)(dx * s), _winFrom.Y + (int)(dy * s));
    }

    private void OnUp(object? sender, PointerReleasedEventArgs e)
    {
        if (!_press) return;
        _press = false;
        e.Pointer.Capture(null);
        if (_drag) SavePosition();
    }

    public void PlaceTopCenter()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var s = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var w = (int)(Bounds.Width * s);
        if (w <= 0) w = (int)(200 * s);
        var y = LoadY();
        var x = area.X + (area.Width - w) / 2;
        if (y < 0) y = area.Y + (int)(96 * s);
        Position = new PixelPoint(x, y);
    }

    private static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SmartTeachPen", "data", "ciplugins", "bar.json");

    private static int LoadY()
    {
        try
        {
            if (!System.IO.File.Exists(File)) return -1;
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(File));
            return doc.RootElement.TryGetProperty("y", out var v) ? v.GetInt32() : -1;
        }
        catch { return -1; }
    }

    private void SavePosition()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, $"{{\"y\":{Position.Y}}}");
        }
        catch { }
    }
}


