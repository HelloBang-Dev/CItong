using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SmartTeachPen.Sdk;

namespace CiTong;

/// <summary>
/// CI通：原生跑 ClassIsland 插件包（.cipx），不用装 ClassIsland，也不另开 CI 进程。
/// 插件绑的是 CiTong 自己声明的 CI 契约（Kernel.cs），载入后：
/// 插件入口实例化并 Initialize/OnEnable，组件类各自出视图挂进「CI 组件」条，提醒走宿主 TTS/气泡。
/// </summary>
public sealed class CiTongPlugin : IStpPlugin, IStpSettingsPlugin, IStpOverlayPlugin
{
    private IStpHost? _host;
    private readonly List<AssemblyLoadContext> _contexts = new();
    private readonly List<(string Pack, string Name, Control View)> _components = new();

    private string CiPluginDir => Path.Combine(_host?.StpDataDirectory ?? AppContext.BaseDirectory, "ciplugins");

    public void OnLoad(IStpHost host)
    {
        _host = host;
        Directory.CreateDirectory(CiPluginDir);
        HookResolver();
        LoadAll();
        ShowBar();
    }

    private static bool _hooked;

    private void HookResolver()
    {
        if (_hooked) return;
        _hooked = true;
        var home = AssemblyLoadContext.GetLoadContext(typeof(CiTongPlugin).Assembly) ?? AssemblyLoadContext.Default;
        home.Resolving += (c, name) =>
        {
            if (name.Name is null) return null;
            if (name.Name.StartsWith("ClassIsland")) return typeof(CiTongPlugin).Assembly;
            var hit = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name.Name);
            if (hit is not null) return hit;
            var cache = Path.Combine(CiPluginDir, ".cache");
            if (!Directory.Exists(cache)) return null;
            var f = Directory.GetFiles(cache, name.Name + ".dll", SearchOption.AllDirectories).FirstOrDefault();
            return f is null ? null : c.LoadFromAssemblyPath(f);
        };
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            var n = new AssemblyName(args.Name).Name;
            if (n is null) return null;
            if (n.StartsWith("ClassIsland")) return typeof(CiTongPlugin).Assembly;
            var hit = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == n);
            if (hit is not null) return hit;
            var cache = Path.Combine(CiPluginDir, ".cache");
            if (!Directory.Exists(cache)) return null;
            var f = Directory.GetFiles(cache, n + ".dll", SearchOption.AllDirectories).FirstOrDefault();
            return f is null ? null : Assembly.LoadFrom(f);
        };
    }

    private CiBar? _bar;

    public void ShowBar()
    {
        if (_components.Count == 0) return;
        if (_bar is null)
        {
            _bar = new CiBar();
            _bar.Fill(_components);
            _bar.Show();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _bar?.PlaceTopCenter(), Avalonia.Threading.DispatcherPriority.Loaded);
            _bar.Closed += (_, _) => _bar = null;
        }
        else
        {
            _bar.Fill(_components);
        }
    }

    public void OnUnload()
    {
        foreach (var c in _contexts)
        {
            try { c.Unload(); } catch { }
        }
        _contexts.Clear();
        _components.Clear();
    }

    public IEnumerable<StpSettingsPage> GetSettingsPages()
    {
        yield return new StpSettingsPage("citong", "CiTong", "\uE8F1", BuildPage);
    }

    public IEnumerable<StpOverlay> GetOverlays()
    {
        yield return new StpOverlay("citong", "CI 组件", BuildStrip, false);
    }

    // ---------------- 清单 ----------------

    private sealed record Pack(string File, string Name, string Version, string Target, string Gen);

    private static Pack ReadPack(string path)
    {
        var file = Path.GetFileName(path);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return new Pack(file, Path.GetFileNameWithoutExtension(file), "-", "-", "");

            using var s = entry.Open();
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            var name = Str(root, "name") ?? Str(root, "id") ?? Path.GetFileNameWithoutExtension(file);
            var version = Str(root, "version") ?? "-";
            var target = Str(root, "apiVersion") ?? Str(root, "targetVersion") ?? Str(root, "ciVersion") ?? Str(root, "sdkVersion") ?? "-";
            return new Pack(file, name, version, target, Classify(target));
        }
        catch
        {
            return new Pack(file, Path.GetFileNameWithoutExtension(file), "-", "-", "");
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

    // ---------------- 载入 ----------------

    private void LoadAll()
    {
        foreach (var file in Directory.GetFiles(CiPluginDir, "*.cipx").OrderBy(x => x))
        {
            var pack = ReadPack(file);
            try
            {
                var b = _components.Count;
                LoadOne(file, pack);
                LogPack(pack, b);
            }
            catch (Exception ex)
            {
                Log($"载入失败 {pack.Name}：{ex.GetType().Name} {ex.Message}");
            }
        }
    }

    private void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(CiPluginDir);
            File.AppendAllText(Path.Combine(CiPluginDir, "ci.log"), $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private void LoadOne(string file, Pack pack)
    {
        var before = _components.Count;
        var dir = Path.Combine(CiPluginDir, ".cache", Path.GetFileNameWithoutExtension(file));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        ZipFile.ExtractToDirectory(file, dir);

        var self = typeof(CiTongPlugin).Assembly;
        var ctx = AssemblyLoadContext.GetLoadContext(typeof(CiTongPlugin).Assembly) ?? AssemblyLoadContext.Default; // 与 CI通 同一上下文，类型身份不分叉
        _contexts.Add(ctx);

        var api = new Api(_host!);
        foreach (var dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
        {
            Assembly asm;
            try { asm = ctx.LoadFromAssemblyPath(dll); }
            catch (Exception ex) { Log($"  载入 {Path.GetFileName(dll)} 失败：{ex.GetType().Name} {ex.Message}"); continue; }


            var all = SafeTypes(asm).ToList();

            foreach (var t in all)
            {
                if (t.IsAbstract || t.IsInterface) continue;

                if (typeof(ClassIsland.Core.Abstractions.Plugin.IPlugin).IsAssignableFrom(t))
                {
                    try
                    {
                        if (Activator.CreateInstance(t) is ClassIsland.Core.Abstractions.Plugin.IPlugin p)
                        {
                            p.Initialize(api);
                            p.OnEnable();

                        }
                    }
                    catch (Exception ex) { Log($"  入口 {t.Name} 失败：{ex.GetType().Name} {ex.Message}"); }
                }

                if (typeof(ClassIsland.Core.Abstractions.Components.IComponent).IsAssignableFrom(t))
                {
                    try
                    {
                        if (Activator.CreateInstance(t) is ClassIsland.Core.Abstractions.Components.IComponent c)
                        {
                            var view = c.CreateView();
                            if (view is not null)
                            {
                                _components.Add((pack.Name, string.IsNullOrWhiteSpace(c.Name) ? pack.Name : c.Name, view));

                            }

                        }
                    }
                    catch (Exception ex) { Log($"  组件 {t.Name} 失败：{ex.GetType().Name} {ex.Message}"); }
                }
            }
        }
    }

    private void LogPack(Pack pack, int before)
        => Log($"{pack.Name}（{pack.Gen}）载入完成 · 组件 +{_components.Count - before}");

    internal static void Dbg(string line)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartTeachPen", "data", "ciplugins");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "ci.log"), $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private static IEnumerable<Type> SafeTypes(Assembly asm)
    {
        try { return asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (var le in ex.LoaderExceptions.Take(3)) CiTongPlugin.Dbg($"{asm.GetName().Name} 加载失败项：{le?.GetType().Name} / {le?.Message}");
            return ex.Types.Where(t => t is not null)!;
        }
        catch (Exception ex)
        {
            CiTongPlugin.Dbg($"{asm.GetName().Name} GetTypes 异常：{ex}");
            return Array.Empty<Type>();
        }
    }

    /// <summary>给插件的宿主 API：提醒走 STP 的 TTS 与气泡。</summary>
    private sealed class Api : ClassIsland.Core.Abstractions.Services.INotifyService
    {
        private readonly IStpHost _host;
        public Api(IStpHost host) => _host = host;

        public void Show(string title, string message)
        {
            _host.Toast(string.IsNullOrWhiteSpace(title) ? message : $"{title}：{message}");
            try { _host.Speak(title); } catch { }
        }
    }

    // ---------------- 界面 ----------------

    private Control BuildStrip()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };

        foreach (var (pack, name, view) in _components)
        {
            var slot = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            slot.Children.Add(view);
            slot.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 9.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(Color.Parse("#99FFFFFF"))
            });
            ToolTip.SetTip(slot, pack);
            row.Children.Add(slot);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 6),
            Background = new SolidColorBrush(Color.Parse("#B0121216")),
            Child = row
        };
    }

    private Control BuildPage()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "CI 插件", FontSize = 20, FontWeight = FontWeight.SemiBold });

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
