using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Xflasher.Core;

namespace Xflasher;

public class VersionRow
{
    public string Id { get; set; }
    public string TypeText { get; set; }
    public string Meta { get; set; }
    public bool Installed { get; set; }
}

public partial class MainWindow : Window
{
    private readonly AppData _data;
    private readonly VersionService _versions = new();
    private readonly DownloadQueue _queue = new();
    private readonly JavaManager _java = new();
    private readonly ModsManager _mods = new();
    private readonly ModrinthClient _modrinth = new();
    private readonly LoaderService _loaders = new();
    private readonly GameLauncher _launcher = new();
    private readonly DispatcherTimer _tick;

    private List<InstalledVersion> _installed = new();
    private VersionManifest _manifest;
    private CancellationTokenSource _msCts;

    public MainWindow()
    {
        InitializeComponent();
        _data = AppData.Load();

        DownloadsList.ItemsSource = _queue.Items;
        _queue.ItemFinished += _ => Dispatcher.BeginInvoke(UpdateDownloadSummary);

        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => UpdateDownloadSummary();
        _tick.Start();

        LoadSettingsUi();
        RefreshInstalled();
        RefreshAccounts();
        RefreshServers();
        RefreshHistory();
        UpdateAccountChip();

        Loaded += async (_, _) =>
        {
            await LoadVersionsAsync();
            await DetectJavaAsync();
            if (_installed.Count == 0) LaunchStatus.Text = "还没有版本，去“版本管理”下载一个";
        };

        Closed += (_, _) =>
        {
            try { _data.Save(); } catch { }
        };
    }

    // ================= 导航 =================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHome == null) return;
        var pages = new (RadioButton btn, UIElement page, string title)[]
        {
            (NavHome, PageHome, "开始游戏"),
            (NavVersions, PageVersions, "版本管理"),
            (NavMods, PageMods, "模组"),
            (NavDownloads, PageDownloads, "下载任务"),
            (NavMultiplayer, PageMultiplayer, "联机"),
            (NavSettings, PageSettings, "设置"),
            (NavHistory, PageHistory, "历史"),
            (NavAccounts, PageAccounts, "账户")
        };
        foreach (var (btn, page, title) in pages)
        {
            bool on = btn.IsChecked == true;
            page.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) PageTitle.Text = title;
        }
    }

    private void BtnRefreshAll_Click(object sender, RoutedEventArgs e)
    {
        RefreshInstalled();
        RefreshAccounts();
        RefreshHistory();
        _ = LoadVersionsAsync();
        _ = DetectJavaAsync();
    }

    // ================= 版本 =================

    private async Task LoadVersionsAsync()
    {
        try
        {
            VersionsStatus.Text = "正在获取版本清单…";
            _manifest = await _versions.GetManifestAsync(true, s => Dispatcher.Invoke(() => VersionsStatus.Text = s));
            BuildVersionRows();
        }
        catch (Exception ex)
        {
            VersionsStatus.Text = "清单获取失败：" + ex.Message;
        }
    }

    private void BuildVersionRows()
    {
        if (_manifest?.Versions == null) return;
        var installedIds = _installed.Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rows = _manifest.Versions.Select(v => new VersionRow
        {
            Id = v.Id,
            TypeText = v.TypeText,
            Meta = $"{v.ReleaseTime:yyyy-MM-dd}  ·  {(installedIds.Contains(v.Id) ? "已安装" : "未安装")}",
            Installed = installedIds.Contains(v.Id)
        }).ToList();

        var filter = (VersionsFilter?.SelectedIndex) switch { 1 => "release", 2 => "snapshot", _ => "" };
        if (filter == "release" || filter == "snapshot")
        {
            var src = _manifest.Versions.Where(v => v.Type == filter).Select(v => v.Id).ToHashSet();
            rows = rows.Where(r => src.Contains(r.Id)).ToList();
        }
        if (VersionsFilter?.SelectedIndex == 3) rows = rows.Where(r => r.Installed).ToList();

        var q = VersionsSearch?.Text?.Trim();
        if (!string.IsNullOrEmpty(q)) rows = rows.Where(r => r.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        VersionsList.ItemsSource = rows;
        VersionsStatus.Text = $"共 {_manifest.Versions.Count} 个版本，最新正式版 {_manifest.Latest?.Release}";
    }

    private void BtnRefreshVersions_Click(object sender, RoutedEventArgs e) => _ = LoadVersionsAsync();

    private async void VersionInstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string id) return;
        var entry = _manifest?.Versions.FirstOrDefault(v => v.Id == id);
        if (entry == null) return;

        var already = _installed.FirstOrDefault(v => v.Id == id);
        if (already != null) { LaunchVersion(already); return; }

        var btn = sender as Button;
        if (btn != null) btn.IsEnabled = false;
        try
        {
            LaunchStatus.Text = $"开始安装 {id}…";
            var v = await _versions.InstallAsync(entry, _queue,
                s => Dispatcher.Invoke(() => { VersionsStatus.Text = s; }));
            RefreshInstalled();
            NavDownloads.IsChecked = true;
            LaunchStatus.Text = $"{id} 安装完成，可以启动了";
            LaunchVersion(v);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "安装失败：" + ex.Message, "Xflasher", MessageBoxButton.OK, MessageBoxImage.Error);
            LaunchStatus.Text = "安装失败：" + ex.Message;
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }

    private void VersionOpenDir_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string id) return;
        var dir = Path.Combine(Paths.VersionsDir, id);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void RefreshInstalled()
    {
        _installed = _versions.ScanInstalled();
        var ids = _installed.Select(v => v.Id).ToList();
        InstalledVersionsList.ItemsSource = null;
        InstalledVersionsList.ItemsSource = _installed;

        var keep = HomeVersionCombo.SelectedItem as string;
        HomeVersionCombo.ItemsSource = ids;
        if (!string.IsNullOrEmpty(keep) && ids.Contains(keep)) HomeVersionCombo.SelectedItem = keep;
        else if (!string.IsNullOrEmpty(_data.Settings.LastVersion) && ids.Contains(_data.Settings.LastVersion))
            HomeVersionCombo.SelectedItem = _data.Settings.LastVersion;
        else if (ids.Count > 0) HomeVersionCombo.SelectedIndex = 0;

        var keepMods = ModsVersionCombo.SelectedItem as string;
        ModsVersionCombo.ItemsSource = ids;
        if (!string.IsNullOrEmpty(keepMods) && ids.Contains(keepMods)) ModsVersionCombo.SelectedItem = keepMods;
        else if (ids.Count > 0) ModsVersionCombo.SelectedIndex = 0;

        if (ids.Count == 0)
        {
            HomeVersionName.Text = "尚未安装任何版本";
            HomeVersionMeta.Text = "去“版本管理”下载一个 Minecraft 版本";
        }
        else
        {
            UpdateHomeVersionInfo();
        }

        var keepBase = BaseVersionCombo.SelectedItem as string;
        BaseVersionCombo.ItemsSource = ids;
        if (!string.IsNullOrEmpty(keepBase) && ids.Contains(keepBase)) BaseVersionCombo.SelectedItem = keepBase;
        else if (ids.Count > 0) BaseVersionCombo.SelectedIndex = 0;

        if (HomeVersionCombo.Items.Count > 0 && HomeVersionCombo.SelectedItem == null)
            HomeVersionCombo.SelectedIndex = 0;
    }

    private void HomeVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHomeVersionInfo();

    private void BtnPickVersion_Click(object sender, RoutedEventArgs e)
    {
        if (HomeVersionCombo.Items.Count == 0)
        {
            NavVersions.IsChecked = true;
            return;
        }
        HomeVersionCombo.IsDropDownOpen = true;
    }

    private void InstalledList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (InstalledVersionsList.SelectedItem is InstalledVersion v)
        {
            if (HomeVersionCombo.ItemsSource is List<string> ids && ids.Contains(v.Id))
                HomeVersionCombo.SelectedItem = v.Id;
        }
    }

    private void UpdateHomeVersionInfo()
    {
        if (HomeVersionCombo.SelectedItem is not string id) return;
        var v = _installed.FirstOrDefault(x => x.Id == id);
        if (v == null) return;
        HomeVersionName.Text = v.Id;
        var mods = _mods.List(v.Id).Count;
        HomeVersionMeta.Text = $"{v.LoaderText}  ·  需要 Java {v.JavaMajor}  ·  模组 {mods} 个";
        HomeJavaHint.Text = _data.Settings.AutoJava ? "Java 自动管理" : "使用指定 Java";
    }

    // ================= 启动 =================

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (HomeVersionCombo.SelectedItem is not string id)
        {
            MessageBox.Show(this, "还没有安装任何版本。先去“版本管理”下载一个。", "Xflasher");
            return;
        }
        var v = _installed.FirstOrDefault(x => x.Id == id);
        if (v == null) { MessageBox.Show(this, "版本信息读不到，重装一次试试。", "Xflasher"); return; }

        BtnLaunch.IsEnabled = false;
        LaunchProgress.IsIndeterminate = true;
        try
        {
            var acc = _data.Current ?? Account.Offline(_data.Settings.PlayerName);
            if (!_data.Accounts.Any(a => a.Name == acc.Name)) _data.Accounts.Add(acc);
            UpdateAccountChip();

            string javaExe;
            if (_data.Settings.AutoJava)
            {
                LaunchStatus.Text = $"准备 Java {v.JavaMajor}…";
                javaExe = await _java.EnsureJavaAsync(v.JavaMajor, _queue,
                    s => Dispatcher.Invoke(() => LaunchStatus.Text = s));
            }
            else
            {
                javaExe = _data.Settings.JavaPath;
                if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
                    throw new Exception("设置里指定的 Java 路径不存在，改成自动匹配或重新选一个");
            }

            string authlib = null;
            if (acc.UserType == "authlib")
            {
                LaunchStatus.Text = "准备 authlib-injector…";
                authlib = await new AuthService().EnsureAuthlibInjectorAsync(_queue);
            }

            LaunchStatus.Text = "正在启动 " + v.Id + "…";
            var p = _launcher.Launch(v, _data.Settings, acc, javaExe, authlib);

            var entry = new HistoryEntry
            {
                Version = v.Id,
                Account = acc.Name,
                Started = DateTime.Now,
                ExitCode = -1,
                Note = "运行中"
            };
            _data.History.Insert(0, entry);
            _data.Settings.LastVersion = v.Id;
            _data.Save();
            RefreshHistory();

            var sw = Stopwatch.StartNew();
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) =>
            {
                entry.DurationMs = (long)sw.Elapsed.TotalMilliseconds;
                entry.ExitCode = p.ExitCode;
                entry.Note = p.ExitCode == 0 ? "正常退出" : "异常退出";
                Dispatcher.BeginInvoke(() =>
                {
                    _data.Save();
                    RefreshHistory();
                    LaunchStatus.Text = $"游戏已退出（代码 {p.ExitCode}），用时 {entry.DurationText}";
                });
            };

            LaunchStatus.Text = "游戏已启动，等待窗口出现…";
            LaunchProgress.IsIndeterminate = false;
            LaunchProgress.Value = 0;
        }
        catch (Exception ex)
        {
            LaunchStatus.Text = "启动失败：" + ex.Message;
            Log.Write("LAUNCH", ex.ToString());
            MessageBox.Show(this, "启动失败：" + ex.Message, "Xflasher", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnLaunch.IsEnabled = true;
            LaunchProgress.IsIndeterminate = false;
        }
    }

    private void LaunchVersion(InstalledVersion v)
    {
        var ids = (HomeVersionCombo.ItemsSource as List<string>) ?? new List<string>();
        if (ids.Contains(v.Id)) HomeVersionCombo.SelectedItem = v.Id;
        UpdateHomeVersionInfo();
        NavHome.IsChecked = true;
        BtnLaunch_Click(null, null);
    }

    // ================= 下载 =================

    private void UpdateDownloadSummary()
    {
        int active = _queue.Items.Count(i => i.State == DownloadState.Running);
        int pending = _queue.Items.Count(i => i.State == DownloadState.Pending);
        int done = _queue.Items.Count(i => i.State == DownloadState.Done);
        int failed = _queue.Items.Count(i => i.State == DownloadState.Failed);
        double speed = _queue.Items.Sum(i => i.Speed);

        var text = active + pending == 0
            ? (done + failed == 0 ? "空闲，没有下载任务" : $"已完成 {done} 个" + (failed > 0 ? $"，失败 {failed} 个" : ""))
            : $"下载中 {active} 个，排队 {pending} 个  ·  {Bytes.Human((long)speed)}/s";

        DownloadsSummary.Text = text;
        HomeDownloadSummary.Text = text;
    }

    private void BtnPauseAll_Click(object sender, RoutedEventArgs e) => _queue.PauseAll();
    private void BtnClearFinished_Click(object sender, RoutedEventArgs e) => _queue.ClearFinished();


    // ================= 加载器 =================

    private string SelectedLoaderType => (LoaderTypeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() switch
    {
        "Quilt" => "quilt",
        "Forge" => "forge",
        "NeoForge" => "neoforge",
        _ => "fabric"
    };

    private async void BtnLoaderVersions_Click(object sender, RoutedEventArgs e)
    {
        if (BaseVersionCombo.SelectedItem is not string baseId)
        {
            LoaderStatus.Text = "先选一个已经装好的基础版本";
            return;
        }
        LoaderStatus.Text = $"正在拉取 {SelectedLoaderType} 的版本列表…";
        try
        {
            var list = await _loaders.GetVersionsAsync(SelectedLoaderType, GameVersionOf(baseId));
            LoaderVersionCombo.ItemsSource = list;
            if (list.Count > 0) LoaderVersionCombo.SelectedIndex = 0;
            LoaderStatus.Text = list.Count == 0
                ? $"没有找到适配 {baseId} 的 {SelectedLoaderType} 版本"
                : $"找到 {list.Count} 个版本，最新 {list[0]}";
        }
        catch (Exception ex)
        {
            LoaderStatus.Text = "拉取失败：" + ex.Message;
        }
    }

    private async void BtnInstallLoader_Click(object sender, RoutedEventArgs e)
    {
        if (BaseVersionCombo.SelectedItem is not string baseId) { LoaderStatus.Text = "先选基础版本"; return; }
        if (LoaderVersionCombo.SelectedItem is not string loaderVer) { LoaderStatus.Text = "先拉取并选一个加载器版本"; return; }

        var type = SelectedLoaderType;
        var game = GameVersionOf(baseId);
        LoaderStatus.Text = $"开始安装 {type} {loaderVer}…";
        try
        {
            InstalledVersion v;
            if (type is "fabric" or "quilt")
            {
                v = await _loaders.InstallProfileLoaderAsync(type, game, loaderVer, _queue,
                    s => Dispatcher.Invoke(() => LoaderStatus.Text = s));
            }
            else
            {
                var major = _installed.FirstOrDefault(x => x.Id == baseId)?.JavaMajor ?? 17;
                var javaExe = await _java.EnsureJavaAsync(major, _queue,
                    s => Dispatcher.Invoke(() => LoaderStatus.Text = s));
                v = await _loaders.InstallInstallerAsync(type, game, loaderVer, _queue,
                    s => Dispatcher.Invoke(() => LoaderStatus.Text = s), javaExe);
            }

            RefreshInstalled();
            if (HomeVersionCombo.ItemsSource is List<string> ids && ids.Contains(v.Id))
                HomeVersionCombo.SelectedItem = v.Id;
            LoaderStatus.Text = $"装好了：{v.Id}，可以带模组启动了";
            NavDownloads.IsChecked = true;
        }
        catch (Exception ex)
        {
            LoaderStatus.Text = "安装失败：" + ex.Message;
            MessageBox.Show(this, "加载器安装失败：" + ex.Message, "Xflasher", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ================= 模组 =================


    private void ModsVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshModsLocal();

    private void RefreshModsLocal()
    {
        if (ModsVersionCombo.SelectedItem is not string id) { ModsLocalList.ItemsSource = null; return; }
        var list = _mods.List(id);
        ModsLocalList.ItemsSource = list;
        ModsCountHint.Text = list.Count == 0 ? "空" : $"{list.Count} 个";
    }

    private void BtnImportMod_Click(object sender, RoutedEventArgs e)
    {
        if (ModsVersionCombo.SelectedItem is not string id)
        {
            MessageBox.Show(this, "先选一个版本再导入模组。", "Xflasher");
            return;
        }
        var dlg = new OpenFileDialog { Filter = "模组文件 (*.jar)|*.jar", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;

        foreach (var f in dlg.FileNames)
        {
            try { _mods.Import(id, f); }
            catch (Exception ex) { ModsStatus.Text = "导入失败：" + ex.Message; return; }
        }
        ModsStatus.Text = $"已导入 {dlg.FileNames.Length} 个模组到 {id}";
        RefreshModsLocal();
        UpdateHomeVersionInfo();
    }

    private void ModToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ModEntry m) return;
        try { _mods.SetEnabled(m, !m.Enabled); RefreshModsLocal(); }
        catch (Exception ex) { ModsStatus.Text = "操作失败：" + ex.Message; }
    }

    private void ModDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ModEntry m) return;
        _mods.Delete(m);
        RefreshModsLocal();
        UpdateHomeVersionInfo();
    }

    private async void BtnModsSearch_Click(object sender, RoutedEventArgs e)
    {
        if (ModsVersionCombo.SelectedItem is not string id)
        {
            ModsStatus.Text = "先选一个版本，才知道按哪个游戏版本和加载器搜索。";
            return;
        }
        var gameVersion = GameVersionOf(id);
        var loader = ModsManager.DetectLoader(id);
        ModsStatus.Text = $"在 Modrinth 搜索（{gameVersion} / {loader}）…";
        try
        {
            var hits = await _modrinth.SearchAsync(ModsSearchBox.Text, gameVersion, loader);
            ModsSearchList.ItemsSource = hits;
            ModsStatus.Text = $"找到 {hits.Count} 个结果";
        }
        catch (Exception ex) { ModsStatus.Text = "搜索失败：" + ex.Message; }
    }

    private async void ModInstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ModrinthHit hit) return;
        if (ModsVersionCombo.SelectedItem is not string id) return;
        var gameVersion = GameVersionOf(id);
        var loader = ModsManager.DetectLoader(id);
        ModsStatus.Text = $"安装 {hit.Title}…";
        try
        {
            var versions = await _modrinth.GetVersionsAsync(hit.ProjectId, gameVersion, loader);
            var pick = versions.FirstOrDefault();
            if (pick == null) { ModsStatus.Text = "这个模组没有适配当前版本的文件"; return; }
            var n = await _modrinth.InstallAsync(pick, ModsManager.ModsDir(id), _queue, gameVersion, loader,
                new HashSet<string>(), s => Dispatcher.Invoke(() => ModsStatus.Text = s));
            ModsStatus.Text = $"已排入下载：{hit.Title}（含前置共 {n} 个文件），去“下载任务”看进度";
            RefreshModsLocal();
        }
        catch (Exception ex) { ModsStatus.Text = "安装失败：" + ex.Message; }
    }

    private static string GameVersionOf(string id)
    {
        var i = id.IndexOf('-');
        return i > 0 ? id[..i] : id;
    }

    // ================= 联机 =================

    private void RefreshServers() => ServersList.ItemsSource = _data.Servers;

    private void BtnAddServer_Click(object sender, RoutedEventArgs e)
    {
        var name = ServerName.Text?.Trim();
        var addr = ServerAddr.Text?.Trim();
        if (string.IsNullOrWhiteSpace(addr))
        {
            MessageBox.Show(this, "服务器地址不能为空，比如 192.168.1.10:25565", "Xflasher");
            return;
        }
        _data.Servers.Add(new ServerEntry
        {
            Name = string.IsNullOrWhiteSpace(name) ? addr : name,
            Address = addr,
            Version = (ServerVer.Text ?? "").Trim()
        });
        _data.Save();
        RefreshServers();
        ServerName.Text = "";
        ServerAddr.Text = "";
    }

    private void ServerCopy_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ServerEntry s) return;
        try { Clipboard.SetText(s.Address); }
        catch (Exception ex) { Log.Write("UI", "复制失败: " + ex.Message); }
    }

    private void ServerDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ServerEntry s) return;
        _data.Servers.Remove(s);
        _data.Save();
        RefreshServers();
    }

    // ================= 设置 =================

    private void LoadSettingsUi()
    {
        var s = _data.Settings;
        SettingsAutoJava.IsChecked = s.AutoJava;
        SettingsJavaPath.Text = s.JavaPath;
        SettingsMemory.Text = s.MemoryMb.ToString();
        SettingsJvm.Text = s.JvmArgs;
        SettingsFullscreen.IsChecked = s.Fullscreen;
        SettingsWidth.Text = s.Width.ToString();
        SettingsHeight.Text = s.Height.ToString();
        SettingsThreads.Text = s.DownloadThreads.ToString();
    }

    private async Task DetectJavaAsync()
    {
        try
        {
            var list = await Task.Run(() => _java.Detect());
            JavaList.ItemsSource = list.Select(j => $"{j.Display}  ·  {j.Path}").ToList();
            var need = HomeVersionCombo.SelectedItem is string id
                ? _installed.FirstOrDefault(v => v.Id == id)?.JavaMajor ?? 0 : 0;
            if (need > 0)
            {
                var ok = list.Any(j => j.Major == need);
                HomeJavaHint.Text = ok ? $"Java {need} 已就绪" : $"需要 Java {need}（启动时自动下载）";
            }
        }
        catch (Exception ex) { Log.Write("JAVA", "检测失败: " + ex.Message); }
    }

    private void BtnDetectJava_Click(object sender, RoutedEventArgs e) => _ = DetectJavaAsync();

    private void BtnBrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Java 程序 (javaw.exe;java.exe)|javaw.exe;java.exe|所有文件|*.*" };
        if (dlg.ShowDialog(this) == true) SettingsJavaPath.Text = dlg.FileName;
    }

    private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var s = _data.Settings;
        s.AutoJava = SettingsAutoJava.IsChecked == true;
        s.JavaPath = SettingsJavaPath.Text?.Trim();
        s.JvmArgs = SettingsJvm.Text?.Trim();
        s.Fullscreen = SettingsFullscreen.IsChecked == true;
        s.MemoryMb = ParseInt(SettingsMemory.Text, 4096, 512, 65536);
        s.Width = ParseInt(SettingsWidth.Text, 1280, 320, 7680);
        s.Height = ParseInt(SettingsHeight.Text, 720, 240, 4320);
        s.DownloadThreads = ParseInt(SettingsThreads.Text, 6, 1, 32);
        _data.Save();
        SettingsMemory.Text = s.MemoryMb.ToString();
        MessageBox.Show(this, "设置已保存到 " + Paths.ConfigFile, "Xflasher");
        UpdateHomeVersionInfo();
    }

    private static int ParseInt(string s, int def, int min, int max)
        => int.TryParse(s, out var v) ? Math.Clamp(v, min, max) : def;

    // ================= 历史 =================

    private void RefreshHistory()
    {
        HistoryList.ItemsSource = null;
        HistoryList.ItemsSource = _data.History;
        HistorySummary.Text = _data.History.Count == 0 ? "还没有启动记录" : $"共 {_data.History.Count} 条启动记录";
        var last = _data.History.FirstOrDefault();
        HomeLastLaunch.Text = last == null
            ? "还没有记录"
            : $"{last.Version}\n{last.TimeText}  ·  {last.ResultText}";
    }

    private void BtnClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _data.History.Clear();
        _data.Save();
        RefreshHistory();
    }

    private void BtnAnalyze_Click(object sender, RoutedEventArgs e)
    {
        var r = CrashAnalyzer.Analyze();
        CrashResult.Text = r;
        NavHistory.IsChecked = true;
    }

    // ================= 账户 =================

    private void UpdateAccountChip()
    {
        var a = _data.Current;
        var text = a == null ? "未登录" : $"{a.TypeText} · {a.Name}";
        AccountChip.Text = text;
        SidebarAccName.Text = a?.Name ?? _data.Settings.PlayerName ?? "Player";
        SidebarAccType.Text = a == null ? "离线登录" : a.TypeText;
        AccOfflineName.Text = a?.Name ?? _data.Settings.PlayerName;
        GreetingText.Text = $"{GreetWord()}，{SidebarAccName.Text}";
    }

    private static string GreetWord()
    {
        var h = DateTime.Now.Hour;
        if (h < 5) return "夜深了";
        if (h < 11) return "早上好";
        if (h < 13) return "中午好";
        if (h < 18) return "下午好";
        return "晚上好";
    }

    private void RefreshAccounts()
    {
        AccountsList.ItemsSource = null;
        AccountsList.ItemsSource = _data.Accounts;
        if (_data.Current != null)
            AccountsList.SelectedItem = _data.Accounts.FirstOrDefault(x => x.Name == _data.Current.Name);
    }

    private void BtnOfflineLogin_Click(object sender, RoutedEventArgs e)
    {
        var name = (AccOfflineName.Text ?? "").Trim();
        if (name.Length < 3 || name.Length > 16)
        {
            MessageBox.Show(this, "名字长度要在 3–16 个字符之间。", "Xflasher");
            return;
        }
        var acc = Account.Offline(name);
        _data.Accounts.RemoveAll(a => a.UserType == "offline" && a.Name == name);
        _data.Accounts.Insert(0, acc);
        _data.SelectedAccount = acc.Name;
        _data.Settings.PlayerName = name;
        _data.Save();
        RefreshAccounts();
        UpdateAccountChip();
        MsStatus.Text = "已切换到离线账户 " + name;
    }

    private async void BtnMsLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_msCts != null) { _msCts.Cancel(); _msCts = null; BtnMsLogin.Content = "获取设备码并登录"; return; }

        var auth = new AuthService();
        BtnMsLogin.IsEnabled = false;
        MsStatus.Text = "正在向微软申请设备码…";
        try
        {
            var session = await auth.StartMicrosoftAsync();
            DevCodeText.Text = session.UserCode;
            DevCodeBox.Visibility = Visibility.Visible;
            MsStatus.Text = $"浏览器会打开微软登录页；把上面的代码填进去（已自动带上），登录完这边会自动继续。";
            try
            {
                Process.Start(new ProcessStartInfo(session.VerificationUriComplete) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("AUTH", "打开浏览器失败: " + ex.Message); }

            _msCts = new CancellationTokenSource(TimeSpan.FromMinutes(16));
            BtnMsLogin.IsEnabled = true;
            BtnMsLogin.Content = "取消登录";

            var acc = await auth.WaitMicrosoftAsync(session, _msCts.Token, s => Dispatcher.Invoke(() => MsStatus.Text = s));
            _data.Accounts.RemoveAll(a => a.UserType == "msa" && a.Uuid == acc.Uuid);
            _data.Accounts.Insert(0, acc);
            _data.SelectedAccount = acc.Name;
            _data.Save();
            RefreshAccounts();
            UpdateAccountChip();
            MsStatus.Text = $"登录成功：{acc.Name}";
            DevCodeText.Text = "";
            DevCodeBox.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            MsStatus.Text = "已取消登录";
        }
        catch (Exception ex)
        {
            MsStatus.Text = "登录失败：" + ex.Message;
        }
        finally
        {
            _msCts = null;
            BtnMsLogin.IsEnabled = true;
            BtnMsLogin.Content = "获取设备码并登录";
        }
    }

    private async void BtnAuthlibLogin_Click(object sender, RoutedEventArgs e)
    {
        var server = (AuthServerBox.Text ?? "").Trim();
        if (!server.StartsWith("http"))
        {
            AuthlibStatus.Text = "服务器地址要以 http:// 或 https:// 开头";
            return;
        }
        AuthlibStatus.Text = "正在登录…";
        try
        {
            var acc = await new AuthService().LoginAuthlibAsync(server, AuthEmail.Text?.Trim(), AuthPassword.Password);
            _data.Accounts.RemoveAll(a => a.UserType == "authlib" && a.Uuid == acc.Uuid);
            _data.Accounts.Insert(0, acc);
            _data.SelectedAccount = acc.Name;
            _data.Save();
            RefreshAccounts();
            UpdateAccountChip();
            AuthlibStatus.Text = $"登录成功：{acc.Name}（{server}）";
        }
        catch (Exception ex) { AuthlibStatus.Text = "登录失败：" + ex.Message; }
    }
}
