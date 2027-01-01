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
    private readonly List<CiPack> _packages = new();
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
        var hit = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
        if (hit is not null) return hit;

        var self0 = Path.GetDirectoryName(typeof(CiTongPlugin).Assembly.Location);
        if (!string.IsNullOrEmpty(self0))
        {
            var own = Path.Combine(self0, name + ".dll");
            if (File.Exists(own))
            {
                try { return Assembly.LoadFrom(own); }
                catch (BadImageFormatException) { }
                catch { }
            }
        }

        // 插件包缺的第三方库统一放 .deps（ReactiveUI / Splat / DynamicData … 都是 CI 生态标配）
        var deps = Path.Combine(CiPluginDir, ".deps");
        if (Directory.Exists(deps))
        {
            var f = Path.Combine(deps, name + ".dll");
            if (File.Exists(f))
            {
                try { return Assembly.LoadFrom(f); }
                catch (BadImageFormatException) { }
                catch { }
            }
        }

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

        // 1) 先让每个插件把自己的服务注册进容器；单个包炸了不许连累别的包
        foreach (var file in files)
        {
            var pack = CiPackReader.Read(file, out var readError);
            if (pack is null)
            {
                var bad = new CiPack
                {
                    File = Path.GetFileName(file),
                    Name = Path.GetFileNameWithoutExtension(file),
                    Id = Path.GetFileNameWithoutExtension(file),
                    Status = readError ?? "读取失败"
                };
                _packages.Add(bad);
                Log($"{bad.File}：{bad.Status}");
                continue;
            }

            try
            {
                var ctx = Extract(file, pack);
                foreach (var t in EntranceTypes(ctx))
                {
                    pack.Entrances.Add(t.Name);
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
                        pack.Status = $"入口 {t.Name} 初始化失败：{ex.GetType().Name} {ex.Message}";
                        Log($"{pack.Name}：{pack.Status}");
                    }
                }
                _packages.Add(pack);
            }
            catch (Exception ex)
            {
                pack.Status = $"解包/载入失败：{ex.GetType().Name} {ex.Message}";
                _packages.Add(pack);
                Log($"载入失败 {pack.Name}：{pack.Status}");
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

        // 3) 被停用的包也读出来列在页面上（只读清单、不载入），这样"启用"才有的可点
        if (Directory.Exists(DisabledDir))
        {
            foreach (var file in Directory.GetFiles(DisabledDir, "*.cipx").OrderBy(x => x))
            {
                var parked = CiPackReader.Read(file, out var err) ?? new CiPack
                {
                    File = Path.GetFileName(file),
                    Id = Path.GetFileNameWithoutExtension(file),
                    Name = Path.GetFileNameWithoutExtension(file),
                    Status = err ?? "读取失败"
                };
                parked.Enabled = false;
                _packages.Add(parked);
            }
        }

        Log($"载入完成：包 {_packages.Count} 个（启用 {_packages.Count(p => p.Enabled)}）· 组件 {_components.Count} 个 · 设置页 {_pages.Count} 个 · 提醒提供方 {_providers.Count} 个");
    }

    private readonly List<AssemblyLoadContext> _contexts = new();

    /// <summary>解包并载入程序集；组件与设置页的插件包共用同一个上下文，类型身份不分叉。</summary>
    private List<Type> Extract(string file, CiPack pack)
    {
        var dir = Path.Combine(CiPluginDir, ".cache", Path.GetFileNameWithoutExtension(file));
        // 已经解过一次就不用再解：进程里同路径 dll 正被占用，重解只会撞 IOException
        var cached = Directory.Exists(dir) && Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories).Length > 0;
        if (!cached)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            try
            {
                ZipFile.ExtractToDirectory(file, dir, overwriteFiles: true);
            }
            catch (Exception ex) when (Directory.Exists(dir))
            {
                Log($"  {pack.Id} 覆盖解包不完全：{ex.GetType().Name} {ex.Message}（沿用已有缓存）");
            }
        }

        var ctx = AssemblyLoadContext.GetLoadContext(typeof(CiTongPlugin).Assembly) ?? AssemblyLoadContext.Default;
        _contexts.Add(ctx);

        var types = new List<Type>();
        foreach (var dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
        {
            // 原生 dll（如 IslandCaller.NativeGlass.dll）不是托管程序集，硬载入只会 BadImageFormat，先甄别
            try { _ = AssemblyName.GetAssemblyName(dll); }
            catch (BadImageFormatException) { Log($"  {Path.GetFileName(dll)} 跳过：原生 dll"); continue; }
            catch (FileLoadException) { Log($"  {Path.GetFileName(dll)} 跳过：非托管/无法解析"); continue; }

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
        (t.GetCustomAttribute<PluginEntrance>() is not null || typeof(PluginBase).IsAssignableFrom(t)));

    private void AddComponent(CiComponentEntry entry)    {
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
            var attr = entry.Page.GetCustomAttribute<SettingsPageInfo>();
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
                var info = p.GetType().GetCustomAttribute<NotificationProviderInfo>();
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
                p.Id, p.Name, p.Version, p.ApiRaw, p.Gen, p.File, p.Status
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
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "CI 插件", FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "导入 ClassIsland 插件包（.cipx），当场载入，不用装 ClassIsland、不用重启主程序。兼容 1.0、2.0–2.1、2.2 三代清单。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#808080"))
        });

        var listHost = new StackPanel { Spacing = 8 };
        void Fill()
        {
            listHost.Children.Clear();
            foreach (var p in _packages) listHost.Children.Add(CiCard(p, Fill));
            if (_packages.Count == 0)
            {
                listHost.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
                    Padding = new Thickness(16, 18),
                    Child = new TextBlock
                    {
                        Text = "还没有 CI 插件包。点下面「导入插件包」选一个 .cipx 就行。",
                        FontSize = 13,
                        Foreground = new SolidColorBrush(Color.Parse("#909090"))
                    }
                });
            }
        }

        Fill();
        panel.Children.Add(listHost);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var import = new Button { Content = "导入插件包（.cipx）", HorizontalAlignment = HorizontalAlignment.Left };
        import.Click += (_, _) => _host?.PickFile("cipx", "选择 ClassIsland 插件包（.cipx）", path =>
        {
            if (string.IsNullOrEmpty(path)) return;
            var pack = CiPackReader.Read(path, out var readError);
            if (pack is null)
            {
                _host?.Toast("这不是可用的 .cipx：" + (readError ?? "读取失败"));
                return;
            }
            try
            {
                var dup = _packages.FirstOrDefault(x =>
                    string.Equals(x.File, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
                _host!.InstallCiPackage(path);
                ReloadCi();
                Fill();
                var state = _packages.FirstOrDefault(x => x.Id == pack.Id)?.Status;
                _host.Toast(string.IsNullOrEmpty(state)
                    ? $"{(dup is null ? "已导入" : "已覆盖")}：{pack.Name} v{pack.Version}（{pack.Gen}）"
                    : $"已导入 {pack.Name}，但载入失败：{state}");
            }
            catch (Exception ex)
            {
                _host?.Toast("导入失败：" + ex.Message);
            }
        });
        row.Children.Add(import);

        var reload = new Button { Content = "重新载入", HorizontalAlignment = HorizontalAlignment.Left };
        reload.Click += (_, _) =>
        {
            ReloadCi();
            Fill();
            var ok = _packages.Count(p => string.IsNullOrEmpty(p.Status));
            _host?.Toast($"已重新载入：{ok}/{_packages.Count} 个包正常");
        };
        row.Children.Add(reload);

        var open = new Button { Content = "打开 .cipx 目录", HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CiPluginDir) { UseShellExecute = true });
            }
            catch { }
        };
        row.Children.Add(open);

        panel.Children.Add(row);

        return new Border { Padding = new Thickness(4), Child = panel };
    }

    /// <summary>一个包一张卡：图标、名称版本、代际徽章、状态，右边是停用/卸载。</summary>
    private Control CiCard(CiPack p, Action refresh)
    {
        var failed = !string.IsNullOrEmpty(p.Status);
        var ok = !failed;

        Control icon;
        if (p.Icon is { Length: > 0 })
        {
            try
            {
                using var ms = new MemoryStream(p.Icon);
                icon = new Border
                {
                    Width = 40, Height = 40,
                    CornerRadius = new CornerRadius(10),
                    ClipToBounds = true,
                    Child = new Avalonia.Controls.Image
                    {
                        Source = new Avalonia.Media.Imaging.Bitmap(ms),
                        Stretch = Stretch.UniformToFill
                    }
                };
            }
            catch { icon = null!; }
        }
        else icon = null!;

        icon ??= new Border
        {
            Width = 40, Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.Parse("#2EC4A6")),
            Child = new TextBlock
            {
                Text = string.IsNullOrEmpty(p.Name) ? "?" : p.Name[..1],
                FontSize = 17,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = p.Name, FontSize = 14, FontWeight = FontWeight.SemiBold });
        title.Children.Add(Badge($"v{p.Version}", "#22808080", "#808080"));
        title.Children.Add(Badge(p.Gen,
            failed ? "#22E53935" : p.Enabled ? "#2E2EC4A6" : "#22808080",
            failed ? "#E53935" : p.Enabled ? "#1B8A75" : "#808080"));
        title.Children.Add(Badge(failed ? "载入失败" : p.Enabled ? "运行中" : "已停用",
            failed ? "#22E53935" : p.Enabled ? "#2E2EC4A6" : "#22808080",
            failed ? "#E53935" : p.Enabled ? "#1B8A75" : "#808080"));

        var sub = new TextBlock
        {
            Text = string.IsNullOrEmpty(p.Author) ? p.Id : $"{p.Author} · {p.Id}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#909090"))
        };

        var note = new TextBlock
        {
            Text = failed ? p.Status
                 : p.Enabled ? p.GenNote
                 : "已停用：包还在 disabled 目录里，点「启用」恢复",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse(failed ? "#E53935" : "#707070"))
        };

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        texts.Children.Add(sub);
        if (!string.IsNullOrEmpty(note.Text)) texts.Children.Add(note);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var toggle = new Button { Content = p.Enabled ? "停用" : "启用", FontSize = 12 };
        toggle.Click += (_, _) => TogglePack(p, refresh);
        actions.Children.Add(toggle);

        var remove = new Button { Content = "卸载", FontSize = 12 };
        remove.Click += (_, _) => RemovePack(p, refresh);
        actions.Children.Add(remove);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(icon);
        grid.Children.Add(texts);
        grid.Children.Add(actions);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse(ok ? "#22808080" : "#44E53935")),
            Padding = new Thickness(12, 10),
            Child = grid
        };
    }

    private static Control Badge(string text, string bg, string fg) => new Border
    {
        CornerRadius = new CornerRadius(4),
        Background = new SolidColorBrush(Color.Parse(bg)),
        Padding = new Thickness(6, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10, Foreground = new SolidColorBrush(Color.Parse(fg)) }
    };

    private string DisabledDir => Path.Combine(CiPluginDir, "disabled");

    /// <summary>停用＝把包挪进 disabled 子目录，文件还在，随时能启用回来。</summary>
    private void TogglePack(CiPack p, Action refresh)
    {
        try
        {
            var file = Path.Combine(CiPluginDir, p.File);
            var parked = Path.Combine(DisabledDir, p.File);
            if (p.Enabled)
            {
                Directory.CreateDirectory(DisabledDir);
                if (File.Exists(file)) File.Move(file, parked, true);
            }
            else
            {
                if (File.Exists(parked)) File.Move(parked, file, true);
            }
            ReloadCi();
            refresh();
            _host?.Toast($"{p.Name} 已{(p.Enabled ? "停用" : "启用")}");
        }
        catch (Exception ex)
        {
            _host?.Toast($"操作失败：{ex.Message}");
        }
    }

    private void RemovePack(CiPack p, Action refresh)
    {
        try
        {
            foreach (var f in new[] { Path.Combine(CiPluginDir, p.File), Path.Combine(DisabledDir, p.File) })
                if (File.Exists(f)) File.Delete(f);
            var cache = Path.Combine(CiPluginDir, ".cache", Path.GetFileNameWithoutExtension(p.File));
            if (Directory.Exists(cache)) Directory.Delete(cache, true);
            ReloadCi();
            refresh();
            _host?.Toast($"{p.Name} 已卸载");
        }
        catch (Exception ex)
        {
            _host?.Toast($"卸载失败：{ex.Message}");
        }
    }

    /// <summary>把 CI 插件包全部清掉再载入一遍（导入新包、换版本之后用）。</summary>
    private void ReloadCi()
    {
        _components.Clear();
        _pages.Clear();
        _providers.Clear();
        _packages.Clear();
        if (_services is IDisposable d)
        {
            try { d.Dispose(); } catch { }
        }
        _services = null;

        try { LoadAll(); }
        catch (Exception ex) { Log("重新载入失败：" + ex.Message); }

        WriteProviders();

        if (_components.Count > 0) ShowBar();
        else
        {
            try { _bar?.Close(); } catch { }
            _bar = null;
        }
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
            var name = provider.GetType().GetCustomAttribute<NotificationProviderInfo>()?.Name
                       ?? provider.GetType().Name;
            _owner.Log($"提醒提供方注册：{name}");
            _owner.AttachProvider(provider, name);
        }
    }
}




