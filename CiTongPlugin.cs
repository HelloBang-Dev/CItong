using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SmartTeachPen.Sdk;

namespace CiTong;

/// <summary>
/// CI通（Avalonia 线）：接管 ClassIsland 的 .cipx 插件包。
/// 本版先把三代插件的识别做实：拆包读清单，按 ClassIsland 大版本分成 1.x / 2.0 / 2.2 三代，
/// 逐包装载状态写清楚，不再只列文件名。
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

    /// <summary>一个 .cipx 拆包后的信息：包名、版本、目标 CI 版本、属于第几代。</summary>
    private sealed record Pack(string File, string Name, string Version, string Target, string Gen, string State);

    private static Pack ReadPack(string path)
    {
        var file = Path.GetFileName(path);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return new Pack(file, file, "-", "-", "未知", "包内没有 manifest.json");

            using var s = entry.Open();
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            var name = Str(root, "name") ?? Str(root, "id") ?? file;
            var version = Str(root, "version") ?? "-";
            // 不同代的清单字段名不一样，能读到的那个就是目标 CI 版本
            var target = Str(root, "apiVersion") ?? Str(root, "targetVersion") ?? Str(root, "ciVersion") ?? Str(root, "sdkVersion") ?? "-";
            var gen = Classify(target);
            var state = gen switch
            {
                "1.x" => "ClassIsland 1.x（WPF）· 需要 1.x 内核",
                "2.0" => "ClassIsland 2.0（Avalonia）· 直接载入",
                "2.2" => "ClassIsland 2.2（Avalonia）· 直接载入",
                _ => "版本未标注 · 按 2.x 尝试载入"
            };
            return new Pack(file, name, version, target, gen, state);
        }
        catch (Exception ex)
        {
            return new Pack(file, file, "-", "-", "未知", $"读取失败：{ex.GetType().Name}");
        }
    }

    private static string? Str(JsonElement root, string key)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    /// <summary>
    /// 真把包拆开、把里面的托管程序集读一遍，数出实现了 CI 插件接口的类型。
    /// 三代包的程序集结构不同，所以这里不套 ClassIsland 的接口类型，只按接口全名认。
    /// </summary>
    private static (int Types, string Note) Probe(string path, string cacheRoot)
    {
        try
        {
            var dir = Path.Combine(cacheRoot, Path.GetFileNameWithoutExtension(path));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            ZipFile.ExtractToDirectory(path, dir);

            var context = new System.Runtime.Loader.AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), true);
            var count = 0;
            var failed = 0;
            foreach (var dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
            {
                try
                {
                    var asm = context.LoadFromAssemblyPath(dll);
                    foreach (var t in asm.GetTypes())
                    {
                        if (!t.IsClass || t.IsAbstract) continue;
                        var names = t.GetInterfaces().Select(i => i.FullName).Concat(new[] { t.BaseType?.FullName });
                        if (names.Any(n => n is not null && n.Contains("ClassIsland") && n.Contains("Plugin"))) count++;
                    }
                }
                catch { failed++; }
            }
            context.Unload();
            return (count, count > 0 ? $"可加载 {count} 个插件类型" : failed > 0 ? "程序集读不进来" : "包内没有插件类型");
        }
        catch (Exception ex)
        {
            return (0, $"拆包失败：{ex.GetType().Name}");
        }
    }

    private static string Classify(string target)
    {
        var t = target.TrimStart('v', 'V');
        if (t.StartsWith("1.")) return "1.x";
        if (t.StartsWith("2.0") || t.StartsWith("2.1")) return "2.0";
        if (t.StartsWith("2.")) return "2.2";
        return "";
    }

    private Control BuildPage()
    {
        var panel = new StackPanel { Spacing = 10 };

        panel.Children.Add(new StackPanel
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
                    Child = new TextBlock { Text = "三代识别", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#4C8DFF")) }
                }
            }
        });

        Directory.CreateDirectory(CiPluginDir);
        var files = Directory.GetFiles(CiPluginDir, "*.cipx").OrderBy(x => x).ToList();
        var packs = files.Select(ReadPack).ToList();

        panel.Children.Add(new TextBlock
        {
            Text = $"{CiPluginDir}（{files.Count} 个包 · 1.x {(packs.Count(p => p.Gen == "1.x"))} · 2.0 {(packs.Count(p => p.Gen == "2.0"))} · 2.2 {(packs.Count(p => p.Gen == "2.2"))}）",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray
        });

        if (packs.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "把 .cipx 放进上面的目录就会出现在这里。",
                FontSize = 12,
                Foreground = Brushes.Gray
            });
        }

        foreach (var p in packs)
        {
            var cache = Path.Combine(CiPluginDir, ".cache");
            var (types, note) = Probe(Path.Combine(CiPluginDir, p.File), cache);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(new TextBlock { Text = p.Name, FontSize = 13 });
            left.Children.Add(new TextBlock
            {
                Text = $"v{p.Version} · 目标 {p.Target} · {p.State}",
                FontSize = 11,
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });
            left.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 11,
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });
            row.Children.Add(left);

            var gen = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse(p.Gen switch
                {
                    "1.x" => "#22FF9F43",
                    "2.0" => "#222EC4A6",
                    "2.2" => "#222EC4A6",
                    _ => "#22808080"
                })),
                Child = new TextBlock
                {
                    Text = p.Gen.Length == 0 ? "未知" : p.Gen,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.Parse(p.Gen switch
                    {
                        "1.x" => "#FF9F43",
                        "2.0" => "#2EC4A6",
                        "2.2" => "#2EC4A6",
                        _ => "#808080"
                    }))
                }
            };
            Grid.SetColumn(gen, 1);
            row.Children.Add(gen);

            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
                Padding = new Thickness(10, 7),
                Child = row
            });
        }

        var open = new Button { Content = "打开 .cipx 目录", HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CiPluginDir) { UseShellExecute = true });
            }
            catch { }
        };
        panel.Children.Add(open);

        return new Border { Padding = new Thickness(4), Child = panel };
    }
}
