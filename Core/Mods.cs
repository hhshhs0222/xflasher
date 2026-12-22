using System.Text.Json.Serialization;

namespace Xflasher.Core;

public class ModrinthHit
{
    [JsonPropertyName("project_id")] public string ProjectId { get; set; }
    [JsonPropertyName("slug")] public string Slug { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; }
    [JsonPropertyName("description")] public string Description { get; set; }
    [JsonPropertyName("icon_url")] public string IconUrl { get; set; }
    [JsonPropertyName("downloads")] public long Downloads { get; set; }
    [JsonPropertyName("author")] public string Author { get; set; }
    public string DownloadsText => BytesText(Downloads);
    private static string BytesText(long n) => n >= 1_000_000 ? (n / 1_000_000.0).ToString("0.0") + "M"
        : n >= 1000 ? (n / 1000.0).ToString("0") + "k" : n.ToString();
}

public class ModrinthSearchResult
{
    [JsonPropertyName("hits")] public List<ModrinthHit> Hits { get; set; } = new();
    [JsonPropertyName("total_hits")] public int TotalHits { get; set; }
}

public class ModrinthFile
{
    [JsonPropertyName("url")] public string Url { get; set; }
    [JsonPropertyName("filename")] public string Filename { get; set; }
    [JsonPropertyName("primary")] public bool Primary { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("hashes")] public Dictionary<string, string> Hashes { get; set; }
}

public class ModrinthDependency
{
    [JsonPropertyName("project_id")] public string ProjectId { get; set; }
    [JsonPropertyName("version_id")] public string VersionId { get; set; }
    [JsonPropertyName("dependency_type")] public string DependencyType { get; set; }
}

public class ModrinthVersion
{
    [JsonPropertyName("id")] public string Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; }
    [JsonPropertyName("version_number")] public string VersionNumber { get; set; }
    [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; } = new();
    [JsonPropertyName("loaders")] public List<string> Loaders { get; set; } = new();
    [JsonPropertyName("files")] public List<ModrinthFile> Files { get; set; } = new();
    [JsonPropertyName("dependencies")] public List<ModrinthDependency> Dependencies { get; set; } = new();
}

public class ModrinthClient
{
    private const string Api = "https://api.modrinth.com/v2";

    public async Task<List<ModrinthHit>> SearchAsync(string query, string gameVersion = null, string loader = null, int limit = 20)
    {
        var facets = new List<string> { "[\"project_type:mod\"]" };
        if (!string.IsNullOrEmpty(gameVersion)) facets.Add($"[\"versions:{gameVersion}\"]");
        if (!string.IsNullOrEmpty(loader)) facets.Add($"[\"categories:{loader}\"]");

        var url = $"{Api}/search?query={Uri.EscapeDataString(query ?? "")}&limit={limit}" +
                  $"&facets={Uri.EscapeDataString("[" + string.Join(",", facets) + "]")}";
        var r = await Http.GetJsonAsync<ModrinthSearchResult>(url);
        return r?.Hits ?? new List<ModrinthHit>();
    }

    public async Task<List<ModrinthVersion>> GetVersionsAsync(string projectId, string gameVersion = null, string loader = null)
    {
        var url = $"{Api}/project/{projectId}/version";
        var q = new List<string>();
        if (!string.IsNullOrEmpty(gameVersion)) q.Add($"game_versions={Uri.EscapeDataString($"[\"{gameVersion}\"]")}");
        if (!string.IsNullOrEmpty(loader)) q.Add($"loaders={Uri.EscapeDataString($"[\"{loader}\"]")}");
        if (q.Count > 0) url += "?" + string.Join("&", q);
        return await Http.GetJsonAsync<List<ModrinthVersion>>(url) ?? new List<ModrinthVersion>();
    }

    /// <summary>安装一个模组，并把它的必需前置一起装上。</summary>
    public async Task<int> InstallAsync(ModrinthVersion version, string modsDir, DownloadQueue queue,
        string gameVersion, string loader, HashSet<string> installed, Action<string> status = null)
    {
        Directory.CreateDirectory(modsDir);
        int count = 0;

        var file = version.Files.FirstOrDefault(f => f.Primary) ?? version.Files.FirstOrDefault();
        if (file == null) return 0;

        var dest = Path.Combine(modsDir, file.Filename);
        var sha1 = file.Hashes != null && file.Hashes.TryGetValue("sha1", out var s) ? s : null;
        queue.Enqueue($"{version.Name} · {file.Filename}", file.Url, dest, sha1, file.Size);
        installed.Add(version.Id);
        count++;

        foreach (var dep in version.Dependencies ?? new List<ModrinthDependency>())
        {
            if (dep.DependencyType != "required") continue;
            if (dep.VersionId != null && installed.Contains(dep.VersionId)) continue;
            try
            {
                status?.Invoke($"安装前置 {dep.ProjectId?[..Math.Min(8, dep.ProjectId.Length)]}…");
                var versions = await GetVersionsAsync(dep.ProjectId, gameVersion, loader);
                var pick = versions.FirstOrDefault();
                if (pick == null) continue;
                count += await InstallAsync(pick, modsDir, queue, gameVersion, loader, installed, status);
            }
            catch (Exception ex) { Log.Write("MOD", "前置安装失败: " + ex.Message); }
        }
        return count;
    }
}

public class ModEntry
{
    public string FilePath { get; set; }
    public string FileName { get; set; }
    public bool Enabled { get; set; }
    public long Size { get; set; }
    public string SizeText => Bytes.Human(Size);
    public string Display => Path.GetFileNameWithoutExtension(FileName);
}

public class ModsManager
{
    public static string ModsDir(string versionId) => Path.Combine(Paths.GameDir, "instances", versionId, "mods");

    public List<ModEntry> List(string versionId)
    {
        var dir = ModsDir(versionId);
        if (!Directory.Exists(dir)) return new List<ModEntry>();
        return Directory.GetFiles(dir, "*.jar*")
            .Select(f => new ModEntry
            {
                FilePath = f,
                FileName = Path.GetFileName(f),
                Enabled = f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase),
                Size = new FileInfo(f).Length
            })
            .OrderByDescending(m => m.Enabled).ThenBy(m => m.FileName)
            .ToList();
    }

    public void SetEnabled(ModEntry m, bool enabled)
    {
        var target = enabled
            ? (m.FilePath.EndsWith(".disabled") ? m.FilePath[..^9] : m.FilePath)
            : (m.FilePath.EndsWith(".disabled") ? m.FilePath : m.FilePath + ".disabled");
        if (target != m.FilePath) File.Move(m.FilePath, target, true);
        m.FilePath = target;
        m.FileName = Path.GetFileName(target);
        m.Enabled = enabled;
    }

    public void Delete(ModEntry m) { try { File.Delete(m.FilePath); } catch { } }

    public ModEntry Import(string versionId, string sourcePath)
    {
        var dir = ModsDir(versionId);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, Path.GetFileName(sourcePath));
        File.Copy(sourcePath, dest, true);
        return new ModEntry
        {
            FilePath = dest,
            FileName = Path.GetFileName(dest),
            Enabled = true,
            Size = new FileInfo(dest).Length
        };
    }

    /// <summary>从版本 id 推断加载器，给模组搜索用。</summary>
    public static string DetectLoader(string versionId)
    {
        var v = versionId.ToLowerInvariant();
        if (v.Contains("fabric")) return "fabric";
        if (v.Contains("neoforge")) return "neoforge";
        if (v.Contains("forge")) return "forge";
        if (v.Contains("quilt")) return "quilt";
        return "fabric";
    }
}
