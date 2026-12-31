using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SmartTeachPen.Sdk;

namespace CiTong;

/// <summary>
/// CI通（Avalonia 线）。
/// 为什么换成 Avalonia：ClassIsland 2.x 的插件界面就是 Avalonia 控件，
/// 宿主也是 Avalonia 时可以直接把 CI 的插件 UI 塞进我们的设置页，不需要再开一个 WPF 窗口做桥。
/// 本阶段先落地 .cipx 的存放、识别与清单；原生 CI 内核接入在阶段 4。
/// </summary>
public sealed class CiTongPlugin : IStpPlugin, IStpSettingsPlugin
{
    private IStpHost? _host;

    private string CiPluginDir => Path.Combine(_host?.StpDataDirectory ?? AppContext.BaseDirectory, "data", "ciplugins");

    public void OnLoad(IStpHost host)
    {
        _host = host;
        Directory.CreateDirectory(CiPluginDir);
    }

    public void OnUnload() { }

    public IEnumerable<StpSettingsPage> GetSettingsPages()
    {
        yield return new StpSettingsPage("citong", "CiTong", "\uE8F1", BuildPage);
    }

    private Control BuildPage()
    {
        var panel = new StackPanel { Spacing = 10 };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "CI 插件（.cipx）", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.Parse("#224C8DFF")),
                    Padding = new Thickness(6, 1),
                    Child = new TextBlock { Text = "阶段 4 接入内核", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#4C8DFF")) }
                }
            }
        };
        panel.Children.Add(header);

        panel.Children.Add(new TextBlock
        {
            Text = "把 .cipx 放进下面的目录，本页负责识别与清单。真正的 CI 插件运行内核（Avalonia 版宿主）在阶段 4 接进来，" +
                   "接上之后 CI 插件自己的设置页会直接长在这页下面，不再弹独立窗口。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray
        });

        Directory.CreateDirectory(CiPluginDir);
        var files = Directory.GetFiles(CiPluginDir, "*.cipx");
        panel.Children.Add(new TextBlock
        {
            Text = $"目录：{CiPluginDir}（当前 {files.Length} 个 .cipx）",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray
        });

        foreach (var f in files.OrderBy(x => x))
        {
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
                Padding = new Thickness(10, 6),
                Child = new TextBlock { Text = Path.GetFileName(f), FontSize = 12 }
            });
        }

        var open = new Button { Content = "打开 .cipx 目录", HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CiPluginDir) { UseShellExecute = true });
            }
            catch { /* 目录一定能开，失败也没必要打扰用户 */ }
        };
        panel.Children.Add(open);

        return new Border { Padding = new Thickness(4), Child = panel };
    }
}
