using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Windows;

namespace Xflasher.Core;

public static class Ui
{
    public static void Do(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) { a(); return; }
        if (d.CheckAccess()) a();
        else d.BeginInvoke(a);
    }
}

public enum DownloadState { Pending, Running, Paused, Done, Failed }

/// <summary>下载队列里的一个任务。界面直接绑它，进度、速度、状态都在这里。</summary>
public class DownloadItem : INotifyPropertyChanged
{
    private long _total, _received;
    private double _speed;
    private DownloadState _state = DownloadState.Pending;
    private string _note = "等待中";

    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Dest { get; set; } = "";
    public string Sha1 { get; set; }
    public DateTime Created { get; } = DateTime.Now;

    internal CancellationTokenSource Cts;

    public long Total { get => _total; set { _total = value; Raise(); Raise(nameof(Percent)); Raise(nameof(SizeText)); } }
    public long Received { get => _received; set { _received = value; Raise(); Raise(nameof(Percent)); Raise(nameof(SizeText)); } }
    public double Speed { get => _speed; set { _speed = value; Raise(); Raise(nameof(SpeedText)); } }
    public DownloadState State { get => _state; set { _state = value; Raise(); Raise(nameof(StateText)); Raise(nameof(IsActive)); } }
    public string Note { get => _note; set { _note = value; Raise(); } }

    public double Percent => _total > 0 ? Math.Min(100, Math.Round(_received * 100.0 / _total, 1)) : 0;
    public string PercentText => Percent.ToString("0.0") + "%";
    public string SizeText => Total > 0 ? $"{Bytes.Human(Received)} / {Bytes.Human(Total)}" : Bytes.Human(Received);
    public string SpeedText => State == DownloadState.Running ? Bytes.Human((long)Speed) + "/s" : "";
    public bool IsActive => State == DownloadState.Running || State == DownloadState.Pending;

    public string StateText => State switch
    {
        DownloadState.Pending => "排队中",
        DownloadState.Running => "下载中",
        DownloadState.Paused => "已暂停",
        DownloadState.Done => "已完成",
        _ => "失败"
    };

    public event PropertyChangedEventHandler PropertyChanged;

    private void Raise([CallerMemberName] string n = null)
    {
        var h = PropertyChanged;
        if (h == null) return;
        Ui.Do(() => h(this, new PropertyChangedEventArgs(n)));
    }

    public void Pause()
    {
        if (State != DownloadState.Running && State != DownloadState.Pending) return;
        try { Cts?.Cancel(); } catch { }
        State = DownloadState.Paused;
        Note = "已暂停";
    }
}

/// <summary>统一下载队列：限并发、断点续传、SHA1 校验，界面在“下载任务”页看。</summary>
public class DownloadQueue
{
    private readonly SemaphoreSlim _slots = new(6);
    public ObservableCollection<DownloadItem> Items { get; } = new();
    public int ActiveCount => Items.Count(i => i.IsActive);
    public event Action<DownloadItem> ItemFinished;

    public DownloadItem Enqueue(string name, string url, string dest, string sha1 = null, long size = 0)
    {
        var item = new DownloadItem { Name = name, Url = url, Dest = dest, Sha1 = sha1, Total = size };
        Ui.Do(() => Items.Insert(0, item));
        _ = RunAsync(item);
        return item;
    }

    public Task<DownloadItem> EnqueueAsync(string name, string url, string dest, string sha1 = null, long size = 0)
    {
        var item = Enqueue(name, url, dest, sha1, size);
        return WaitAsync(item);
    }

    private static Task<DownloadItem> WaitAsync(DownloadItem item)
    {
        var tcs = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (item.State == DownloadState.Done || item.State == DownloadState.Failed)
        {
            tcs.TrySetResult(item);
            return tcs.Task;
        }
        PropertyChangedEventHandler h = null;
        h = (s, e) =>
        {
            if (e.PropertyName != nameof(DownloadItem.State)) return;
            if (item.State == DownloadState.Done || item.State == DownloadState.Failed)
            {
                item.PropertyChanged -= h;
                tcs.TrySetResult(item);
            }
        };
        item.PropertyChanged += h;
        return tcs.Task;
    }

    private async Task RunAsync(DownloadItem item)
    {
        try
        {
            await _slots.WaitAsync();
        }
        catch { return; }

        item.Cts = new CancellationTokenSource();
        var ct = item.Cts.Token;

        try
        {
            // 已存在且校验通过，直接算完成
            if (File.Exists(item.Dest))
            {
                if (string.IsNullOrEmpty(item.Sha1) || Hashes.Sha1File(item.Dest) == item.Sha1)
                {
                    item.Received = new FileInfo(item.Dest).Length;
                    item.Total = item.Received;
                    item.State = DownloadState.Done;
                    item.Note = "已存在";
                    ItemFinished?.Invoke(item);
                    return;
                }
            }

            item.State = DownloadState.Running;
            item.Note = "连接中";
            Directory.CreateDirectory(Path.GetDirectoryName(item.Dest)!);

            var part = item.Dest + ".part";
            long start = File.Exists(part) ? new FileInfo(part).Length : 0;

            using var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
            if (start > 0) req.Headers.Range = new RangeHeaderValue(start, null);

            using var resp = await Http.C.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // 服务器认为已经下完了，走校验
                start = 0;
                try { File.Delete(part); } catch { }
                item.State = DownloadState.Running;
                await DownloadToFileAsync(item.Url, part, item, ct);
            }
            else
            {
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentRange?.HasRange == true)
                {
                    item.Total = (resp.Content.Headers.ContentRange.Length ?? 0);
                }
                else
                {
                    start = 0;
                    item.Total = resp.Content.Headers.ContentLength ?? item.Total;
                }

                item.Received = start;
                var stream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(part, start > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.None, 1 << 16, true);

                var buf = new byte[81920];
                var sw = Stopwatch.StartNew();
                long lastBytes = item.Received;
                double lastSec = 0;

                while (true)
                {
                    int n;
                    try { n = await stream.ReadAsync(buf, ct); }
                    catch (OperationCanceledException) { throw; }
                    if (n <= 0) break;
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    item.Received += n;

                    var sec = sw.Elapsed.TotalSeconds;
                    if (sec - lastSec >= 0.4)
                    {
                        var inst = (item.Received - lastBytes) / (sec - lastSec);
                        item.Speed = item.Speed <= 0 ? inst : item.Speed * 0.6 + inst * 0.4;
                        lastBytes = item.Received;
                        lastSec = sec;
                    }
                }
                item.Speed = 0;
            }

            // 校验
            if (!string.IsNullOrEmpty(item.Sha1))
            {
                var got = Hashes.Sha1File(part);
                if (!string.Equals(got, item.Sha1, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(part); } catch { }
                    item.State = DownloadState.Failed;
                    item.Note = "校验失败，已删除坏文件";
                    ItemFinished?.Invoke(item);
                    return;
                }
            }

            if (File.Exists(item.Dest)) File.Delete(item.Dest);
            File.Move(part, item.Dest);

            if (item.Total <= 0) item.Total = item.Received;
            item.Received = item.Total;
            item.State = DownloadState.Done;
            item.Note = "完成";
            ItemFinished?.Invoke(item);
        }
        catch (OperationCanceledException)
        {
            item.State = DownloadState.Paused;
            item.Note = "已暂停，可继续";
            item.Speed = 0;
        }
        catch (Exception ex)
        {
            item.State = DownloadState.Failed;
            item.Note = ex.Message.Length > 120 ? ex.Message[..120] : ex.Message;
            item.Speed = 0;
            Log.Write("DL", $"{item.Name} 失败: {ex.Message}");
            ItemFinished?.Invoke(item);
        }
        finally
        {
            _slots.Release();
        }
    }

    private static async Task DownloadToFileAsync(string url, string part, DownloadItem item, CancellationToken ct)
    {
        using var resp = await Http.C.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        item.Total = resp.Content.Headers.ContentLength ?? 0;
        await using var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            await fs.WriteAsync(buf.AsMemory(0, n), ct);
            item.Received += n;
        }
    }

    public void Resume(DownloadItem item)
    {
        if (item.State != DownloadState.Paused && item.State != DownloadState.Failed) return;
        item.State = DownloadState.Pending;
        item.Note = "重新排队";
        _ = RunAsync(item);
    }

    public void ClearFinished()
    {
        Ui.Do(() =>
        {
            for (int i = Items.Count - 1; i >= 0; i--)
                if (Items[i].State == DownloadState.Done) Items.RemoveAt(i);
        });
    }

    public void PauseAll()
    {
        foreach (var i in Items) i.Pause();
    }
}
