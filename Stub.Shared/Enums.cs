namespace ClassIsland.Shared.Enums
{
    /// <summary>课表时间状态：插件（如 ClassReset）会拿它判断当前是不是上课中。</summary>
    public enum TimeState
    {
        None = 0,
        OnClass = 1,
        Breaking = 2,
        PreparingOnClass = 3,
        OnClassThenBreaking = 4
    }
}

namespace ClassIsland.Shared
{
    /// <summary>插件拿它取宿主服务（ClassIsland 里由 App 实现）。这里只留契约形状。</summary>
    public interface IAppHost
    {
        IServiceProvider Host { get; }
        object? GetService(Type type);
        T? TryGetService<T>() where T : class;
    }
}
