namespace Xflasher.Core;

public class Settings
{
    public int MemoryMb { get; set; } = 4096;
    public string JavaPath { get; set; } = "";
    public bool AutoJava { get; set; } = true;
    public string JvmArgs { get; set; } = "";
    public bool Fullscreen { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public string DownloadSource { get; set; } = "official";
    public string LastVersion { get; set; } = "";
    public string PlayerName { get; set; } = "Player";
    public bool CloseAfterLaunch { get; set; }
    public bool KeepLauncherOpen { get; set; } = true;
    public int DownloadThreads { get; set; } = 6;
}

public class HistoryEntry
{
    public string Version { get; set; }
    public string Account { get; set; }
    public DateTime Started { get; set; }
    public long DurationMs { get; set; }
    public int ExitCode { get; set; }
    public string Note { get; set; }

    public string TimeText => Started.ToString("MM-dd HH:mm");
    public string DurationText => DurationMs <= 0 ? "—" : TimeSpan.FromMilliseconds(DurationMs).ToString(@"hh\:mm\:ss");
    public string ResultText => ExitCode == -1 ? "运行中" : ExitCode == 0 ? "正常退出" : $"异常 (代码 {ExitCode})";
}

public class ServerEntry
{
    public string Name { get; set; }
    public string Address { get; set; }
    public string Version { get; set; }
}

public class AppData
{
    public Settings Settings { get; set; } = new();
    public List<Account> Accounts { get; set; } = new();
    public string SelectedAccount { get; set; }
    public List<HistoryEntry> History { get; set; } = new();
    public List<ServerEntry> Servers { get; set; } = new();

    public static AppData Load()
    {
        var d = Json.Load<AppData>(Paths.ConfigFile);
        d.Settings ??= new Settings();
        d.Accounts ??= new List<Account>();
        d.History ??= new List<HistoryEntry>();
        d.Servers ??= new List<ServerEntry>();
        return d;
    }

    public void Save() => Json.Save(Paths.ConfigFile, this);

    public Account Current =>
        Accounts.FirstOrDefault(a => a.Name == SelectedAccount) ?? Accounts.FirstOrDefault();
}
