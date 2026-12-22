using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xflasher.Core;

// ================= 数据模型 =================

public class VersionManifest
{
    [JsonPropertyName("latest")] public LatestInfo Latest { get; set; }
    [JsonPropertyName("versions")] public List<VersionEntry> Versions { get; set; } = new();
}

public class LatestInfo
{
    [JsonPropertyName("release")] public string Release { get; set; }
    [JsonPropertyName("snapshot")] public string Snapshot { get; set; }
}

public class VersionEntry
{
    [JsonPropertyName("id")] public string Id { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; }
    [JsonPropertyName("sha1")] public string Sha1 { get; set; }
    [JsonPropertyName("releaseTime")] public DateTime ReleaseTime { get; set; }
    public string TypeText => Type switch
    {
        "release" => "正式版",
        "snapshot" => "快照",
        "old_beta" => "远古 Beta",
        "old_alpha" => "远古 Alpha",
        _ => Type
    };
}

public class VersionJson
{
    [JsonPropertyName("id")] public string Id { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; }
    [JsonPropertyName("inheritsFrom")] public string InheritsFrom { get; set; }
    [JsonPropertyName("mainClass")] public string MainClass { get; set; }
    [JsonPropertyName("minecraftArguments")] public string MinecraftArguments { get; set; }
    [JsonPropertyName("arguments")] public Arguments Arguments { get; set; }
    [JsonPropertyName("downloads")] public VersionDownloads Downloads { get; set; }
    [JsonPropertyName("javaVersion")] public JavaVersionInfo JavaVersion { get; set; }
    [JsonPropertyName("assetIndex")] public AssetIndexInfo AssetIndex { get; set; }
    [JsonPropertyName("assets")] public string Assets { get; set; }
    [JsonPropertyName("libraries")] public List<Library> Libraries { get; set; } = new();
}

public class Arguments
{
    [JsonPropertyName("game")] public List<JsonElement> Game { get; set; } = new();
    [JsonPropertyName("jvm")] public List<JsonElement> Jvm { get; set; } = new();
}

public class VersionDownloads
{
    [JsonPropertyName("client")] public DownloadFile Client { get; set; }
    [JsonPropertyName("server")] public DownloadFile Server { get; set; }
}

public class DownloadFile
{
    [JsonPropertyName("url")] public string Url { get; set; }
    [JsonPropertyName("sha1")] public string Sha1 { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; }
}

public class JavaVersionInfo
{
    [JsonPropertyName("component")] public string Component { get; set; }
    [JsonPropertyName("majorVersion")] public int MajorVersion { get; set; }
}

public class AssetIndexInfo
{
    [JsonPropertyName("id")] public string Id { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; }
    [JsonPropertyName("sha1")] public string Sha1 { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("totalSize")] public long TotalSize { get; set; }
}

public class AssetIndex
{
    [JsonPropertyName("objects")] public Dictionary<string, AssetObject> Objects { get; set; } = new();
    [JsonPropertyName("map_to_resources")] public bool MapToResources { get; set; }
}

public class AssetObject
{
    [JsonPropertyName("hash")] public string Hash { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
}

public class Library
{
    [JsonPropertyName("name")] public string Name { get; set; }
    [JsonPropertyName("downloads")] public LibraryDownloads Downloads { get; set; }
    [JsonPropertyName("natives")] public Dictionary<string, string> Natives { get; set; }
    [JsonPropertyName("rules")] public List<Rule> Rules { get; set; }
    [JsonPropertyName("extract")] public ExtractRule Extract { get; set; }
}

public class LibraryDownloads
{
    [JsonPropertyName("artifact")] public DownloadFile Artifact { get; set; }
    [JsonPropertyName("classifiers")] public Dictionary<string, DownloadFile> Classifiers { get; set; }
}

public class ExtractRule
{
    [JsonPropertyName("exclude")] public List<string> Exclude { get; set; }
}

public class Rule
{
    [JsonPropertyName("action")] public string Action { get; set; }
    [JsonPropertyName("os")] public OsRule Os { get; set; }
    [JsonPropertyName("features")] public Dictionary<string, bool> Features { get; set; }
}

public class OsRule
{
    [JsonPropertyName("name")] public string Name { get; set; }
    [JsonPropertyName("arch")] public string Arch { get; set; }
    [JsonPropertyName("version")] public string Version { get; set; }
}

public class InstalledVersion
{
    public string Id { get; set; }
    public VersionJson Json { get; set; }
    public string Dir { get; set; }
    public string ClientJar { get; set; }
    public List<string> Classpath { get; set; } = new();
    public string NativesDir { get; set; }
    public int JavaMajor { get; set; }
    public long InstallTime { get; set; }
    public string LoaderText { get; set; } = "原版";

    /// <summary>每个版本独立实例目录：存档、模组、设置互不干扰。</summary>
    public string InstanceDir => Path.Combine(Paths.GameDir, "instances", Id);
}

// ================= 服务 =================

public class VersionService
{
    public const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    public VersionManifest Cached { get; private set; }

    /// <summary>拿版本清单：永远先拉线上，成功就覆盖本地缓存；断网才用缓存。</summary>
    public async Task<VersionManifest> GetManifestAsync(bool force = false, Action<string> status = null)
    {
        var cache = Path.Combine(Paths.CacheDir, "version_manifest.json");
        try
        {
            status?.Invoke("正在获取版本清单…");
            var m = await Http.GetJsonAsync<VersionManifest>(ManifestUrl);
            if (m?.Versions?.Count > 0)
            {
                Directory.CreateDirectory(Paths.CacheDir);
                await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(m, JsonOpts.Default));
                Cached = m;
                status?.Invoke($"清单已更新，共 {m.Versions.Count} 个版本");
                return m;
            }
        }
        catch (Exception ex)
        {
            Log.Write("VER", "清单拉取失败: " + ex.Message);
            status?.Invoke("网络不可用，使用本地缓存清单");
        }

        if (File.Exists(cache))
        {
            Cached = JsonSerializer.Deserialize<VersionManifest>(await File.ReadAllTextAsync(cache), JsonOpts.Default);
            return Cached ?? new VersionManifest();
        }
        return new VersionManifest();
    }

    public static bool IsAllowed(List<Rule> rules)
    {
        if (rules == null || rules.Count == 0) return true;
        bool allow = false;
        foreach (var r in rules)
        {
            bool match = true;
            if (r.Os != null)
            {
                if (!string.IsNullOrEmpty(r.Os.Name) && r.Os.Name != "windows") match = false;
                if (!string.IsNullOrEmpty(r.Os.Arch) && r.Os.Arch == "x86" && Environment.Is64BitProcess) match = false;
            }
            if (r.Features != null && r.Features.Count > 0) match = false; // 我们不开 demo/quickPlay 之类特性
            if (match) allow = r.Action == "allow";
        }
        return allow;
    }

    public static string MavenToPath(string name)
    {
        // group:artifact:version[:classifier]
        var p = name.Split(':');
        if (p.Length < 3) return null;
        var group = p[0].Replace('.', '/');
        var artifact = p[1];
        var version = p[2];
        var classifier = p.Length > 3 ? "-" + p[3] : "";
        return $"{group}/{artifact}/{version}/{artifact}-{version}{classifier}.jar";
    }

    /// <summary>启动时按磁盘实际存在的文件重建 classpath（不能信安装时算的结果，可能还没落盘）。</summary>
    public static List<string> ResolveClasspath(InstalledVersion v)
    {
        var chain = new List<VersionJson>();
        var cur = v.Json;
        chain.Add(cur);
        var parentId = cur?.InheritsFrom;
        while (!string.IsNullOrEmpty(parentId))
        {
            var pj = Path.Combine(Paths.VersionsDir, parentId, parentId + ".json");
            if (!File.Exists(pj)) break;
            var pv = JsonSerializer.Deserialize<VersionJson>(File.ReadAllText(pj), JsonOpts.Default);
            chain.Insert(0, pv);
            parentId = pv.InheritsFrom;
        }

        var result = new List<string>();
        foreach (var vj in chain)
        {
            foreach (var lib in vj.Libraries.Where(l => IsAllowed(l.Rules)))
            {
                var rel = !string.IsNullOrEmpty(lib.Downloads?.Artifact?.Path)
                    ? lib.Downloads.Artifact.Path
                    : MavenToPath(lib.Name);
                if (string.IsNullOrEmpty(rel)) continue;
                var p = Path.Combine(Paths.LibrariesDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(p)) result.Add(p);
            }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>找真正存在的 client.jar（加载器版本的 jar 在父版目录里）。</summary>
    public static string ResolveClientJar(InstalledVersion v)
    {
        var id = v.Id;
        var candidates = new List<string>
        {
            Path.Combine(Paths.VersionsDir, id, id + ".jar")
        };
        var parent = v.Json?.InheritsFrom;
        while (!string.IsNullOrEmpty(parent))
        {
            candidates.Add(Path.Combine(Paths.VersionsDir, parent, parent + ".jar"));
            var pj = Path.Combine(Paths.VersionsDir, parent, parent + ".json");
            if (!File.Exists(pj)) break;
            parent = JsonSerializer.Deserialize<VersionJson>(File.ReadAllText(pj), JsonOpts.Default)?.InheritsFrom;
        }
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    private static int ResolveJavaMajorSync(VersionJson vj)
    {
        if (vj?.JavaVersion?.MajorVersion > 0) return vj.JavaVersion.MajorVersion;
        var parent = vj?.InheritsFrom;
        int guard = 0;
        while (!string.IsNullOrEmpty(parent) && guard++ < 5)
        {
            var pj = Path.Combine(Paths.VersionsDir, parent, parent + ".json");
            if (!File.Exists(pj)) break;
            try
            {
                var pv = JsonSerializer.Deserialize<VersionJson>(File.ReadAllText(pj), JsonOpts.Default);
                if (pv?.JavaVersion?.MajorVersion > 0) return pv.JavaVersion.MajorVersion;
                parent = pv?.InheritsFrom;
            }
            catch { break; }
        }
        return JavaManager.GuessMajor(vj?.Id ?? "");
    }

    public List<InstalledVersion> ScanInstalled()    {
        var list = new List<InstalledVersion>();
        if (!Directory.Exists(Paths.VersionsDir)) return list;
        foreach (var dir in Directory.GetDirectories(Paths.VersionsDir))
        {
            var id = Path.GetFileName(dir);
            var jf = Path.Combine(dir, id + ".json");
            if (!File.Exists(jf)) continue;
            try
            {
                var vj = JsonSerializer.Deserialize<VersionJson>(File.ReadAllText(jf), JsonOpts.Default);
                var loader = vj.InheritsFrom == null ? "原版"
                    : (vj.Id?.Contains("fabric", StringComparison.OrdinalIgnoreCase) == true ? "Fabric"
                    : vj.Id?.Contains("neoforge", StringComparison.OrdinalIgnoreCase) == true ? "NeoForge"
                    : vj.Id?.Contains("forge", StringComparison.OrdinalIgnoreCase) == true ? "Forge"
                    : "加载器");
                list.Add(new InstalledVersion
                {
                    Id = id,
                    Json = vj,
                    Dir = dir,
                    ClientJar = Path.Combine(dir, id + ".jar"),
                    NativesDir = Path.Combine(dir, "natives"),
                    JavaMajor = ResolveJavaMajorSync(vj),
                    InstallTime = new FileInfo(jf).LastWriteTimeUtc.Ticks,
                    LoaderText = loader
                });
            }
            catch { }
        }
        return list.OrderByDescending(v => v.InstallTime).ToList();
    }

    /// <summary>下载并安装一个版本，全部任务进同一个下载队列。</summary>
    public async Task<InstalledVersion> InstallAsync(VersionEntry entry, DownloadQueue queue,
        Action<string> status, CancellationToken ct = default)
    {
        var id = entry.Id;
        var dir = Path.Combine(Paths.VersionsDir, id);
        Directory.CreateDirectory(dir);

        status?.Invoke($"下载 {id} 版本描述…");
        var jsonPath = Path.Combine(dir, id + ".json");
        await queue.EnqueueAsync($"{id} · 版本 JSON", entry.Url, jsonPath, entry.Sha1);

        var vj = JsonSerializer.Deserialize<VersionJson>(await File.ReadAllTextAsync(jsonPath), JsonOpts.Default);

        // 继承链：把父版（原版）的库和参数补进来
        var mergedLibraries = new List<Library>(vj.Libraries);
        var parent = vj.InheritsFrom;
        while (!string.IsNullOrEmpty(parent))
        {
            var pj = Path.Combine(Paths.VersionsDir, parent, parent + ".json");
            if (!File.Exists(pj)) break;
            var pv = JsonSerializer.Deserialize<VersionJson>(await File.ReadAllTextAsync(pj), JsonOpts.Default);
            mergedLibraries.InsertRange(0, pv.Libraries);
            vj.AssetIndex ??= pv.AssetIndex;
            vj.JavaVersion ??= pv.JavaVersion;
            vj.Downloads ??= pv.Downloads;
            parent = pv.InheritsFrom;
        }

        // client.jar
        var clientJar = Path.Combine(dir, id + ".jar");
        var baseJarId = vj.InheritsFrom ?? id;
        if (vj.Downloads?.Client != null && vj.InheritsFrom == null)
        {
            status?.Invoke($"下载 {id} 客户端…");
            await queue.EnqueueAsync($"{id} · client.jar", vj.Downloads.Client.Url, clientJar, vj.Downloads.Client.Sha1, vj.Downloads.Client.Size);
        }
        else if (vj.InheritsFrom != null)
        {
            var baseJar = Path.Combine(Paths.VersionsDir, baseJarId, baseJarId + ".jar");
            clientJar = File.Exists(baseJar) ? baseJar : clientJar;
        }

        // 库文件
        var classpath = new List<string>();
        var nativesDir = Path.Combine(dir, "natives");
        Directory.CreateDirectory(nativesDir);
        int i = 0;
        var allowed = mergedLibraries.Where(l => IsAllowed(l.Rules)).ToList();

        foreach (var lib in allowed)
        {
            i++;
            ct.ThrowIfCancellationRequested();
            var art = lib.Downloads?.Artifact;
            if (art != null && !string.IsNullOrEmpty(art.Url))
            {
                var rel = !string.IsNullOrEmpty(art.Path) ? art.Path : MavenToPath(lib.Name);
                if (rel == null) continue;
                var dest = Path.Combine(Paths.LibrariesDir, rel.Replace('/', Path.DirectorySeparatorChar));
                status?.Invoke($"下载依赖 {i}/{allowed.Count}：{Path.GetFileName(dest)}");
                queue.Enqueue($"{id} · {Path.GetFileName(dest)}", art.Url, dest, art.Sha1, art.Size);
                classpath.Add(dest);
            }

            // 平台 natives
            if (lib.Natives != null && lib.Natives.TryGetValue("windows", out var classifier))
            {
                var key = classifier.Replace("${arch}", Environment.Is64BitProcess ? "64" : "32");
                if (lib.Downloads?.Classifiers != null && lib.Downloads.Classifiers.TryGetValue(key, out var nat))
                {
                    var zip = Path.Combine(Paths.CacheDir, "natives", $"{Hashes.Sha1String(lib.Name)}.zip");
                    var item = queue.Enqueue($"{id} · natives {lib.Name}", nat.Url, zip, nat.Sha1, nat.Size);
                    _ = Task.Run(async () =>
                    {
                        await WaitFor(item);
                        if (!File.Exists(zip)) return;
                        try
                        {
                            using var za = ZipFile.OpenRead(zip);
                            foreach (var e in za.Entries)
                            {
                                if (string.IsNullOrEmpty(e.Name)) continue;
                                if (lib.Extract?.Exclude != null &&
                                    lib.Extract.Exclude.Any(x => e.FullName.StartsWith(x))) continue;
                                e.ExtractToFile(Path.Combine(nativesDir, e.Name), true);
                            }
                        }
                        catch (Exception ex) { Log.Write("NAT", $"{lib.Name}: {ex.Message}"); }
                    });
                }
            }
        }

        // 资源文件（音效、语言、字体）
        if (vj.AssetIndex != null)
        {
            var indexDest = Path.Combine(Paths.AssetsDir, "indexes", (vj.AssetIndex.Id ?? vj.Assets ?? "legacy") + ".json");
            status?.Invoke("下载资源索引…");
            try
            {
                await queue.EnqueueAsync($"{id} · 资源索引", vj.AssetIndex.Url, indexDest, vj.AssetIndex.Sha1, vj.AssetIndex.Size);
                var idx = JsonSerializer.Deserialize<AssetIndex>(await File.ReadAllTextAsync(indexDest), JsonOpts.Default);
                if (idx?.Objects != null)
                {
                    int total = idx.Objects.Count, n = 0;
                    foreach (var kv in idx.Objects)
                    {
                        n++;
                        if (n % 200 == 0) status?.Invoke($"排队资源文件 {n}/{total}…");
                        var obj = kv.Value;
                        var dest = Path.Combine(Paths.AssetsDir, "objects", obj.Hash[..2], obj.Hash);
                        if (File.Exists(dest)) continue;
                        queue.Enqueue($"{id} · 资源 {obj.Hash[..8]}",
                            $"https://resources.download.minecraft.net/{obj.Hash[..2]}/{obj.Hash}", dest, obj.Hash, obj.Size);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("ASSET", ex.Message);
                status?.Invoke("资源索引下载失败，游戏仍可启动（无音效/语言可能不全）");
            }
        }

        var result = new InstalledVersion
        {
            Id = id,
            Json = vj,
            Dir = dir,
            ClientJar = clientJar,
            Classpath = classpath.Where(File.Exists).ToList(),
            NativesDir = nativesDir,
            JavaMajor = vj.JavaVersion?.MajorVersion > 0 ? vj.JavaVersion.MajorVersion : JavaManager.GuessMajor(id),
            InstallTime = DateTime.UtcNow.Ticks
        };
        if (!string.IsNullOrEmpty(vj.InheritsFrom)) result.LoaderText = "加载器版本";
        status?.Invoke($"{id} 安装完成");
        Log.Write("VER", $"安装完成 {id}，依赖 {classpath.Count} 个");
        return result;
    }

    private static async Task WaitFor(DownloadItem item)
    {
        for (int i = 0; i < 600; i++)
        {
            if (item.State == DownloadState.Done || item.State == DownloadState.Failed) return;
            await Task.Delay(300);
        }
    }
}
