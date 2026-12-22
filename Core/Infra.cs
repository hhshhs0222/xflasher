using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Http;

namespace Xflasher.Core;

/// <summary>所有落盘位置。用户数据全部在 %APPDATA%\.xflasher 下，不污染系统目录。</summary>
public static class Paths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".xflasher");

    public static string GameDir { get; } = Path.Combine(Root, "minecraft");
    public static string VersionsDir { get; } = Path.Combine(GameDir, "versions");
    public static string LibrariesDir { get; } = Path.Combine(GameDir, "libraries");
    public static string AssetsDir { get; } = Path.Combine(GameDir, "assets");
    public static string CacheDir { get; } = Path.Combine(Root, "cache");
    public static string JavaDir { get; } = Path.Combine(Root, "java");
    public static string LogsDir { get; } = Path.Combine(Root, "logs");
    public static string ConfigFile { get; } = Path.Combine(Root, "xflasher.json");
    public static string HistoryFile { get; } = Path.Combine(Root, "history.json");
    public static string AccountsFile { get; } = Path.Combine(Root, "accounts.json");
    public static string ServersFile { get; } = Path.Combine(Root, "servers.json");

    public static void EnsureAll()
    {
        foreach (var d in new[] { Root, GameDir, VersionsDir, LibrariesDir, AssetsDir, CacheDir, JavaDir, LogsDir })
            Directory.CreateDirectory(d);
    }
}

public static class Http
{
    public static readonly HttpClient C = Create();

    private static HttpClient Create()
    {
        var h = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(20)
        });
        h.Timeout = TimeSpan.FromMinutes(10);
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Xflasher/1.0 (Minecraft Java launcher; +https://github.com/hhshhs0222/Xflasher)");
        return h;
    }

    public static async Task<string> GetStringAsync(string url, CancellationToken ct = default)
    {
        using var r = await C.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsStringAsync(ct);
    }

    public static async Task<T> GetJsonAsync<T>(string url, CancellationToken ct = default)
    {
        var s = await GetStringAsync(url, ct);
        return JsonSerializer.Deserialize<T>(s, JsonOpts.Default);
    }
}

public static class JsonOpts
{
    public static readonly JsonSerializerOptions Default = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };
}

public static class Json
{
    public static T Load<T>(string path) where T : new()
    {
        try
        {
            if (!File.Exists(path)) return new T();
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOpts.Default) ?? new T();
        }
        catch { return new T(); }
    }

    public static void Save<T>(string path, T obj)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(obj, JsonOpts.Default));
    }
}

public static class Hashes
{
    public static string Sha1File(string path)
    {
        if (!File.Exists(path)) return "";
        using var sha = SHA1.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    public static string Sha1String(string s)
    {
        using var sha = SHA1.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    }

    /// <summary>离线模式 UUID：md5("OfflinePlayer:"+name) 加连字符，和原版一致。</summary>
    public static string OfflineUuid(string name)
    {
        using var md5 = MD5.Create();
        var b = md5.ComputeHash(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        var h = Convert.ToHexString(b).ToLowerInvariant();
        return $"{h[..8]}-{h[8..12]}-{h[12..16]}-{h[16..20]}-{h[20..]}";
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Write(string tag, string msg)
    {
        try
        {
            Paths.EnsureAll();
            var line = $"[{DateTime.Now:HH:mm:ss}] [{tag}] {msg}{Environment.NewLine}";
            lock (Gate) File.AppendAllText(Path.Combine(Paths.LogsDir, $"xflasher-{DateTime.Now:yyyyMMdd}.log"), line);
        }
        catch { }
    }
}

public static class Bytes
{
    public static string Human(long b)
    {
        if (b < 1024) return b + " B";
        double v = b;
        string[] u = { "KB", "MB", "GB", "TB" };
        int i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
        return v.ToString(v >= 100 ? "0" : "0.0") + " " + u[i];
    }
}
