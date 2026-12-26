using System.IO;
using System.Text.Json.Nodes;

namespace CML.Core.Minecraft;

// 版本规则检查（os/features），与 version json 中 libraries/arguments 的 rules 字段配合。
public static class RuleCheck{
    public static bool Allow(JsonNode? rules){
        if(rules is not JsonArray arr) return true;

        var required = false;
        foreach(var rule in arr.OfType<JsonObject>()){
            var isRight = true;

            // 操作系统
            if(rule["os"] is JsonObject os){
                if(os["name"] is JsonValue nameVal && nameVal.TryGetValue(out string? osName)){
                    isRight &= osName switch
                    {
                        "windows" => true,
                        "unknown" => true,
                        _ => false,
                    };
                }
                if(os["arch"] is JsonValue archVal && archVal.TryGetValue(out string? arch)){
                    // 简化处理：仅允许 x64 与无要求
                    isRight &= arch != "x86" && !arch.Contains("arm");
                }
            }

            // 特性（我们不开 Quick Play、不是 Demo）
            if(rule["features"] is JsonObject feats){
                isRight &= feats["is_demo_user"] is null;
                if(feats.Any(p => p.Key.Contains("quick_play"))) isRight = false;
            }

            var isAllow = rule["action"]?.GetValue<string>() != "disallow";
            if(isRight) required = isAllow;
        }
        return required;
    }
}
