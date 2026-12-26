using System.Net.Http;
using System.Text;

namespace CML.Core.Net;

// 共享 HttpClient 与基础请求方法。
public static class HttpUtil{
    public static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    }){
        // 不设整体超时：大文件流式下载由 Downloader 的单文件上限与调用方取消令牌控制
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders =
        {
            { "User-Agent", "CML/1.0 (Cat Minecraft Launcher; github.com/CML)" },
        },
    };

    public static async Task<string> GetStringAsync(string url, CancellationToken ct = default){
        using var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public static async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct = default)
        => await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);

    // 发送表单 POST（微软 OAuth 等），返回响应文本。
    public static async Task<string> PostFormAsync(string url, IEnumerable<KeyValuePair<string, string>> form,
        CancellationToken ct = default){
        using var content = new FormUrlEncodedContent(form);
        using var resp = await Client.PostAsync(url, content, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if(!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {body}", null, resp.StatusCode);
        return body;
    }

    // 发送 JSON POST，返回响应文本。
    public static async Task<string> PostJsonAsync(string url, string json,
        IEnumerable<KeyValuePair<string, string>>? headers = null, CancellationToken ct = default){
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        if(headers != null)
            foreach(var (k, v) in headers)
                req.Headers.Add(k, v);
        using var resp = await Client.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if(!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {body}", null, resp.StatusCode);
        return body;
    }

    // 带 Bearer 授权头的 GET（Mojang 服务接口）。
    public static async Task<string> GetStringAuthorizedAsync(string url, string bearerToken,
        CancellationToken ct = default){
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);
        using var resp = await Client.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if(!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {body}", null, resp.StatusCode);
        return body;
    }
}
