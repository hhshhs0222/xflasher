using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Xflasher.Core;

/// <summary>拼启动命令行并真正把游戏拉起来。</summary>
public class GameLauncher
{
    public event Action<string> Output;
    public Process Current { get; private set; }

    public static List<string> BuildArgs(InstalledVersion v, Settings s, Account acc,
        string javaExe, string authlibJar = null)
    {
        var vj = v.Json;
        var natives = string.IsNullOrEmpty(v.NativesDir) ? v.Dir : v.NativesDir;
        var clientJar = VersionService.ResolveClientJar(v);
        var libs = VersionService.ResolveClasspath(v);
        if (libs.Count == 0) libs = v.Classpath ?? new List<string>();
        if (libs.Count == 0)
            throw new Exception("这个版本的依赖文件不完整（libraries 是空的），去“版本管理”重新安装一次");
        var cp = string.Join(";", libs.Append(clientJar)
            .Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase));

        var subs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["auth_player_name"] = acc.Name,
            ["version_name"] = v.Id,
            ["game_directory"] = v.InstanceDir,
            ["assets_root"] = Paths.AssetsDir,
            ["game_assets"] = Path.Combine(Paths.AssetsDir, "virtual", "legacy"),
            ["assets_index_name"] = vj.AssetIndex?.Id ?? vj.Assets ?? "legacy",
            ["auth_uuid"] = (acc.Uuid ?? "").Replace("-", ""),
            ["auth_access_token"] = string.IsNullOrEmpty(acc.AccessToken) ? "0" : acc.AccessToken,
            ["auth_session"] = string.IsNullOrEmpty(acc.AccessToken) ? "0" : acc.AccessToken,
            ["user_type"] = acc.UserType == "msa" ? "msa" : acc.UserType == "authlib" ? "mojang" : "legacy",
            ["version_type"] = vj.Type ?? "release",
            ["natives_directory"] = natives,
            ["launcher_name"] = "Xflasher",
            ["launcher_version"] = "1.0.0",
            ["classpath"] = cp,
            ["classpath_separator"] = ";",
            ["library_directory"] = Paths.LibrariesDir,
            ["clientid"] = acc.ClientId ?? "",
            ["auth_xuid"] = acc.Xuid ?? "",
            ["resolution_width"] = s.Width.ToString(),
            ["resolution_height"] = s.Height.ToString(),
            ["user_properties"] = "{}"
        };

        var jvm = new List<string>();

        if (vj.Arguments?.Jvm != null && vj.Arguments.Jvm.Count > 0)
        {
            jvm.AddRange(Eval(vj.Arguments.Jvm, subs));
        }
        else
        {
            jvm.Add($"-Djava.library.path={natives}");
            jvm.Add("-cp");
            jvm.Add(cp);
        }

        if (!string.IsNullOrEmpty(authlibJar) && !string.IsNullOrEmpty(acc.AuthServer))
        {
            // 外置登录必须注入，否则客户端连不上皮肤站
            jvm.Insert(0, $"-javaagent:{authlibJar}={acc.AuthServer}");
            jvm.Insert(0, $"-Dauthlibinjector.side=client");
        }

        // 内存与自定义参数放最前，覆盖任何默认值
        jvm.RemoveAll(a => a.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase) ||
                           a.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase));
        jvm.Insert(0, $"-Xmx{s.MemoryMb}M");
        jvm.Insert(0, $"-Xms{Math.Min(1024, s.MemoryMb)}M");
        jvm.Insert(0, "-Dfile.encoding=UTF-8");

        if (!string.IsNullOrWhiteSpace(s.JvmArgs))
        {
            foreach (var extra in SplitArgs(s.JvmArgs)) jvm.Add(extra);
        }

        var game = new List<string>();
        if (vj.Arguments?.Game != null && vj.Arguments.Game.Count > 0)
        {
            game.AddRange(Eval(vj.Arguments.Game, subs));
        }
        else if (!string.IsNullOrEmpty(vj.MinecraftArguments))
        {
            foreach (var raw in vj.MinecraftArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                game.Add(Substitute(raw, subs));
        }

        if (s.Fullscreen) game.Add("--fullscreen");
        else if (!game.Contains("--width"))
        {
            game.Add("--width"); game.Add(s.Width.ToString());
            game.Add("--height"); game.Add(s.Height.ToString());
        }

        var mainClass = string.IsNullOrEmpty(vj.MainClass) ? "net.minecraft.client.main.Main" : vj.MainClass;

        var all = new List<string>(jvm.Count + 2 + game.Count);
        all.AddRange(jvm);
        all.Add(mainClass);
        all.AddRange(game);
        return all;
    }

    private static IEnumerable<string> Eval(List<JsonElement> items, Dictionary<string, string> subs)
    {
        foreach (var el in items)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                yield return Substitute(el.GetString(), subs);
                continue;
            }
            if (el.ValueKind != JsonValueKind.Object) continue;

            if (el.TryGetProperty("rules", out var rules))
            {
                var ruleList = rules.Deserialize<List<Rule>>(JsonOpts.Default);
                if (!VersionService.IsAllowed(ruleList)) continue;
            }
            if (!el.TryGetProperty("value", out var val)) continue;
            if (val.ValueKind == JsonValueKind.String)
            {
                yield return Substitute(val.GetString(), subs);
            }
            else if (val.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in val.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String) yield return Substitute(x.GetString(), subs);
            }
        }
    }

    private static string Substitute(string s, Dictionary<string, string> subs)
    {
        if (string.IsNullOrEmpty(s) || !s.Contains("${")) return s;
        foreach (var kv in subs) s = s.Replace("${" + kv.Key + "}", kv.Value ?? "");
        return s;
    }

    public static IEnumerable<string> SplitArgs(string s)
    {
        var cur = new StringBuilder();
        bool quote = false;
        foreach (var c in s)
        {
            if (c == '"') { quote = !quote; continue; }
            if (char.IsWhiteSpace(c) && !quote)
            {
                if (cur.Length > 0) { yield return cur.ToString(); cur.Clear(); }
                continue;
            }
            cur.Append(c);
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    public Process Launch(InstalledVersion v, Settings s, Account acc, string javaExe, string authlibJar = null)
    {
        var args = BuildArgs(v, s, acc, javaExe, authlibJar);
        Directory.CreateDirectory(v.InstanceDir);
        Directory.CreateDirectory(Path.Combine(v.InstanceDir, "mods"));
        var psi = new ProcessStartInfo(javaExe)
        {
            WorkingDirectory = Paths.GameDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Log.Write("LAUNCH", $"启动 {v.Id}，Java: {javaExe}");
        Log.Write("LAUNCH", "参数: " + string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) Emit(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) Emit(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        Current = p;
        return p;
    }

    private void Emit(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Paths.LogsDir, "latest.log"), line + Environment.NewLine);
        }
        catch { }
        Output?.Invoke(line);
    }

    public void Kill()
    {
        try { if (Current != null && !Current.HasExited) Current.Kill(true); } catch { }
    }
}

/// <summary>崩溃日志分析：读 latest.log 和 crash-report，给人话结论。</summary>
public static class CrashAnalyzer
{
    public static string Analyze()
    {
        var logFile = Path.Combine(Paths.LogsDir, "latest.log");
        var crashDir = Path.Combine(Paths.GameDir, "crash-reports");
        string text = "";

        if (Directory.Exists(crashDir))
        {
            var newest = new DirectoryInfo(crashDir).GetFiles("*.txt")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest != null) text = SafeRead(newest.FullName);
        }
        if (string.IsNullOrEmpty(text) && File.Exists(logFile))
        {
            var lines = SafeRead(logFile).Split('\n');
            text = string.Join('\n', lines.TakeLast(400));
        }
        if (string.IsNullOrEmpty(text)) return "没有找到崩溃日志。先启动一次游戏再试。";

        if (text.Contains("OutOfMemoryError")) return "内存不足：把内存分配调大（比如 4096MB 以上），或减少模组。";
        if (text.Contains("UnsupportedClassVersionError"))
            return "Java 版本太高或太低：这个游戏版本需要另一个 Java 大版本，去“设置”里换 Java 或打开自动匹配。";
        if (text.Contains("Missing or unsupported mandatory dependencies"))
            return "模组依赖缺失：装模组时漏了前置模组，去“模组”页检查依赖。";
        if (text.Contains("java.lang.NoSuchMethodError") || text.Contains("NoClassDefFoundError"))
            return "模组与游戏版本不匹配：检查模组支持的 Minecraft 版本和加载器。";
        if (text.Contains("Pixel format not accelerated") || text.Contains("GLFW error"))
            return "显卡驱动问题：更新显卡驱动，或关闭光影后再试。";
        if (text.Contains("DuplicateModsFoundException"))
            return "同一个模组装了两份：删掉 mods 文件夹里重复的那个。";

        var firstError = text.Split('\n').FirstOrDefault(l =>
            l.Contains("Exception") || l.Contains("Error") || l.Contains("Caused by"));
        return firstError != null ? "可能的错误：" + firstError.Trim() : "日志里没有明显错误，可能是游戏自己退出。";
    }

    private static string SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch { return ""; }
    }
}
