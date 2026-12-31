// CI通原生内核：这里自己声明 ClassIsland 的插件契约，插件包里的 dll 绑到本程序集，
// 不需要本机装 ClassIsland，也不去借它的 Core。
namespace ClassIsland.Core.Abstractions.Plugin
{
    /// <summary>ClassIsland 插件入口契约（最小面）。</summary>
    public interface IPlugin
    {
        void Initialize(object host);
        void OnEnable();
        void OnDisable();
    }

    /// <summary>ClassIsland 插件基类（最小面）：只保留生命周期。</summary>
    public abstract class PluginBase : IPlugin
    {
        public virtual void Initialize(object host) { }
        public virtual void OnEnable() { }
        public virtual void OnDisable() { }
    }
}

namespace ClassIsland.Core.Attributes
{
    /// <summary>插件清单特性，包里入口类常带这个。</summary>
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
}
