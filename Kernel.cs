// CI通内核：自己声明 ClassIsland 2.x 的插件契约（按 2.1.2 的真实签名对齐），
// 插件 dll 绑到本程序集，不借本机安装的 ClassIsland，也不另开 CI 进程。
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClassIsland.Core.Models.Plugin
{
    /// <summary>插件清单：只留插件真正常用的几项。</summary>
    public class PluginManifest
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Version { get; set; } = "";
        public string Author { get; set; } = "";
        public string EntranceAssembly { get; set; } = "";
    }

    /// <summary>插件运行信息。</summary>
    public class PluginInfo
    {
        public PluginManifest Manifest { get; set; } = new();
        public string PluginFolderPath { get; set; } = "";
        public bool IsEnabled { get; set; } = true;
        public bool IsLocal { get; set; } = true;
        public string RealIconPath { get; set; } = "";
    }
}

namespace ClassIsland.Core.Enums
{
    public enum PluginLoadStatus
    {
        Success = 0,
        Error = 1,
        Uninstalling = 2
    }
}

namespace ClassIsland.Core.Enums.SettingsWindow
{
    public enum SettingsPageCategory
    {
        Internal = 0,
        External = 1,
        About = 2,
        Debug = 3
    }
}

namespace ClassIsland.Core.Abstractions
{
    /// <summary>插件入口基类：签名与 ClassIsland 2.1.2 一致。</summary>
    public abstract class PluginBase
    {
        public string PluginConfigFolder { get; set; } = "";

        public Models.Plugin.PluginInfo Info { get; set; } = new();

        public virtual void Initialize(HostBuilderContext context, IServiceCollection services) { }
    }
}

namespace ClassIsland.Core.Attributes
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class PluginEntrance : Attribute { }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ComponentInfoAttribute : Attribute
    {
        public ComponentInfoAttribute(string guid, string name, string description)
        {
            Guid = System.Guid.TryParse(guid, out var g) ? g : System.Guid.Empty;
            Name = name;
            Description = description;
        }

        public ComponentInfoAttribute(string guid, string name, string iconSource, string description)
        {
            Guid = System.Guid.TryParse(guid, out var g) ? g : System.Guid.Empty;
            Name = name;
            Description = description;
            IconExpression = iconSource;
        }

        public Guid Guid { get; set; }
        public string Name { get; set; }
        public SymbolIconSource? IconSource { get; set; }
        public string IconExpression { get; set; } = "";
        public string BitmapIconUri { get; set; } = "";
        public bool UseBitmapIcon { get; set; }
        public string Description { get; set; } = "";
        public Type? SettingsType { get; set; }
        public Type? ComponentType { get; set; }
        public bool IsComponentContainer { get; set; }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class SettingsPageInfo : Attribute
    {
        public SettingsPageInfo(string id, string name, Enums.SettingsWindow.SettingsPageCategory category)
        {
            Id = id;
            Name = name;
            Category = category;
        }

        public SettingsPageInfo(string id, string name, bool hideDefault, Enums.SettingsWindow.SettingsPageCategory category)
        {
            Id = id;
            Name = name;
            HideDefault = hideDefault;
            Category = category;
        }

        public SettingsPageInfo(string id, string name, string unSelectedIconExpression, string selectedIconExpression, Enums.SettingsWindow.SettingsPageCategory category)
        {
            Id = id;
            Name = name;
            Category = category;
            UnSelectedIconExpression = unSelectedIconExpression;
            SelectedIconExpression = selectedIconExpression;
        }

        public SettingsPageInfo(string id, string name, string unSelectedIconExpression, string selectedIconExpression, bool hideDefault, Enums.SettingsWindow.SettingsPageCategory category)
            : this(id, name, unSelectedIconExpression, selectedIconExpression, category)
        {
            HideDefault = hideDefault;
        }

        public string Name { get; set; }
        public string Id { get; set; }
        public SymbolIconSource? UnSelectedIconSource { get; set; }
        public SymbolIconSource? SelectedIconSource { get; set; }
        public string UnSelectedIconExpression { get; set; } = "";
        public string SelectedIconExpression { get; set; } = "";
        public bool UseBitmapIcon { get; set; }
        public bool HideDefault { get; set; }
        public bool UseFullWidth { get; set; }
        public bool HidePageTitle { get; set; }
        public string GroupId { get; set; } = "";
        public Enums.SettingsWindow.SettingsPageCategory Category { get; set; }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class NotificationProviderInfo : Attribute
    {
        public NotificationProviderInfo(string guid, string name, string description)
        {
            Guid = System.Guid.TryParse(guid, out var g) ? g : System.Guid.Empty;
            Name = name;
            Description = description;
        }

        public NotificationProviderInfo(string guid, string name, string iconExpression, string description)
        {
            Guid = System.Guid.TryParse(guid, out var g) ? g : System.Guid.Empty;
            Name = name;
            Description = description;
            IconExpression = iconExpression;
        }

        public Guid Guid { get; set; }
        public string Name { get; set; }
        public SymbolIconSource? IconSource { get; set; }
        public string IconExpression { get; set; } = "";
        public string BitmapIconUri { get; set; } = "";
        public bool UseBitmapIcon { get; set; }
        public string Description { get; set; } = "";
        public Type? SettingsType { get; set; }
        public Type? ProviderType { get; set; }
        public bool HasSettings { get; set; }
    }
}

namespace ClassIsland.Core.Abstractions.Controls
{
    /// <summary>主界面组件基类：插件继承它，交出自己的一块界面。</summary>
    public abstract class ComponentBase : UserControl
    {
        public virtual void OnMigrated(Guid sourceId, object settings) { }
    }

    /// <summary>设置页基类：插件继承它，嵌进 STP 的设置窗。</summary>
    public abstract class SettingsPageBase : UserControl
    {
        public Uri NavigationUri { get; set; } = new("classisland://app/settings/");
    }

    /// <summary>自动化动作的设置控件基类（IslandCaller 这类插件会继承它）。</summary>
    public abstract class ActionSettingsControlBase<T> : UserControl where T : class
    {
        public T? Settings { get; set; }
    }
}

namespace ClassIsland.Core.Abstractions.Automation
{
    /// <summary>自动化动作基类：触发器/行动都从这儿派生。</summary>
    public abstract class ActionBase
    {
        public Guid Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public bool IsRevertable { get; set; }
        public Action? Action { get; set; }

        public virtual void Execute(object? parameter = null) => Action?.Invoke();

        public virtual void Revert(object? parameter = null) { }
    }
}

namespace ClassIsland.Core.Abstractions.Services.NotificationProviders
{
    /// <summary>提醒提供方基类：CI 插件的提醒都从这儿出。</summary>
    public abstract class NotificationProviderBase
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";

        /// <summary>宿主接的口子：Show 出来的提醒从这里交给 STP/STI 渲染。</summary>
        public Action<string, string>? Sink { get; set; }

        /// <summary>推一条提醒：标题 + 正文。</summary>
        public virtual void Show(string title, string message) => Sink?.Invoke(title, message);
    }
}

namespace ClassIsland.Core.Abstractions.Services
{
    public interface INotificationProvider
    {
        Guid Id { get; }
        string Name { get; }
    }

    /// <summary>提醒服务：插件往里推一条，宿主（CI通）转给 STP/STI 渲染。</summary>
    public interface INotificationHostService
    {
        void RegisterNotificationProvider(object provider);
        bool IsNotificationsPlaying { get; }
    }

    /// <summary>主题服务：跟 STP 的深/浅色与主题色联动。</summary>
    public interface IThemeService
    {
        int CurrentRealThemeMode { get; set; }
        void SetTheme(int themeMode, Avalonia.Media.Color? primary);
        int AnimationLevel { get; set; }
        bool IsTransientDisabled { get; set; }
        bool UseNativeTitlebar { get; set; }
        event EventHandler<int>? ThemeUpdated;
    }
}

namespace ClassIsland.Core.Registry
{
    /// <summary>注册登记项：扩展方法只往 DI 里塞条目，宿主最后统一实例化。</summary>
    public sealed record CiComponentEntry(Type Component, Type? Settings);

    public sealed record CiSettingsPageEntry(Type Page);

    public sealed record CiNotificationProviderEntry(Type Provider, Type? Settings);
}

namespace ClassIsland.Core.Extensions.Registry
{
    using ClassIsland.Core.Registry;

    public static class ComponentRegistryExtensions
    {
        public static IServiceCollection AddComponent<TComponent>(this IServiceCollection services)
            where TComponent : class
        {
            services.AddSingleton(new CiComponentEntry(typeof(TComponent), null));
            return services;
        }

        public static IServiceCollection AddComponent<TComponent, TSettings>(this IServiceCollection services)
            where TComponent : class
        {
            services.AddSingleton(new CiComponentEntry(typeof(TComponent), typeof(TSettings)));
            return services;
        }
    }

    public static class SettingsWindowRegistryExtensions
    {
        public static IServiceCollection AddSettingsPage<T>(this IServiceCollection services)
            where T : class
        {
            services.AddSingleton(new CiSettingsPageEntry(typeof(T)));
            return services;
        }
    }

    public static class NotificationProviderRegistryExtensions
    {
        public static IServiceCollection AddNotificationProvider<TProvider>(this IServiceCollection services)
            where TProvider : class
        {
            services.AddSingleton(new CiNotificationProviderEntry(typeof(TProvider), null));
            return services;
        }

        public static IServiceCollection AddNotificationProvider<TProvider, TSettings>(this IServiceCollection services)
            where TProvider : class
        {
            services.AddSingleton(new CiNotificationProviderEntry(typeof(TProvider), typeof(TSettings)));
            return services;
        }
    }
}




