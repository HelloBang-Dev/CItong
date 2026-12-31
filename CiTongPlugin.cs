using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SmartTeachPen.Sdk;

namespace CiTong;

/// <summary>
/// CI通（Avalonia 线）：原生接管 ClassIsland 的 .cipx 插件包。
/// 原生 = 契约由 CiTong 自己提供（Kernel.cs 里声明 ClassIsland 的插件接口与基类），
/// 插件 dll 直接绑到本程序集上，本机装不装 ClassIsland 都能跑。
/// 三代（1.x / 2.0 / 2.2）按清单识别，逐包报告能不能实例化。
/// </summary>
public sealed class CiTongPlugin : IStpPlugin, IStpSettingsPlugin
{
    private IStpHost? _host;

    private string CiPluginDir => Path.Combine(_host?.StpDataDirectory ?? AppContext.BaseDirectory, "ciplugins");

    public void OnLoad(IStpHost host)
    {
        _host = host;
        Directory.CreateDirectory(CiPluginDir);
        // 载入不靠界面：进插件就把目录里的 .cipx 挨个原生载一遍
        foreach (var f in Directory.GetFiles(CiPluginDir, "*.cipx"))
            Probe(f, Path.Combine(CiPluginDir, ".cache"));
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
                "1.x" => "ClassIsland 1.x（WPF）· 原生内核按 1.x 契约载入",
                "2.0" => "ClassIsland 2.0（Avalonia）· 原生内核直接载入",
                "2.2" => "ClassIsland 2.2（Avalonia）· 原生内核直接载入",
                _ => "版本未标注 · 按 2.x 契约尝试载入"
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

    private static string Classify(string target)
    {
        var t = target.TrimStart('v', 'V');
        if (t.StartsWith("1.")) return "1.x";
        if (t.StartsWith("2.0") || t.StartsWith("2.1")) return "2.0";
        if (t.StartsWith("2.")) return "2.2";
        return "";
    }

    /// <summary>
    /// 原生载入：拆包 → 独立 AssemblyLoadContext → ClassIsland.* 一律解析到本程序集自带的契约。
    /// 然后找实现了 IPlugin 的类，真去实例化一个，能建起来才算这个包跑得动。
    /// </summary>
    private static (int Types, int Live, string Note) Probe(string path, string cacheRoot)
    {
        try
        {
            var dir = Path.Combine(cacheRoot, Path.GetFileNameWithoutExtension(path));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            ZipFile.ExtractToDirectory(path, dir);

            var self = typeof(CiTongPlugin).Assembly;
            var contract = self.GetType("ClassIsland.Core.Abstractions.Plugin.IPlugin");
            var context = new System.Runtime.Loader.AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), true);
            context.Resolving += (ctx, name) =>
            {
                if (name.Name is null) return null;
                if (name.Name.StartsWith("ClassIsland")) return self;   // 原生契约，不借本机 CI
                var beside = Path.Combine(dir, name.Name + ".dll");
                return File.Exists(beside) ? ctx.LoadFromAssemblyPath(beside) : null;
            };

            var types = 0;
            var live = 0;
            var failed = 0;
            foreach (var dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
            {
                try
                {
                    var asm = context.LoadFromAssemblyPath(dll);
                    foreach (var t in asm.GetTypes())
                    {
                        if (!t.IsClass || t.IsAbstract) continue;
                        var isPlugin = contract is not null && contract.IsAssignableFrom(t);
                        if (!isPlugin)
                        {
                            var names = t.GetInterfaces().Select(i => i.FullName).Concat(new[] { t.BaseType?.FullName });
                            isPlugin = names.Any(n => n is not null && n.Contains("ClassIsland") && n.Contains("Plugin"));
                        }
                        if (!isPlugin) continue;
                        types++;
                        try
                        {
                            var obj = Activator.CreateInstance(t);
                            if (obj is ClassIsland.Core.Abstractions.Plugin.IPlugin p)
                            {
                                p.Initialize(new object());
                                p.OnEnable();
                                live++;
                            }
                        }
                        catch { failed++; }
                    }
                }
                catch { failed++; }
            }
            context.Unload();

            var note = types == 0
                ? (failed > 0 ? "程序集读不进来" : "包内没有插件类型")
                : live > 0 ? $"已原生载入 {live} / {types} 个插件" : $"{types} 个插件类型，实例化失败";
            return (types, live, note);
        }
        catch (Exception ex)
        {
            return (0, 0, $"拆包失败：{ex.GetType().Name}");
        }
    }

    private Control BuildPage()
    {
        var panel = new StackPanel { Spacing = 8 };

        panel.Children.Add(new TextBlock { Text = "CI 插件", FontSize = 20, FontWeight = FontWeight.SemiBold });

        Directory.CreateDirectory(CiPluginDir);
        foreach (var p in Directory.GetFiles(CiPluginDir, "*.cipx").OrderBy(x => x).Select(ReadPack))
        {
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
                Padding = new Thickness(12, 8),
                Child = new TextBlock { Text = p.Name, FontSize = 13 }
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
