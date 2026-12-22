using System.Diagnostics;
using System.Text.Json;
using Xflasher.Core;

// 无界面自检：验证“拉清单 → 解析版本 → 下依赖 → 校验 → 装 Java”整条链路真的能跑通
var failures = 0;
void Ok(string m) => Console.WriteLine("[ OK ] " + m);
void Bad(string m) { failures++; Console.WriteLine("[FAIL] " + m); }

Console.WriteLine($"Xflasher self-test · data dir: {Paths.Root}");
Paths.EnsureAll();

try
{
    var svc = new VersionService();
    var manifest = await svc.GetManifestAsync(true, m => Console.WriteLine("       " + m));
    if (manifest.Versions.Count > 100) Ok($"版本清单 {manifest.Versions.Count} 个，最新正式版 {manifest.Latest?.Release}");
    else Bad("版本清单数量异常");

    var entry = manifest.Versions.First(v => v.Id == manifest.Latest.Release);
    var vj = JsonSerializer.Deserialize<VersionJson>(await Http.GetStringAsync(entry.Url), JsonOpts.Default);
    Ok($"版本 JSON：{vj.Id}  mainClass={vj.MainClass}  libraries={vj.Libraries.Count}  java={vj.JavaVersion?.MajorVersion}");

    var allowed = vj.Libraries.Where(l => VersionService.IsAllowed(l.Rules)).ToList();
    Ok($"Windows x64 下可用的库：{allowed.Count} / {vj.Libraries.Count}");

    // 真下载一个库文件，验证队列 + SHA1
    var testLib = allowed.FirstOrDefault(l => l.Downloads?.Artifact?.Url != null && l.Downloads.Artifact.Size < 3_000_000);
    if (testLib == null) Bad("找不到可用于测试下载的库");
    else
    {
        var dest = Path.Combine(Paths.CacheDir, "selftest", Path.GetFileName(testLib.Downloads.Artifact.Path));
        var queue = new DownloadQueue();
        var item = queue.Enqueue($"[selftest] {Path.GetFileName(dest)}", testLib.Downloads.Artifact.Url, dest,
            testLib.Downloads.Artifact.Sha1, testLib.Downloads.Artifact.Size);
        for (int i = 0; i < 300 && item.IsActive; i++) await Task.Delay(200);
        if (item.State == DownloadState.Done && File.Exists(dest) &&
            Hashes.Sha1File(dest) == testLib.Downloads.Artifact.Sha1)
            Ok($"下载队列 OK：{Path.GetFileName(dest)} {Bytes.Human(item.Received)}，SHA1 校验通过");
        else Bad($"下载失败：{item.State} {item.Note}");
    }

    // 验证启动命令拼装（占位符替换、主类、classpath）
    var fake = new InstalledVersion
    {
        Id = vj.Id,
        Json = vj,
        Dir = Path.Combine(Paths.VersionsDir, vj.Id),
        ClientJar = Path.Combine(Paths.CacheDir, "selftest", "client.jar"),
        NativesDir = Path.Combine(Paths.CacheDir, "selftest", "natives"),
        Classpath = new List<string> { Path.Combine(Paths.CacheDir, "selftest", "dummy.jar") }
    };
    var acc = Account.Offline("TestPlayer");
    var settings = new Settings { MemoryMb = 4096 };
    var cl = GameLauncher.BuildArgs(fake, settings, acc, "javaw.exe");
    var joined = string.Join(" ", cl);
    if (joined.Contains("net.minecraft.client.main.Main") && joined.Contains("TestPlayer")
        && joined.Contains("-Xmx4096M") && !joined.Contains("${"))
        Ok($"启动参数 OK：{cl.Count} 个参数，占位符全部替换");
    else Bad("启动参数拼装有误：" + joined);

    if (args.Contains("--java"))
    {
        var jm = new JavaManager();
        var queue = new DownloadQueue();
        Console.WriteLine("       正在从 Mojang 安装 Java 21…");
        var javaExe = await jm.EnsureJavaAsync(21, queue, m => Console.WriteLine("       " + m));
        var ver = JavaManager.RunVersion(javaExe);
        if (File.Exists(javaExe) && ver.Contains("version")) Ok($"Java 21 就绪：{ver}");
        else Bad($"Java 安装异常：{javaExe} {ver}");
    }
}
catch (Exception ex)
{
    Bad("异常：" + ex);
}

Console.WriteLine(failures == 0 ? "SELF-TEST PASSED" : $"SELF-TEST FAILED ({failures})");
return failures == 0 ? 0 : 1;
