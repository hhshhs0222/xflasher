using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Xflasher.Core;

public class LoaderOption
{
    public string Type { get; set; }
    public string Label { get; set; }
    public static readonly LoaderOption[] All =
    {
        new() { Type = "fabric", Label = "Fabric" },
        new() { Type = "quilt", Label = "Quilt" },
        new() { Type = "forge", Label = "Forge" },
        new() { Type = "neoforge", Label = "NeoForge" }
    };
}

/// <summary>加载器安装：Fabric / Quilt 走官方 profile JSON；Forge / NeoForge 跑官方 installer。</summary>
public class LoaderService
{
    private const string FabricMeta = "https://meta.fabricmc.net/v2";
    private const string QuiltMeta = "https://meta.quiltmc.org/v3";
    private const string ForgeMeta = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
    private const string NeoForgeMeta = "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml";

    public async Task<List<string>> GetVersionsAsync(string type, string gameVersion)
    {
        switch (type)
        {
            case "fabric":
            {
                var list = await Http.GetJsonAsync<List<FabricLoaderEntry>>($"{FabricMeta}/versions/loader/{gameVersion}");
                return list.Select(x => x.Loader.Version).ToList();
            }
            case "quilt":
            {
                var list = await Http.GetJsonAsync<List<QuiltLoaderEntry>>($"{QuiltMeta}/versions/loader/{gameVersion}");
                return list.Select(x => x?.Loader?.Version).Where(v => !string.IsNullOrEmpty(v)).ToList();
            }
            case "forge":
            {
                var xml = await Http.GetStringAsync(ForgeMeta);
                var doc = XDocument.Parse(xml);
                return doc.Descendants("version").Select(v => v.Value)
                    .Where(v => v.StartsWith(gameVersion + "-", StringComparison.OrdinalIgnoreCase))
                    .Select(v => v[(gameVersion.Length + 1)..])
                    .Reverse().ToList();
            }
            case "neoforge":
            {
                var xml = await Http.GetStringAsync(NeoForgeMeta);
                var doc = XDocument.Parse(xml);
                var prefix = NeoForgePrefix(gameVersion);
                return doc.Descendants("version").Select(v => v.Value)
                    .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Reverse().ToList();
            }
        }
        return new List<string>();
    }

    private static string NeoForgePrefix(string gameVersion)
    {
        // 1.21.1 → 21.1.   1.20.6 → 20.6.   26.1 → 26.1.
        var m = Regex.Match(gameVersion, @"^1\.(\d+)(?:\.(\d+))?$");
        if (m.Success)
            return m.Groups[2].Success ? $"{m.Groups[1].Value}.{m.Groups[2].Value}." : $"{m.Groups[1].Value}.0.";
        return gameVersion.Split('.').First() + ".";
    }

    /// <summary>装 Fabric / Quilt：拿到 profile JSON，落盘成版本，再把它的库下下来。</summary>
    public async Task<InstalledVersion> InstallProfileLoaderAsync(string type, string gameVersion, string loaderVersion,
        DownloadQueue queue, Action<string> status)
    {
        var url = type == "fabric"
            ? $"{FabricMeta}/versions/loader/{gameVersion}/{loaderVersion}/profile/json"
            : $"{QuiltMeta}/versions/loader/{gameVersion}/{loaderVersion}/profile/json";

        status?.Invoke($"获取 {type} {loaderVersion} 的版本描述…");
        var json = await Http.GetStringAsync(url);
        var vj = JsonSerializer.Deserialize<VersionJson>(json, JsonOpts.Default);
        if (string.IsNullOrEmpty(vj.Id)) throw new Exception("加载器返回的版本描述里没有 id");

        var dir = Path.Combine(Paths.VersionsDir, vj.Id);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, vj.Id + ".json"), json);

        status?.Invoke("下载加载器依赖…");
        var tasks = new List<Task<DownloadItem>>();
        foreach (var lib in vj.Libraries.Where(l => VersionService.IsAllowed(l.Rules)))
        {
            var rel = VersionService.MavenToPath(lib.Name);
            if (string.IsNullOrEmpty(rel)) continue;
            var baseUrl = lib.Downloads?.Artifact?.Url;
            if (string.IsNullOrEmpty(baseUrl))
            {
                // profile JSON 里给的是 maven 根地址
                baseUrl = GetExtraUrl(json, lib.Name);
            }
            if (string.IsNullOrEmpty(baseUrl)) continue;

            var full = baseUrl.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : baseUrl.TrimEnd('/') + "/" + rel;
            var dest = Path.Combine(Paths.LibrariesDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(dest)) continue;
            tasks.Add(queue.EnqueueAsync($"{vj.Id} · {Path.GetFileName(dest)}", full, dest));
        }
        await Task.WhenAll(tasks);

        status?.Invoke($"{type} 安装完成：{vj.Id}");
        return new InstalledVersion
        {
            Id = vj.Id,
            Json = vj,
            Dir = dir,
            ClientJar = VersionService.ResolveClientJar(new InstalledVersion { Id = vj.Id, Json = vj }),
            NativesDir = Path.Combine(dir, "natives"),
            JavaMajor = await ResolveJavaAsync(vj),
            InstallTime = DateTime.UtcNow.Ticks,
            LoaderText = type == "fabric" ? "Fabric" : "Quilt"
        };
    }

    /// <summary>Fabric profile 里 library 的 url 字段可能只给 maven 根，这里从原始 JSON 补。</summary>
    private static string GetExtraUrl(string rawJson, string libName)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            foreach (var lib in doc.RootElement.GetProperty("libraries").EnumerateArray())
            {
                if (!lib.TryGetProperty("name", out var n) || n.GetString() != libName) continue;
                if (lib.TryGetProperty("url", out var u)) return u.GetString();
            }
        }
        catch { }
        return null;
    }

    /// <summary>Forge / NeoForge：下载官方 installer，用装好的 Java 跑 --installClient。</summary>
    public async Task<InstalledVersion> InstallInstallerAsync(string type, string gameVersion, string loaderVersion,
        DownloadQueue queue, Action<string> status, string javaExe)
    {
        string url, expectedPrefix;
        if (type == "forge")
        {
            var full = $"{gameVersion}-{loaderVersion}";
            url = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{full}/forge-{full}-installer.jar";
            expectedPrefix = $"{gameVersion}-forge";
        }
        else
        {
            url = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{loaderVersion}/neoforge-{loaderVersion}-installer.jar";
            expectedPrefix = "neoforge-";
        }

        var jar = Path.Combine(Paths.CacheDir, Path.GetFileName(url));
        status?.Invoke($"下载 {type} 安装器…");
        await queue.EnqueueAsync($"{type} 安装器 {loaderVersion}", url, jar);

        // Forge installer 需要一个 launcher_profiles.json 才肯装
        var profiles = Path.Combine(Paths.GameDir, "launcher_profiles.json");
        if (!File.Exists(profiles))
            await File.WriteAllTextAsync(profiles, "{\"profiles\":{}}");

        status?.Invoke($"{type} 安装器运行中（可能需要 1–3 分钟）…");
        var psi = new ProcessStartInfo(javaExe, $"-jar \"{jar}\" --installClient")
        {
            WorkingDirectory = Paths.GameDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi);
        var log = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) log.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) log.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        Log.Write("LOADER", log.ToString());

        if (p.ExitCode != 0)
            throw new Exception($"安装器退出码 {p.ExitCode}，日志末尾：{Tail(log.ToString(), 300)}");

        var installed = new VersionService().ScanInstalled()
            .Where(v => v.Id.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(v => v.InstallTime)
            .FirstOrDefault();
        if (installed == null) throw new Exception("安装器跑完了，但没找到生成的版本目录");

        status?.Invoke($"{type} 安装完成：{installed.Id}");
        return installed;
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    public static async Task<int> ResolveJavaAsync(VersionJson vj)
    {
        if (vj?.JavaVersion?.MajorVersion > 0) return vj.JavaVersion.MajorVersion;
        var parent = vj?.InheritsFrom;
        while (!string.IsNullOrEmpty(parent))
        {
            var pj = Path.Combine(Paths.VersionsDir, parent, parent + ".json");
            if (!File.Exists(pj)) break;
            var pv = JsonSerializer.Deserialize<VersionJson>(await File.ReadAllTextAsync(pj), JsonOpts.Default);
            if (pv?.JavaVersion?.MajorVersion > 0) return pv.JavaVersion.MajorVersion;
            parent = pv?.InheritsFrom;
        }
        return JavaManager.GuessMajor(vj?.Id ?? "");
    }

    private class FabricLoaderEntry
    {
        [JsonPropertyName("loader")] public FabricLoader Loader { get; set; }
    }
    private class FabricLoader
    {
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("stable")] public bool Stable { get; set; }
    }
    private class QuiltLoaderEntry
    {
        [JsonPropertyName("loader")] public QuiltLoader Loader { get; set; }
    }
    private class QuiltLoader
    {
        [JsonPropertyName("version")] public string Version { get; set; }
    }
}
