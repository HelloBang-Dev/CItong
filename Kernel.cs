// CI通原生内核：自己声明 ClassIsland 的插件契约，插件包里的 dll 绑到本程序集，
// 不借本机安装的 ClassIsland，也不另开 CI 进程。
using Avalonia.Controls;

namespace ClassIsland.Core.Abstractions.Plugin
{
    /// <summary>插件入口契约。</summary>
    public interface IPlugin
    {
        void Initialize(object host);
        void OnEnable();
        void OnDisable();
    }

    /// <summary>插件基类：生命周期 + 拿得到宿主 API。</summary>
    public abstract class PluginBase : IPlugin
    {
        public object? Api { get; private set; }

        public virtual void Initialize(object host) => Api = host;
        public virtual void OnEnable() { }
        public virtual void OnDisable() { }
    }
}

namespace ClassIsland.Core.Abstractions.Components
{
    /// <summary>顶栏/主界面组件：给它一块位置，它自己画。</summary>
    public interface IComponent
    {
        string Name { get; }
        string Glyph { get; }
        Control CreateView();
    }
}

namespace ClassIsland.Core.Abstractions.Services
{
    /// <summary>提醒服务：插件往里推一条，宿主负责弹出来。</summary>
    public interface INotifyService
    {
        void Show(string title, string message);
    }
}

namespace ClassIsland.Core.Attributes
{
    [System.AttributeUsage(System.AttributeTargets.Class)]
    public sealed class PluginMetadataAttribute : System.Attribute
    {
        public PluginMetadataAttribute(string id, string name, string description = "")
        {
            Id = id;
            Name = name;
            Description = description;
        }

        public string Id { get; }
        public string Name { get; }
        public string Description { get; }
    }

    /// <summary>标在组件类上，宿主据此决定它进哪条栏。</summary>
    [System.AttributeUsage(System.AttributeTargets.Class)]
    public sealed class ComponentInfoAttribute : System.Attribute
    {
        public ComponentInfoAttribute(string name, string glyph = "\uE9D9")
        {
            Name = name;
            Glyph = glyph;
        }

        public string Name { get; }
        public string Glyph { get; }
    }
}
