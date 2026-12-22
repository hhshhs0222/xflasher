using System.IO;
using System.Text;
using System.Windows;
using Xflasher.Core;

namespace Xflasher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Paths.EnsureAll();

        Dispatch.Handler = a =>
        {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) a();
            else d.BeginInvoke(a);
        };

        if (e.Args.Any(a => a.Equals("--selfcheck", StringComparison.OrdinalIgnoreCase)))
        {
            // 看门狗：CI 里绝不允许无限挂住
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMinutes(8));
                try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selfcheck-timeout.txt"), "selfcheck timeout"); } catch { }
                Environment.Exit(4);
            });
            _ = RunSelfCheckAsync();
            return;
        }

        var w = new MainWindow();
        MainWindow = w;
        w.Show();
    }

    /// <summary>云打包时用这个模式验证核心链路：清单能不能拉、版本 JSON 能不能解析、Java 需求算得对不对。</summary>
    private static async Task RunSelfCheckAsync()
    {
        var sb = new StringBuilder();
        int code = 0;
        void W(string s) { sb.AppendLine(s); Log.Write("SELF", s); }

        try
        {
            W("Xflasher self-check");
            W("data dir: " + Paths.Root);

            var svc = new VersionService();
            var manifest = await svc.GetManifestAsync(true, W);
            W($"versions: {manifest.Versions.Count}, latest release: {manifest.Latest?.Release}");

            var entry = manifest.Versions.FirstOrDefault(v => v.Id == manifest.Latest?.Release);
            if (entry == null) throw new Exception("清单里找不到最新正式版");

            var json = await Http.GetStringAsync(entry.Url);
            var vj = System.Text.Json.JsonSerializer.Deserialize<VersionJson>(json, JsonOpts.Default);
            W($"version json ok: {vj.Id}, mainClass={vj.MainClass}, libraries={vj.Libraries.Count}");
            W($"java major: {vj.JavaVersion?.MajorVersion}, assetIndex: {vj.AssetIndex?.Id}");

            var allowed = vj.Libraries.Count(l => VersionService.IsAllowed(l.Rules));
            W($"libraries allowed on windows-x64: {allowed}");

            var all = await Http.GetJsonAsync<Dictionary<string, Dictionary<string, System.Text.Json.JsonElement>>>(
                "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json");
            W("java runtimes: " + string.Join(", ", all["windows-x64"].Keys));

            // 真下载：走一遍下载队列，验证断点、进度与 SHA1 校验
            var jm = new JavaManager();
            var queue = new DownloadQueue();
            W("downloading Java 21 from Mojang ...");
            var javaExe = await jm.EnsureJavaAsync(21, queue, s => W("  " + s));
            W("java path: " + javaExe);
            W("java version: " + JavaManager.RunVersion(javaExe));

            for (int i = 0; i < 600 && queue.Items.Any(x => x.IsActive); i++) await Task.Delay(300);

            var failed = queue.Items.Count(i => i.State == DownloadState.Failed);
            W($"download tasks: {queue.Items.Count}, failed: {failed}");
            if (failed > 0) throw new Exception($"{failed} 个文件下载失败");
            if (!File.Exists(javaExe)) throw new Exception("Java 未落盘");

            W("SELF-CHECK OK");
        }
        catch (Exception ex)
        {
            code = 1;
            W("SELF-CHECK FAILED: " + ex);
        }

        try
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selfcheck.txt"), sb.ToString());
            Console.WriteLine(sb.ToString());
        }
        catch { }

        Environment.Exit(code);
    }
}
