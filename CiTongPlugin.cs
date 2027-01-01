using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartTeachPen.Sdk;

namespace CiTong;

/// <summary>
/// CI通：原生跑 ClassIsland 插件包（.cipx），不装 ClassIsland、不另开 CI 进程。
/// 插件按 ClassIsland 2.x 真实签名实现（PluginBase.Initialize(HostBuilderContext, IServiceCollection)），
/// 在本插件里真的建一个 DI 容器：组件进组件条，设置页嵌进 STP 设置窗，提醒经桥接交给 STI 渲染。
/// </summary>
public sealed class CiTongPlugin : IStpPlugin, IStpSettingsPlugin, IStpOverlayPlugin
{
    private IStpHost? _host;
    private readonly List<Pack> _packages = new();
    private readonly List<(string Pack, string Name, Control View)> _components = new();
    private readonly List<CiPage> _pages = new();
    private readonly List<object> _providers = new();
    private IServiceProvider? _services;

    private string CiPluginDir => Path.Combine(_host?.StpDataDirectory ?? AppContext.BaseDirectory, "ciplugins");
    private string BridgeDir => CiPluginDir;

    public void OnLoad(IStpHost host)
    {
        _host = host;
        Directory.CreateDirectory(CiPluginDir);
        HookResolver();
        LoadAll();
        WriteProviders();
        ShowBar();
    }

    private static bool _hooked;

    private void HookResolver()
    {
        if (_hooked) return;
        _hooked = true;
        var home = AssemblyLoadContext.GetLoadContext(typeof(CiTongPlugin).Assembly) ?? AssemblyLoadContext.Default;
        home.Resolving += (c, name) => Probe(name.Name);
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) => Probe(new AssemblyName(args.Name).Name);
    }

    /// <summary>插件包缺的依赖按顺序找：已载入的程序集 → 插件包缓存 → 本插件目录（放 Microsoft.Extensions.*）。</summary>
    private Assembly? Probe(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (name.StartsWith("ClassIsland")) return typeof(CiTongPlugin).Assembly;
        var hit = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
        if (hit is not null) return hit;

        var cache = Path.Combine(CiPluginDir, ".cache");
        if (Directory.Exists(cache))
        {
            var f = Directory.GetFiles(cache, name + ".dll", SearchOption.AllDirectories).FirstOrDefault();
            if (f is not null) return Assembly.LoadFrom(f);
        }

        var self = Path.GetDirectoryName(typeof(CiTongPlugin).Assembly.Location);
        if (!string.IsNullOrEmpty(self))
        {
            var f = Path.Combine(self, name + ".dll");
            if (File.Exists(f)) return Assembly.LoadFrom(f);
        }
        return null;
    }

    public void OnUnload()
    {
        _components.Clear();
        _pages.Clear();
        _providers.Clear();
        if (_services is IDisposable d) { try { d.Dispose(); } catch { } }
        _services = null;
    }

    // ---------------- 对外接口 ----------------

    public IEnumerable<StpSettingsPage> GetSettingsPages()
    {
        yield return new StpSettingsPage("citong", "CI 插件", "\uE8F1", BuildPage);

        foreach (var page in _pages.ToList())
        {
            var captured = page;
            yield return new StpSettingsPage($"ci.{page.Id}", page.Name, page.Glyph, () =>
            {
                try
                {
                    return captured.Factory();
                }
                catch (Exception ex)
                {
                    return Err($"设置页 {captured.Name} 打开失败：{ex.GetType().Name} {ex.Message}");
                }
            });
        }
    }

    public IEnumerable<StpOverlay> GetOverlays()
    {
        yield return new StpOverlay("citong", "CI 组件", BuildStrip, false);
    }

    // ---------------- 清单 ----------------

    private sealed record Pack(string File, string Id, string Name, string Version, string Target, string Gen);

    private static Pack ReadPack(string path)
    {
        var file = Path.GetFileName(path);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.Equals("manifest.yml", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith("/manifest.yml", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return new Pack(file, Path.GetFileNameWithoutExtension(file), Path.GetFileNameWithoutExtension(file), "-", "-", "");

            using var s = entry.Open();
            using var reader = new StreamReader(s);
            var text = reader.ReadToEnd();
            if (entry.FullName.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            {
                string? Y(string key) => text.Split('\n')
                    .Select(l => l.Trim())
                    .FirstOrDefault(l => l.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))?
                    .Substring(key.Length + 1).Trim().Trim('"', '\'');
                var id = Y("id") ?? Path.GetFileNameWithoutExtension(file);
                var name = Y("name") ?? id;
                var ver = Y("version") ?? "-";
                var api = Y("apiVersion") ?? "-";
                return new Pack(file, id, name, ver, api, Classify(api));
            }

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var jid = Str(root, "id") ?? Path.GetFileNameWithoutExtension(file);
            var jname = Str(root, "name") ?? jid;
            var jver = Str(root, "version") ?? "-";
            var japi = Str(root, "apiVersion") ?? Str(root, "targetVersion") ?? Str(root, "ciVersion") ?? Str(root, "sdkVersion") ?? "-";
            return new Pack(file, jid, jname, jver, japi, Classify(japi));
        }
        catch
        {
            return new Pack(file, Path.GetFileNameWithoutExtension(file), Path.GetFileNameWithoutExtension(file), "-", "-", "");
        }
    }

    private static string? Str(JsonElement root, string key)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString())
            : null;

    private static string Classify(string target)
    {
        var t = target.TrimStart('v', 'V');
        if (t.StartsWith("1.")) return "1.x";
        if (t.StartsWith("2.0") || t.StartsWith("2.1")) return "2.x";
        if (t.StartsWith("2.")) return "2.2+";
        return "2.x";
    }

    // ---------------- 载入 ----------------

    private sealed record CiPage(string Id, string Name, string Glyph, Func<Control> Factory);

    private void LoadAll()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThemeService>(new CiTheme(_host!));
        services.AddSingleton<INotificationHostService>(new CiNotifyHost(this, _host!));

        var context = new HostBuilderContext(new Dictionary<object, object>())
        {
            Properties = { ["CiTong"] = "STP" }
        };

        var files = Directory.Exists(CiPluginDir)
            ? Directory.GetFiles(CiPluginDir, "*.cipx").OrderBy(x => x).ToList()
            : new List<string>();

        // 1) 先让每个插件把自己的服务注册进容器
        foreach (var file in files)
        {
            var pack = ReadPack(file);
            try
            {
                var ctx = Extract(file, pack);
                _packages.Add(pack);
                foreach (var t in EntranceTypes(ctx))
                {
                    try
                    {
                        if (Activator.CreateInstance(t) is not PluginBase p)
                        {
                            Log($"{pack.Name}：入口 {t.Name} 不是 PluginBase");
                            continue;
                        }
                        p.PluginConfigFolder = Path.Combine(CiPluginDir, "config", pack.Id);
                        Directory.CreateDirectory(p.PluginConfigFolder);
                        p.Info = new ClassIsland.Core.Models.Plugin.PluginInfo
                        {
                            Manifest = new ClassIsland.Core.Models.Plugin.PluginManifest
                            {
                                Id = pack.Id,
                                Name = pack.Name,
                                Version = pack.Version
                            },
                            PluginFolderPath = Path.GetDirectoryName(file) ?? CiPluginDir,
                            IsEnabled = true
                        };
                        p.Initialize(context, services);
                        Log($"{pack.Name}（{pack.Gen}）：入口 {t.Name} 初始化完成");
                    }
                    catch (Exception ex)
                    {
                        Log($"{pack.Name}：入口初始化失败 {ex.GetType().Name} {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"载入失败 {pack.Name}：{ex.GetType().Name} {ex.Message}");
            }
        }

        // 2) 容器建好，把注册的组件 / 设置页 / 提醒提供方实体化
        _services = services.BuildServiceProvider();
        try
        {
            foreach (var entry in _services.GetServices<CiComponentEntry>())
                AddComponent(entry);
            foreach (var entry in _services.GetServices<CiSettingsPageEntry>())
                AddPage(entry);
            foreach (var entry in _services.GetServices<CiNotificationProviderEntry>())
                AddProvider(entry);
        }
        catch (Exception ex)
        {
            Log($"组件/设置页实例化失败：{ex.GetType().Name} {ex.Message}");
        }

        Log($"载入完成：包 {_packages.Count} 个 · 组件 {_components.Count} 个 · 设置页 {_pages.Count} 个 · 提醒提供方 {_providers.Count} 个");
    }

    private readonly List<AssemblyLoadContext> _contexts = new();

    /// <summary>解包并载入程序集；组件与设置页的插件包共用同一个上下文，类型身份不分叉。</summary>
    private List<Type> Extract(string file, Pack pack)
    {
        var dir = Path.Combine(CiPluginDir, ".cache", Path.GetFileNameWithoutExtension(file));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        ZipFile.ExtractToDirectory(file, dir);

        var ctx = AssemblyLoadContext.GetLoadContext(typeof(CiTongPlugin).Assembly) ?? AssemblyLoadContext.Default;
        _contexts.Add(ctx);

        var types = new List<Type>();
        foreach (var dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
        {
            try
            {
                var asm = ctx.LoadFromAssemblyPath(dll);
                types.AddRange(SafeTypes(asm));
            }
            catch (Exception ex)
            {
                Log($"  {Path.GetFileName(dll)} 载入失败：{ex.GetType().Name} {ex.Message}");
            }
        }
        _packTypes[pack.Id] = types;
        return types;
    }

    private readonly Dictionary<string, List<Type>> _packTypes = new();

    private IEnumerable<Type> EntranceTypes(List<Type> types) => types.Where(t =>
        !t.IsAbstract && !t.IsInterface &&
        (t.GetCustomAttribute<PluginEntranceAttribute>() is not null || typeof(PluginBase).IsAssignableFrom(t)));

    private void AddComponent(CiComponentEntry entry)
    {
        try
        {
            var obj = _services!.GetService(entry.Component) ?? ActivatorUtilities.CreateInstance(_services!, entry.Component);
            if (obj is not Control view)
            {
                Log($"组件 {entry.Component.Name} 不是 Control，跳过");
                return;
            }
            var name = ResolveName(entry.Component, obj);
            _components.Add((PackOf(entry.Component), name, view));
        }
        catch (Exception ex)
        {
            Log($"组件 {entry.Component.Name} 实例化失败：{ex.GetType().Name} {ex.Message}");
        }
    }

    private void AddPage(CiSettingsPageEntry entry)
    {
        try
        {
            var attr = entry.Page.GetCustomAttribute<SettingsPageInfoAttribute>();
            var id = attr?.Id ?? entry.Page.Name;
            var name = attr?.Name ?? entry.Page.Name;
            var glyph = FirstGlyph(attr?.UnSelectedIconExpression, attr?.SelectedIconExpression);
            _pages.Add(new CiPage(id, name, glyph, () =>
            {
                var page = _services!.GetService(entry.Page) ?? ActivatorUtilities.CreateInstance(_services!, entry.Page);
                return page as Control ?? Err($"设置页 {name} 不是 Control");
            }));
        }
        catch (Exception ex)
        {
            Log($"设置页 {entry.Page.Name} 失败：{ex.GetType().Name} {ex.Message}");
        }
    }

    private void AddProvider(CiNotificationProviderEntry entry)
    {
        try
        {
            var obj = _services!.GetService(entry.Provider) ?? ActivatorUtilities.CreateInstance(_services!, entry.Provider);
            _providers.Add(obj);
        }
        catch (Exception ex)
        {
            Log($"提醒提供方 {entry.Provider.Name} 失败：{ex.GetType().Name} {ex.Message}");
        }
    }

    /// <summary>组件名：优先 ComponentInfo 特性，其次类名。</summary>
    private static string ResolveName(Type type, object obj)
    {
        var attr = type.GetCustomAttribute<ComponentInfoAttribute>();
        if (attr is not null && !string.IsNullOrWhiteSpace(attr.Name)) return attr.Name;
        var p = type.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
        if (p?.GetValue(obj) is string s && !string.IsNullOrWhiteSpace(s)) return s;
        return type.Name;
    }

    private static string FirstGlyph(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            var ch = c!.Trim();
            return char.IsSurrogatePair(ch, 0) ? ch.Substring(0, 2) : ch.Substring(0, 1);
        }
        return "\uE8F1";
    }

    private string PackOf(Type type)
    {
        foreach (var (id, types) in _packTypes)
            if (types.Contains(type)) return id;
        return "CI";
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

    private static IEnumerable<Type> SafeTypes(Assembly asm)
    {
        try { return asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (var le in ex.LoaderExceptions.Take(3))
                CiTongPlugin.LogStatic($"{asm.GetName().Name} 加载失败项：{le?.GetType().Name} / {le?.Message}");
            return ex.Types.Where(t => t is not null)!;
        }
        catch (Exception ex)
        {
            CiTongPlugin.LogStatic($"{asm.GetName().Name} GetTypes 异常：{ex}");
            return Array.Empty<Type>();
        }
    }

    private static void LogStatic(string line)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartTeachPen", "data", "ciplugins");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "ci.log"), $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { }
    }

    // ---------------- 提醒桥 ----------------

    /// <summary>把 CI 提醒提供方挂进桥：它在自己那边 Show 出来的提醒，走 STI 的同款渲染。</summary>
    private void AttachProvider(object provider, string name)
    {
        if (provider is ClassIsland.Core.Abstractions.Services.NotificationProviders.NotificationProviderBase nb)
            nb.Sink = (title, message) => SendToBridge(title, message, name);

        if (!_providers.Contains(provider)) _providers.Add(provider);
        WriteProviders();
    }

    /// <summary>把 CI 插件的提醒送给 STI 渲染（STI 每秒读一次 ci-remind.json）。</summary>
    public void SendToBridge(string title, string message, string provider)
    {
        try
        {
            Directory.CreateDirectory(BridgeDir);
            var file = Path.Combine(BridgeDir, "ci-remind.json");
            var json = JsonSerializer.Serialize(new
            {
                title,
                message,
                provider,
                at = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            });
            File.WriteAllText(file, json);
            _host?.Toast(string.IsNullOrWhiteSpace(title) ? message : $"{title}：{message}");
        }
        catch (Exception ex)
        {
            Log($"提醒桥写入失败：{ex.Message}");
        }
    }

    /// <summary>提供方清单：STI 的提醒页据此列出 CI 侧提供方。</summary>
    private void WriteProviders()
    {
        try
        {
            var list = _providers.Select(p =>
            {
                var info = p.GetType().GetCustomAttribute<NotificationProviderInfoAttribute>();
                return new
                {
                    id = info is null ? p.GetType().Name : info.Guid.ToString(),
                    name = info?.Name ?? p.GetType().Name,
                    description = info?.Description ?? "",
                    type = p.GetType().FullName ?? p.GetType().Name
                };
            }).ToList();

            var json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(BridgeDir, "ci-providers.json"), json);

            var packs = JsonSerializer.Serialize(_packages.Select(p => new
            {
                p.Id, p.Name, p.Version, p.Target, p.Gen, p.File
            }), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(BridgeDir, "ci-packages.json"), packs);
        }
        catch (Exception ex)
        {
            Log($"写提供方清单失败：{ex.Message}");
        }
    }

    // ---------------- 界面 ----------------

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

    private static Control Err(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.Parse("#E53935"))
    };

    private Control BuildPage()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "CI 插件", FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "把 .cipx 丢进下面的目录，重启主程序即载入。",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#808080"))
        });

        foreach (var p in _packages)
        {
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
                Padding = new Thickness(12, 8),
                Child = new TextBlock
                {
                    Text = $"{p.Name}  v{p.Version}   {p.Gen}   (api {p.Target})",
                    FontSize = 13
                }
            });
        }

        if (_packages.Count == 0)
            panel.Children.Add(Err("还没有 .cipx 插件包"));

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

    // ---------------- 宿主服务实现 ----------------

    private sealed class CiTheme : IThemeService
    {
        private readonly IStpHost _host;
        private int _mode;

        public CiTheme(IStpHost host)
        {
            _host = host;
            _mode = host.IsDark ? 1 : 0;
        }

        public int CurrentRealThemeMode
        {
            get => _mode;
            set => SetTheme(value, null);
        }

        public void SetTheme(int themeMode, Color? primary)
        {
            _mode = themeMode;
            try { _host.SetTheme(themeMode == 1 ? "dark" : "light"); } catch { }
            ThemeUpdated?.Invoke(this, themeMode);
        }

        public int AnimationLevel { get; set; } = 1;
        public bool IsTransientDisabled { get; set; }
        public bool UseNativeTitlebar { get; set; } = true;
        public event EventHandler<int>? ThemeUpdated;
    }

    private sealed class CiNotifyHost : INotificationHostService
    {
        private readonly CiTongPlugin _owner;
        private readonly IStpHost _host;

        public CiNotifyHost(CiTongPlugin owner, IStpHost host)
        {
            _owner = owner;
            _host = host;
        }

        public bool IsNotificationsPlaying => false;

        public void RegisterNotificationProvider(object provider)
        {
            if (provider is null) return;
            var name = provider.GetType().GetCustomAttribute<NotificationProviderInfoAttribute>()?.Name
                       ?? provider.GetType().Name;
            _owner.Log($"提醒提供方注册：{name}");
            _owner.AttachProvider(provider, name);
        }
    }
}

