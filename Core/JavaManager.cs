using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Serialization;

namespace Xflasher.Core;

public class JavaInstall
{
    public int Major { get; set; }
    public string Path { get; set; }       // javaw.exe 完整路径
    public string Source { get; set; }     // Mojang / Adoptium / 系统
    public string Display => $"Java {Major}  ·  {Source}";
}

/// <summary>Java 全权管理：自动识别版本需求、自动下载 8/11/16/17/21/25，缺失时给结论。</summary>
public class JavaManager
{
    private const string AllUrl =
        "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";

    private static readonly Dictionary<int, string> ComponentMap = new()
    {
        [8] = "jre-legacy",
        [16] = "java-runtime-alpha",
        [17] = "java-runtime-gamma",
        [21] = "java-runtime-delta",
        [25] = "java-runtime-epsilon"
    };

    /// <summary>版本 JSON 没写 javaVersion 时按游戏版本推断。</summary>
    public static int GuessMajor(string versionId)
    {
        var v = versionId.ToLowerInvariant();
        if (v.StartsWith("26.") || v.StartsWith("25.")) return 25;
        if (v.StartsWith("1.21") || v.StartsWith("1.20.5") || v.StartsWith("1.20.6")) return 21;
        if (v.StartsWith("1.20") || v.StartsWith("1.19") || v.StartsWith("1.18")) return 17;
        if (v.StartsWith("1.17")) return 16;
        return 8;
    }

    public List<JavaInstall> Detect()
    {
        var list = new List<JavaInstall>();

        if (Directory.Exists(Paths.JavaDir))
        {
            foreach (var dir in Directory.GetDirectories(Paths.JavaDir))
            {
                var exe = Path.Combine(dir, "bin", "javaw.exe");
                if (!File.Exists(exe)) exe = Path.Combine(dir, "bin", "java.exe");
                if (!File.Exists(exe)) continue;
                var major = ReadMajorFromRelease(dir) ?? 0;
                list.Add(new JavaInstall { Major = major, Path = exe, Source = "Xflasher 内置" });
            }
        }

        var roots = new List<string>();
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var b in new[] { pf, pf86 })
        {
            if (string.IsNullOrEmpty(b)) continue;
            roots.Add(Path.Combine(b, "Java"));
            roots.Add(Path.Combine(b, "Eclipse Adoptium"));
            roots.Add(Path.Combine(b, "Microsoft"));
            roots.Add(Path.Combine(b, "Zulu"));
            roots.Add(Path.Combine(b, "BellSoft"));
        }

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(javaHome) && Directory.Exists(javaHome)) roots.Add(javaHome);

        foreach (var root in roots.Where(Directory.Exists))
        {
            // 只看根目录和它的一级子目录，绝不递归扫 Program Files（那里有几十万个文件，扫一次能卡几分钟）
            var candidates = new List<string> { root };
            try { candidates.AddRange(Directory.GetDirectories(root)); }
            catch { }
            foreach (var d in candidates.Take(40))
            {
                var exe = Path.Combine(d, "bin", "javaw.exe");
                if (!File.Exists(exe)) continue;
                list.Add(new JavaInstall { Major = ReadMajorFromRelease(d) ?? 0, Path = exe, Source = "系统" });
            }
        }

        return list.GroupBy(j => j.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    private static int? ReadMajorFromRelease(string dir)
    {
        try
        {
            var rel = Path.Combine(dir, "release");
            if (!File.Exists(rel)) return null;
            foreach (var line in File.ReadAllLines(rel))
            {
                if (!line.StartsWith("JAVA_VERSION=")) continue;
                var v = line.Substring(13).Trim('"');
                var first = v.Split('.')[0];
                if (int.TryParse(first, out var m)) return m;
            }
        }
        catch { }
        return null;
    }

    /// <summary>确保指定大版本 Java 可用，返回 javaw.exe 路径。</summary>
    public async Task<string> EnsureJavaAsync(int major, DownloadQueue queue, Action<string> status)
    {
        var existing = Detect().FirstOrDefault(j => j.Major == major);
        if (existing != null && File.Exists(existing.Path))
        {
            status?.Invoke($"已找到 Java {major}");
            return existing.Path;
        }

        if (ComponentMap.TryGetValue(major, out var comp))
        {
            try
            {
                status?.Invoke($"从 Mojang 安装 Java {major}…");
                return await InstallMojangRuntimeAsync(comp, major, queue, status);
            }
            catch (Exception ex)
            {
                Log.Write("JAVA", $"Mojang 运行时 {comp} 失败: {ex.Message}，转 Adoptium");
            }
        }

        status?.Invoke($"从 Adoptium 安装 Java {major}…");
        return await InstallAdoptiumAsync(major, queue, status);
    }

    private async Task<string> InstallMojangRuntimeAsync(string comp, int major, DownloadQueue queue, Action<string> status)
    {
        var all = await Http.GetJsonAsync<Dictionary<string, Dictionary<string, List<JavaRuntimeEntry>>>>(AllUrl);
        if (!all.TryGetValue("windows-x64", out var plat) || !plat.TryGetValue(comp, out var entries) || entries.Count == 0)
            throw new InvalidOperationException($"Mojang 运行时清单里没有 {comp}");

        var manifestUrl = entries[0].Manifest.Url;
        var manifest = await Http.GetJsonAsync<RuntimeManifest>(manifestUrl);

        var baseDir = Path.Combine(Paths.JavaDir, comp);
        Directory.CreateDirectory(baseDir);

        int idx = 0, total = manifest.Files.Count;
        var pending = new List<Task<DownloadItem>>();
        foreach (var kv in manifest.Files)
        {
            var rel = kv.Key.Replace('/', Path.DirectorySeparatorChar);
            var meta = kv.Value;
            var dest = Path.Combine(baseDir, rel);
            idx++;

            if (meta.Type == "directory")
            {
                Directory.CreateDirectory(dest);
                continue;
            }
            if (meta.Type != "file" || meta.Downloads?.Raw == null) continue;

            status?.Invoke($"Java {major}：{idx}/{total} {Path.GetFileName(rel)}");
            pending.Add(queue.EnqueueAsync($"Java {major} · {Path.GetFileName(rel)}",
                meta.Downloads.Raw.Url, dest, meta.Downloads.Raw.Sha1, meta.Downloads.Raw.Size));
        }

        // 等所有文件真落盘再返回，否则 java.exe 只是个壳，跑起来会没有 JVM
        await Task.WhenAll(pending);
        var failed = pending.Count(t => t.Result.State == DownloadState.Failed);
        if (failed > 0) throw new InvalidOperationException($"Java {major} 有 {failed} 个文件下载失败");

        var javaw = Path.Combine(baseDir, "bin", "javaw.exe");
        var java = Path.Combine(baseDir, "bin", "java.exe");
        if (!File.Exists(java)) throw new InvalidOperationException("Java 解包未完成或下载失败");

        status?.Invoke($"Java {major} 就绪");
        return File.Exists(javaw) ? javaw : java;
    }

    private async Task<string> InstallAdoptiumAsync(int major, DownloadQueue queue, Action<string> status)
    {
        var api = $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture=x64&image_type=jre&os=windows&vendor=eclipse";
        var list = await Http.GetJsonAsync<List<AdoptiumAsset>>(api);
        if (list == null || list.Count == 0) throw new InvalidOperationException($"Adoptium 没有 Java {major} 的 Windows x64 JRE");

        var pkg = list[0].Binary.Package;
        var zipPath = Path.Combine(Paths.CacheDir, $"temurin-{major}.zip");
        if (!File.Exists(zipPath) || new FileInfo(zipPath).Length == 0)
        {
            status?.Invoke($"下载 Java {major}（{Bytes.Human(pkg.Size)}）…");
            await queue.EnqueueAsync($"Java {major} 安装包", pkg.Link, zipPath, pkg.Checksum);
        }

        var target = Path.Combine(Paths.JavaDir, $"temurin-{major}");
        if (Directory.Exists(target)) Directory.Delete(target, true);
        ZipFile.ExtractToDirectory(zipPath, target, true);

        var found = Directory.GetFiles(target, "java.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (found == null) throw new InvalidOperationException("Adoptium 包解压后找不到 java.exe");

        status?.Invoke($"Java {major} 就绪（Adoptium）");
        var javaw = Path.Combine(Path.GetDirectoryName(found)!, "javaw.exe");
        return File.Exists(javaw) ? javaw : found;
    }

    public static string RunVersion(string javaExe)
    {
        try
        {
            // javaw.exe 是 GUI 子系统，-version 不输出任何东西，必须换成 java.exe 才有输出
            var exe = javaExe;
            if (exe.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase))
            {
                var console = Path.Combine(Path.GetDirectoryName(exe) ?? "", "java.exe");
                if (File.Exists(console)) exe = console;
            }
            var psi = new ProcessStartInfo(exe, "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit(4000);
            var line = err.Split('\n').FirstOrDefault(l => l.Contains("version")) ?? err;
            return line.Trim();
        }
        catch (Exception ex) { return "无法执行: " + ex.Message; }
    }

    private class JavaRuntimeEntry
    {
        [JsonPropertyName("manifest")] public RuntimeRef Manifest { get; set; }
        [JsonPropertyName("version")] public RuntimeVersion Version { get; set; }
    }
    private class RuntimeRef { [JsonPropertyName("url")] public string Url { get; set; } }
    private class RuntimeVersion { [JsonPropertyName("name")] public string Name { get; set; } }
    private class RuntimeManifest { [JsonPropertyName("files")] public Dictionary<string, RuntimeFile> Files { get; set; } = new(); }
    private class RuntimeFile
    {
        [JsonPropertyName("type")] public string Type { get; set; }
        [JsonPropertyName("downloads")] public RuntimeDownloads Downloads { get; set; }
    }
    private class RuntimeDownloads { [JsonPropertyName("raw")] public RawFile Raw { get; set; } }
    private class RawFile
    {
        [JsonPropertyName("url")] public string Url { get; set; }
        [JsonPropertyName("sha1")] public string Sha1 { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
    }
    private class AdoptiumAsset { [JsonPropertyName("binary")] public AdoptiumBinary Binary { get; set; } }
    private class AdoptiumBinary { [JsonPropertyName("package")] public AdoptiumPackage Package { get; set; } }
    private class AdoptiumPackage
    {
        [JsonPropertyName("link")] public string Link { get; set; }
        [JsonPropertyName("checksum")] public string Checksum { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
    }
}
