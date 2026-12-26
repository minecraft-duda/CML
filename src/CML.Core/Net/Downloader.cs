using System.IO;
using System.Security.Cryptography;
using CML.Core.Common;

namespace CML.Core.Net;

// 一个待下载文件（含候选源与校验信息）。
public sealed class DownloadTask{
    public required string DestPath { get; init; }
    public required IEnumerable<string> Urls { get; init; }
    public string? Sha1 { get; init; }
    public long Size { get; init; } // 0 = 未知
    public string DisplayName { get; init; } = "";

    // 所有下载源均校验失败时是否保留最后下载的内容。 资源文件与老版本库的索引元数据存在过期问题（Mojang CDN 已知缺陷）， 主流启动器（PCL/HMCL）对此采取保留并告警的策略。
    public bool TolerateHashMismatch { get; init; }

    public override string ToString() => DisplayName is { Length: > 0 } d ? d : Path.GetFileName(DestPath);
}

// 文件下载器：多候选源依次重试、SHA1 校验、临时文件原子替换、批量并发下载。
public static class Downloader{
    private const int PerFileRetry = 2;

    // 下载单个文件。文件已存在且校验通过时跳过。
    public static async Task<bool> DownloadFileAsync(DownloadTask task, CancellationToken ct = default){
        // 已存在且校验通过 → 跳过；容错模式下信任已有文件（下载均为原子写入，存在即完整）
        if(File.Exists(task.DestPath)){
            if(task.TolerateHashMismatch || VerifyHash(task.DestPath, task.Sha1, task.Size))
                return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(task.DestPath)!);
        var tmp = task.DestPath + ".CML-dl";

        Exception? lastError = null;
        var lastFailureWasHashMismatch = false;
        foreach(var url in task.Urls){
            for(var attempt = 0; attempt <= PerFileRetry; attempt++){
                try{
                    ct.ThrowIfCancellationRequested();
                    lastFailureWasHashMismatch = false;
                    // 单文件整体上限 10 分钟：镜像慢速大文件不能被 HttpClient 全局超时掐断
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    attemptCts.CancelAfter(TimeSpan.FromMinutes(10));
                    using var resp = await HttpUtil.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token);
                    resp.EnsureSuccessStatusCode();
                    await using (var src = await resp.Content.ReadAsStreamAsync(attemptCts.Token))
                    await using (var dst = File.Create(tmp)){
                        await src.CopyToAsync(dst, 256 * 1024, attemptCts.Token);
                    }
                    // 必须先关闭写入句柄再校验：File.Create 默认 FileShare.None，
                    // 句柄未关闭时重新打开读取会共享冲突，导致校验恒失败

                    // 校验
                    if(!VerifyHash(tmp, task.Sha1, task.Size)){
                        lastFailureWasHashMismatch = true;
                        throw new IOException($"{task} 下载后校验失败（源：{url}）");
                    }

                    // 原子替换
                    if(File.Exists(task.DestPath)) File.Delete(task.DestPath);
                    File.Move(tmp, task.DestPath);
                    return true;
                }
                catch(OperationCanceledException) when (ct.IsCancellationRequested){
                    // 用户主动取消：清理临时文件后原样抛出
                    TryDelete(tmp);
                    throw;
                }
                catch(Exception ex){
                    // 非用户取消的取消异常 = 单文件超时，转为可读错误并继续重试其他源
                    lastError = ex is OperationCanceledException
                        ? new IOException($"{task} 下载超时（源：{url}）", ex)
                        : ex;
                    // tmp 留给容错分支判断（校验失败时保留最后副本），仅在最终放弃时清理
                    if(attempt < PerFileRetry) await Task.Delay(300, ct);
                }
            }
        }

        // 容错：所有源都校验失败但拿到了内容 → 保留最后下载的副本并告警
        if(task.TolerateHashMismatch && lastFailureWasHashMismatch && File.Exists(tmp)){
            if(File.Exists(task.DestPath)) File.Delete(task.DestPath);
            File.Move(tmp, task.DestPath);
            CMLLog.Warn($"{task} 所有下载源校验均失败（索引元数据过期），已保留下载内容继续");
            return true;
        }

        TryDelete(tmp);
        throw new IOException($"下载失败：{task}（尝试了 {task.Urls.Count()} 个下载源）", lastError);
    }

    // 批量并发下载并汇报进度。progress: (已完成文件数, 总文件数, 当前文件名)。
    public static async Task DownloadBatchAsync(IEnumerable<DownloadTask> tasks,
        IProgress<(int doneFiles, int totalFiles, string current, long doneBytes, long totalBytes)>? progress = null,
        int parallelism = 12, CancellationToken ct = default){
        var list = tasks.ToList();
        if(list.Count == 0) return;
        var totalBytes = list.Sum(t => t.Size);
        long doneBytes = 0;
        var done = 0;
        var failures = new List<string>();

        using var gate = new SemaphoreSlim(parallelism);
        var reportLock = new object();

        void Report(string current) => progress?.Report((done, list.Count, current, doneBytes, totalBytes));

        await Task.WhenAll(list.Select(async task =>{
            await gate.WaitAsync(ct);
            try{
                Report(task.ToString());
                var isNew = await DownloadFileAsync(task, ct);
                var size = task.Size > 0 ? task.Size
                    : (File.Exists(task.DestPath) ? new FileInfo(task.DestPath).Length : 0);
                lock(reportLock){
                    done++;
                    if(isNew) doneBytes += size;
                    else if (task.Size > 0) doneBytes += task.Size;
                }
                CMLLog.Info(isNew ? $"下载完成：{task}" : $"已存在，跳过：{task}");
            }
            catch(OperationCanceledException){
                throw;
            }
            catch(Exception ex){
                lock(reportLock){
                    done++;
                    failures.Add($"{task}: {ex.Message}");
                }
                CMLLog.Error($"下载失败：{task}", ex);
            }
            finally
            {
                gate.Release();
                Report("");
            }
        })).ConfigureAwait(false);

        if(failures.Count > 0)
            throw new IOException($"{failures.Count} 个文件下载失败：\n" + string.Join("\n", failures.Take(8)));
    }

    private static bool VerifyHash(string path, string? sha1, long expectedSize){
        try{
            var fi = new FileInfo(path);
            // SHA1 优先；仅当没有 SHA1 信息时才用大小判断
            // （老版本索引的 size 元数据可能过期，不能与 sha1 同时作为硬性条件）
            if(sha1 is { Length: 40 }){
                using var fs = fi.OpenRead();
                var hash = Convert.ToHexStringLower(SHA1.HashData(fs));
                return hash.Equals(sha1, StringComparison.OrdinalIgnoreCase);
            }
            if(expectedSize > 0) return fi.Length == expectedSize;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path){
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
