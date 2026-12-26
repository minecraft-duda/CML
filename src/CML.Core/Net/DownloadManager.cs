namespace CML.Core.Net;

// 右下角悬浮窗展示的活跃下载任务。
public sealed class ActiveDownload{
    public required string Id { get; init; }
    public string Name { get; set; } = "";

    // 0~1；-1 表示进度不确定（如逐文件统计前的阶段）。
    public double Progress { get; internal set; } = -1;
    public string Current { get; internal set; } = "";

    public bool Indeterminate => Progress < 0;
    public double ProgressValue => Progress < 0 ? 0 : Math.Min(Progress, 1);

    internal CancellationTokenSource Cts { get; } = new();
}

// 全局下载任务管理：任何页面发起的下载/安装操作都注册为任务， 由主窗口右下角悬浮窗统一展示，每个任务可独立取消。
public static class DownloadManager{
    private static readonly Dictionary<string, ActiveDownload> Tasks = new();

    // 任务集合变化/进度更新时触发（可能在后台线程）。
    public static event Action? Changed;

    public static IReadOnlyCollection<ActiveDownload> Active
    {
        get { lock (Tasks) return Tasks.Values.ToList(); }
    }

    // 注册一个新任务并显示在悬浮窗。
    public static ActiveDownload Start(string name){
        var t = new ActiveDownload { Id = Guid.NewGuid().ToString("N"), Name = name };
        lock(Tasks) Tasks[t.Id] = t;
        Raise();
        return t;
    }

    // 取消指定任务（触发其取消令牌）。
    public static void Cancel(string id){
        ActiveDownload? t;
        lock(Tasks) Tasks.TryGetValue(id, out t);
        if(t is null) return;
        try { t.Cts.Cancel(); } catch { /* ignore */ }
        Raise();
    }

    // 更新任务进度/当前条目。
    public static void Update(ActiveDownload t, string? current = null, double? progress = null){
        if(current is not null) t.Current = current;
        if(progress is not null) t.Progress = progress.Value;
        Raise();
    }

    // 批量下载进度适配器：(done, total, current, doneBytes, totalBytes) → 悬浮窗。
    public static Progress<(int done, int total, string current, long db, long tb)> ProgressFor(ActiveDownload t)
        => new(p => Update(t,
            p.current is { Length: > 0 } ? $"{p.current}（{p.done}/{p.total}）" : "",
            p.total > 0 ? (double)p.done / p.total : -1));

    // 任务结束（成功/失败/取消）时从悬浮窗移除。
    public static void Finish(ActiveDownload t){
        lock(Tasks) Tasks.Remove(t.Id);
        Raise();
    }

    // 执行一个已注册任务的工作体：结束（无论成败取消）后自动移除。
    public static async Task<T> RunAsync<T>(ActiveDownload t, Func<CancellationToken, Task<T>> work){
        try { return await work(t.Cts.Token); }
        finally { Finish(t); }
    }

    public static async Task RunAsync(ActiveDownload t, Func<CancellationToken, Task> work){
        try { await work(t.Cts.Token); }
        finally { Finish(t); }
    }

    private static void Raise(){
        try { Changed?.Invoke(); } catch { /* 订阅方异常不影响下载 */ }
    }
}
