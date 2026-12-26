using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Auth;

public enum AccountType{
    Offline,
    Microsoft,
}

// 一个可启动的账户。
public sealed class Account{
    public AccountType Type { get; set; } = AccountType.Offline;
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string AccessToken { get; set; } = "";
    // 微软账户：OAuth refresh_token。
    public string RefreshToken { get; set; } = "";
    // MC access token 过期时间（Unix 秒）；离线账户为 0。
    public long ExpiresAt { get; set; }
    public string? Xuid { get; set; }
    public string? ClientId { get; set; }
    public bool IsLastUsed { get; set; }

    public bool IsMicrosoft => Type == AccountType.Microsoft;

    public override string ToString() => $"{Name}（{(IsMicrosoft ? "微软正版" : "离线")}）";
}

// 账户持久化（%APPDATA%\CML\accounts.json）。
public static class AccountManager{
    private static string FilePath => Path.Combine(CmlPaths.DataDir, "accounts.json");

    public static List<Account> LoadAll(){
        try{
            if(!File.Exists(FilePath)) return [];
            var node = JsonNode.Parse(File.ReadAllText(FilePath));
            return node is { } root
                ? JsonSerializerToList(root)
                : [];
        }
        catch(Exception ex){
            CMLLog.Error("读取账户文件失败", ex);
            return [];
        }
    }

    private static List<Account> JsonSerializerToList(JsonNode root){
        var list = new List<Account>();
        if(root["accounts"] is not JsonArray arr) return list;
        foreach(var a in arr.OfType<JsonObject>()){
            list.Add(new Account
            {
                Type = a["type"]?.GetValue<int>() == 1 ? AccountType.Microsoft : AccountType.Offline,
                Name = a["name"]?.GetValue<string>() ?? "",
                Uuid = a["uuid"]?.GetValue<string>() ?? "",
                AccessToken = a["accessToken"]?.GetValue<string>() ?? "",
                RefreshToken = a["refreshToken"]?.GetValue<string>() ?? "",
                ExpiresAt = a["expiresAt"]?.GetValue<long>() ?? 0,
                Xuid = a["xuid"]?.GetValue<string>(),
                ClientId = a["clientId"]?.GetValue<string>(),
                IsLastUsed = a["isLastUsed"]?.GetValue<bool>() ?? false,
            });
        }
        return list;
    }

    public static void SaveAll(IEnumerable<Account> accounts){
        var root = new JsonObject
        {
            ["accounts"] = new JsonArray(accounts.Select(a => (JsonNode)new JsonObject
            {
                ["type"] = (int)a.Type,
                ["name"] = a.Name,
                ["uuid"] = a.Uuid,
                ["accessToken"] = a.AccessToken,
                ["refreshToken"] = a.RefreshToken,
                ["expiresAt"] = a.ExpiresAt,
                ["xuid"] = a.Xuid,
                ["clientId"] = a.ClientId,
                ["isLastUsed"] = a.IsLastUsed,
            }).ToArray()),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }

    public static Account LoadLastOrDefault(){
        var all = LoadAll();
        return all.FirstOrDefault(a => a.IsLastUsed) ?? all.FirstOrDefault() ?? new Account();
    }

    public static void SetLastUsed(Account account){
        var all = LoadAll();
        foreach(var a in all) a.IsLastUsed = ReferenceEquals(a, account) || a.Uuid == account.Uuid;
        var target = all.FirstOrDefault(a => a.Uuid == account.Uuid && a.Type == account.Type);
        if(target is null) all.Add(account);
        target!.IsLastUsed = true;
        SaveAll(all);
    }

    public static void Upsert(Account account){
        var all = LoadAll();
        var idx = all.FindIndex(a => a.Uuid == account.Uuid && a.Type == account.Type);
        if(idx >= 0) all[idx] = account;
        else all.Add(account);
        SaveAll(all);
    }

    public static void Remove(Account account){
        var all = LoadAll();
        all.RemoveAll(a => a.Uuid == account.Uuid && a.Type == account.Type);
        SaveAll(all);
    }
}

// 离线账户 UUID：Java UUID.nameUUIDFromBytes("OfflinePlayer:" + name) 的等价实现（v3）。
public static class OfflineAuth{
    public static Account CreateAccount(string name){
        var uuid = NameToUuid(name);
        return new Account
        {
            Type = AccountType.Offline,
            Name = name,
            Uuid = uuid.ToString("N").Replace("-", ""), // Minecraft 接受无连字符 uuid
            AccessToken = "0",
            ClientId = "CML",
        };
    }

    public static Guid NameToUuid(string name){
        var hash = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // variant RFC 4122
        return new Guid(hash);
    }
}
