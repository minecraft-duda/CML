using System.Diagnostics;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Auth;

// 微软登录，流程借鉴 PCL 的 6 步实现： 1) OAuth（浏览器 PKCE / 设备码 / 刷新令牌）→ 2) XBL → 3) XSTS → 4) MC token → 5) 持有验证 → 6) profile。 默认使用官方 Minecraft Launcher 公开客户端（00000000402b5328），无需自行在 Azure 申请。
public static class MicrosoftAuth{
    // ---------- 第 1 步：OAuth ----------

    public sealed record DeviceCodeInfo(string DeviceCode, string UserCode, string VerificationUri,
        int Interval, int ExpiresIn);

    public static async Task<DeviceCodeInfo> StartDeviceCodeAsync(string clientId, CancellationToken ct = default){
        var body = await HttpUtil.PostFormAsync(
            "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["tenant"] = "/consumers",
                ["scope"] = "XboxLive.signin offline_access",
            }, ct);
        var json = JsonNode.Parse(body) as JsonObject ?? throw new IOException("设备码响应解析失败：" + body);
        return new DeviceCodeInfo(
            json["device_code"]?.GetValue<string>() ?? throw new IOException("缺少 device_code"),
            json["user_code"]?.GetValue<string>() ?? "",
            json["verification_uri"]?.GetValue<string>() ?? "https://www.microsoft.com/link",
            json["interval"]?.GetValue<int>() is { } i and > 0 ? i : 5,
            json["expires_in"]?.GetValue<int>() ?? 900);
    }

    // 用 device_code 轮询令牌；用户尚未授权时返回 null（等待下次轮询）。
    public static async Task<(string AccessToken, string RefreshToken)?> PollDeviceCodeAsync(
        string clientId, string deviceCode, CancellationToken ct = default){
        try{
            var body = await HttpUtil.PostFormAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["device_code"] = deviceCode,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                }, ct);
            var json = JsonNode.Parse(body) as JsonObject;
            return (json?["access_token"]?.GetValue<string>() ?? "",
                    json?["refresh_token"]?.GetValue<string>() ?? "");
        }
        catch(HttpRequestException ex){
            var resp = ex.Message;
            if(resp.Contains("authorization_pending")) return null;
            if(resp.Contains("authorization_declined")) throw new IOException("你已取消授权");
            if(resp.Contains("expired_token")) throw new IOException("设备码已过期，请重新获取");
            throw;
        }
    }

    // 使用 refresh_token 换取新的 OAuth 令牌。
    public static async Task<(string AccessToken, string RefreshToken)> RefreshAsync(
        string clientId, string refreshToken, CancellationToken ct = default){
        var body = await HttpUtil.PostFormAsync(
            "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token",
                ["scope"] = "XboxLive.signin offline_access",
            }, ct);
        var json = JsonNode.Parse(body) as JsonObject ?? throw new IOException("刷新令牌响应解析失败：" + body);
        return (json["access_token"]?.GetValue<string>() ?? throw new IOException("刷新后缺少 access_token"),
                json["refresh_token"]?.GetValue<string>() ?? refreshToken);
    }

    // ---------- 浏览器登录（HMCL 同款：MSA 老端点 + oauth20_desktop.srf 默认回调，无需申请） ----------
    //
    // 注意：官方客户端没有注册 http://localhost 回调，本地 HttpListener 自动收码行不通；
    // 流程是「打开浏览器 → 用户登录 → 页面跳转到 oauth20_desktop.srf（会显示打不开）→
    // 用户把地址栏完整网址复制粘贴回启动器 → 启动器提取 code 到老 token 端点换取令牌」。

    // MSA 老版授权端点地址（回调到默认的 oauth20_desktop.srf）。
    public const string BrowserAuthorizeUrl =
        "https://login.live.com/oauth20_authorize.srf" +
        "?client_id=" + AppConfig.DefaultMsClientId +
        "&response_type=code" +
        "&redirect_uri=https%3A%2F%2Flogin.live.com%2Foauth20_desktop.srf" +
        "&scope=XboxLive.signin+offline_access" +
        "&display=touch&locale=zh-CN";

    // 从用户粘贴的地址栏内容中提取授权码；无 code 时返回 null。
    public static string? ParseAuthCode(string input){
        input = input.Trim();
        var idx = input.IndexOf("code=", StringComparison.OrdinalIgnoreCase);
        if(idx < 0) return null;
        var code = input[(idx + 5)..];
        var amp = code.IndexOf('&');
        if(amp >= 0) code = code[..amp];
        code = Uri.UnescapeDataString(code).Trim();
        return code.Length > 0 ? code : null;
    }

    // 用粘贴回来的授权码在 MSA 老 token 端点换取令牌（public client，无需密钥）。
    public static async Task<(string AccessToken, string RefreshToken)> ExchangeBrowserCodeAsync(
        string code, CancellationToken ct = default){
        var body = await HttpUtil.PostFormAsync(
            "https://login.live.com/oauth20_token.srf",
            new Dictionary<string, string>
            {
                ["client_id"] = AppConfig.DefaultMsClientId,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = "https://login.live.com/oauth20_desktop.srf",
            }, ct);
        var json = JsonNode.Parse(body) as JsonObject
            ?? throw new IOException("授权码换取令牌响应解析失败：" + body);
        if(json["error"] is { } err)
            throw new IOException("授权码换取令牌失败：" + err.GetValue<string>());
        return (json["access_token"]?.GetValue<string>() ?? throw new IOException("授权码换取令牌失败"),
                json["refresh_token"]?.GetValue<string>()
                    ?? throw new IOException("未获得 refresh_token，无法保存登录态"));
    }

    // ---------- 第 2~6 步 ----------

    public static async Task<Account> LoginFullAsync(string clientId, string oauthAccessToken,
        string oauthRefreshToken, CancellationToken ct = default){
        // 2. Xbox Live
        var xblResp = await HttpUtil.PostJsonAsync(
            "https://user.auth.xboxlive.com/user/authenticate",
            $$"""
            {
              "Properties": {
                "AuthMethod": "RPS",
                "SiteName": "user.auth.xboxlive.com",
                "RpsTicket": "d={{oauthAccessToken}}"
              },
              "RelyingParty": "http://auth.xboxlive.com",
              "TokenType": "JWT"
            }
            """, ct: ct);
        var xblToken = (JsonNode.Parse(xblResp) as JsonObject)?["Token"]?.GetValue<string>()
            ?? throw new IOException("XBL 认证失败");

        // 3. XSTS
        string xstsResp;
        try{
            xstsResp = await HttpUtil.PostJsonAsync(
                "https://xsts.auth.xboxlive.com/xsts/authorize",
                $$"""
                {
                  "Properties": {
                    "SandboxId": "RETAIL",
                    "UserTokens": ["{{xblToken}}"]
                  },
                  "RelyingParty": "rp://api.minecraftservices.com/",
                  "TokenType": "JWT"
                }
                """, ct: ct);
        }
        catch(HttpRequestException ex){
            // 参考 Xbox 错误码：2148916227 封禁 / 2148916233 未注册 Xbox / 2148916235 地区 / 2148916238 年龄
            throw new Exception(ex.Message.Contains("2148916227") ? "该微软账户已被封禁，无法登录"
                : ex.Message.Contains("2148916233") ? "该账户尚未注册 Xbox，请先注册再登录"
                : ex.Message.Contains("2148916235") ? "所在地区无法登录微软账户，请尝试更换网络"
                : ex.Message.Contains("2148916238") ? "账户年龄不足，需先修改出生日期为 18 岁以上"
                : "XSTS 认证失败：" + ex.Message, ex);
        }
        var xsts = JsonNode.Parse(xstsResp) as JsonObject ?? throw new IOException("XSTS 响应解析失败");
        var xstsToken = xsts["Token"]?.GetValue<string>() ?? throw new IOException("XSTS 认证失败");
        var uhs = xsts["DisplayClaims"]?["xui"]?[0]?["uhs"]?.GetValue<string>() ?? "";

        // 4. MC access token
        var mcResp = await HttpUtil.PostJsonAsync(
            "https://api.minecraftservices.com/authentication/login_with_xbox",
            $$"""{"identityToken": "XBL3.0 x={{uhs}};{{xstsToken}}"}""", ct: ct);
        var mcJson = JsonNode.Parse(mcResp) as JsonObject ?? throw new IOException("MC 登录响应解析失败");
        var mcToken = mcJson["access_token"]?.GetValue<string>() ?? throw new IOException("MC 登录失败");
        var expiresIn = mcJson["expires_in"]?.GetValue<int>() ?? 86400;
        var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn - 1200;

        // 5. 验证持有 MC
        var entResp = await HttpUtil.GetStringAuthorizedAsync(
            "https://api.minecraftservices.com/entitlements/mcstore", mcToken, ct);
        var ent = JsonNode.Parse(entResp) as JsonObject;
        if(ent?["items"] is not JsonArray items || items.Count == 0)
            throw new NoLicenseException("该微软账户未购买 Minecraft Java 版（或 Game Pass 已到期）");

        // 6. profile
        var profileResp = await HttpUtil.GetStringAuthorizedAsync(
            "https://api.minecraftservices.com/minecraft/profile", mcToken, ct);
        var profile = JsonNode.Parse(profileResp) as JsonObject ?? throw new IOException("profile 获取失败");
        var name = profile["name"]?.GetValue<string>()
            ?? throw new IOException("尚未创建 Minecraft 玩家档案，请先在 minecraft.net 创建");
        var uuid = profile["uuid"]?.GetValue<string>() ?? "";
        var xuid = profile["xuid"]?.GetValue<string>();

        return new Account
        {
            Type = AccountType.Microsoft,
            Name = name,
            Uuid = uuid.Replace("-", ""),
            AccessToken = mcToken,
            RefreshToken = oauthRefreshToken,
            ExpiresAt = expiresAt,
            Xuid = xuid,
            ClientId = clientId,
        };
    }

    // 确保微软账户的 MC token 可用（过期则用 refresh_token 刷新），返回可直接使用的账户。
    public static async Task<Account> EnsureValidTokenAsync(Account account, CancellationToken ct = default){
        if(!account.IsMicrosoft) return account;
        if(DateTimeOffset.UtcNow.ToUnixTimeSeconds() < account.ExpiresAt && account.AccessToken.Length > 0)
            return account;

        var clientId = string.IsNullOrWhiteSpace(account.ClientId)
            ? AppConfig.Current.EffectiveMsClientId
            : account.ClientId;
        if(string.IsNullOrWhiteSpace(clientId))
            throw new IOException("缺少微软登录 ClientId，请到设置页填写");

        var tokens = await RefreshAsync(clientId, account.RefreshToken, ct);
        var fresh = await LoginFullAsync(clientId, tokens.AccessToken, tokens.RefreshToken, ct);
        account.AccessToken = fresh.AccessToken;
        account.RefreshToken = fresh.RefreshToken;
        account.ExpiresAt = fresh.ExpiresAt;
        AccountManager.Upsert(account);
        return account;
    }

    public sealed class NoLicenseException(string msg) : Exception(msg);
}
