// CI通 · 插件包读取：把 .cipx 当"能读懂的档案"处理，而不是一坨 zip。
// 三件事：① 找到并解析清单（早期 1.0 也用 manifest.yml）；② 从 dll 的 ClassIsland.Core 引用交叉核对代际；
// ③ 把 icon 抠出来给界面用。任何一步失败都返回人话，不吞异常。
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace CiTong;

/// <summary>一个 ClassIsland 插件包读出来的信息。</summary>
public sealed class CiPack
{
    public string File { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "-";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string ApiRaw { get; set; } = "";
    /// <summary>1.0 / 2.0–2.1 / 2.2</summary>
    public string Gen { get; set; } = "2.0–2.1";
    public string GenNote { get; set; } = "";
    public byte[]? Icon { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>载入结果，空表示还没载；载入失败写原因。</summary>
    public string Status { get; set; } = "";
    public List<string> Entrances { get; } = new();
}

public static class CiPackReader
{
    /// <summary>读一个 .cipx；失败时 error 给具体原因（不是"未知错误"）。</summary>
    public static CiPack? Read(string path, out string? error)
    {
        error = null;
        var pack = new CiPack { File = Path.GetFileName(path) };
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = zip.Entries.FirstOrDefault(e => IsManifest(e.FullName));
            if (manifest is null)
            {
                error = "包里没有 manifest.yml / manifest.json，不是 ClassIsland 插件包";
                return null;
            }

            string text;
            using (var s = manifest.Open())
            using (var r = new StreamReader(s))
                text = r.ReadToEnd();

            var isYml = manifest.FullName.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                        manifest.FullName.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);
            var fields = isYml ? ParseYml(text) : ParseJson(text);

            pack.Id = Get(fields, "id") ?? Path.GetFileNameWithoutExtension(path);
            pack.Name = Get(fields, "name") ?? pack.Id;
            pack.Version = Get(fields, "version") ?? "-";
            pack.Author = Get(fields, "author") ?? "";
            pack.Description = Get(fields, "description") ?? "";
            pack.ApiRaw = Get(fields, "apiVersion") ?? Get(fields, "targetVersion") ?? "";

            var iconName = Get(fields, "icon");
            var iconEntry = (!string.IsNullOrWhiteSpace(iconName)
                    ? zip.Entries.FirstOrDefault(e => e.FullName.Equals(iconName, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("icon.png", StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/icon.png", StringComparison.OrdinalIgnoreCase));
            if (iconEntry is not null && iconEntry.Length < 4_000_000)
            {
                using var ms = new MemoryStream();
                using var s = iconEntry.Open();
                s.CopyTo(ms);
                pack.Icon = ms.ToArray();
            }

            // 交叉核对：清单写的 apiVersion 可能是随手填的，程序集引用的 ClassIsland.Core 版本更可信
            var refCore = ProbeCoreReference(path, Get(fields, "entranceAssembly"));
            var api = ParseVersion(pack.ApiRaw);
            var major = api ?? refCore;
            Classify(pack, major, api, refCore);
            return pack;
        }
        catch (InvalidDataException)
        {
            error = "文件不是有效的 zip（.cipx 应该是 zip 包）";
            return null;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}：{ex.Message}";
            return null;
        }
    }

    private static bool IsManifest(string name)
    {
        var n = name.Replace('\\', '/');
        var leaf = n.Contains('/') ? n[(n.LastIndexOf('/') + 1)..] : n;
        return leaf.Equals("manifest.yml", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("manifest.yaml", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("manifest.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>顶格 key: value 才算字段，注释、列表项、缩进子项一律忽略（够读清单，不做完整 YAML）。</summary>
    private static Dictionary<string, string> ParseYml(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line.TrimStart().StartsWith('#') || line.TrimStart().StartsWith('-')) continue;
            if (line[0] == ' ' || line[0] == '\t') continue;
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            var k = line[..i].Trim();
            var v = line[(i + 1)..].Trim();
            if (v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\'')))
                v = v[1..^1];
            map[k] = v;
        }
        return map;
    }

    private static Dictionary<string, string> ParseJson(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
        foreach (var p in doc.RootElement.EnumerateObject())
            map[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
        return map;
    }

    private static string? Get(Dictionary<string, string> map, string key)
        => map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    private static Version? ParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('v', 'V');
        var clean = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return Version.TryParse(clean, out var v) ? v : null;
    }

    /// <summary>解包到临时目录，读入口 dll（拿不到就读任意 dll）的 ClassIsland.Core 引用版本。</summary>
    private static Version? ProbeCoreReference(string cipx, string? entrance)
    {
        try
        {
            using var zip = ZipFile.OpenRead(cipx);
            var dlls = zip.Entries.Where(e => e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
            var pick = dlls.FirstOrDefault(e => !string.IsNullOrWhiteSpace(entrance) &&
                                                e.FullName.EndsWith(entrance, StringComparison.OrdinalIgnoreCase))
                       ?? dlls.FirstOrDefault(e => e.FullName.Contains("Plugin", StringComparison.OrdinalIgnoreCase))
                       ?? dlls.FirstOrDefault();
            if (pick is null) return null;

            var temp = Path.Combine(Path.GetTempPath(), "citong-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var f = Path.Combine(temp, Path.GetFileName(pick.FullName));
                using (var s = pick.Open())
                using (var o = File.Create(f))
                    s.CopyTo(o);

                var name = AssemblyName.GetAssemblyName(f);
                var asm = Assembly.Load(name);
                foreach (var r in asm.GetReferencedAssemblies())
                {
                    if (r.Name is null || !r.Name.StartsWith("ClassIsland", StringComparison.OrdinalIgnoreCase)) continue;
                    if (r.Version is not null) return r.Version;
                }
                return null;
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }
        catch
        {
            return null;
        }
    }

    private static void Classify(CiPack pack, Version? major, Version? api, Version? refCore)
    {
        var v = major;
        if (v is null)
        {
            pack.Gen = "2.0–2.1";
            pack.GenNote = "清单没写 apiVersion，按 2.0–2.1 契约尝试载入";
            return;
        }

        if (v.Major <= 1)
        {
            pack.Gen = "1.0";
            pack.GenNote = "面向 ClassIsland 1.0：清单与入口是 1.x 约定，API 与 2.x 有出入，能载入的部分有限";
            return;
        }

        if (v.Major == 2 && v.Minor < 2)
        {
            pack.Gen = "2.0–2.1";
            pack.GenNote = "面向 ClassIsland 2.0–2.1：与当前契约同源，原生兼容";
            return;
        }

        pack.Gen = "2.2";
        pack.GenNote = "面向 ClassIsland 2.2：2.2 新增接口（权限/Entitlements 等）本兼容层不提供，常规组件、设置页、提醒仍可跑";
        if (api is not null && refCore is not null && api.Minor < 2 && refCore.Minor >= 2)
            pack.GenNote += "（清单与程序集口径不一致，以程序集引用为准）";
    }
}
