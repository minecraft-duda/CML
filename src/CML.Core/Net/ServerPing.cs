using System.IO;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace CML.Core.Net;

// MC Java 版服务器状态（Server List Ping 协议查询结果）。
public sealed record ServerStatus(string Motd, string Version, int Online, int Max, int LatencyMs, byte[]? Favicon);

// MC Java 版服务器状态查询
public static class ServerPing{
    public static async Task<ServerStatus> QueryAsync(string hostPort, CancellationToken ct = default){
        var host = hostPort.Trim();
        var port = 25565;
        var colon = host.LastIndexOf(':');
        if(colon > 0 && host.LastIndexOf(']') < colon){
            port = int.Parse(host[(colon + 1)..]);
            host = host[..colon].Trim('[', ']');
        }

        using var client = new TcpClient();
        var connect = client.ConnectAsync(host, port, ct).AsTask();
        if(await Task.WhenAny(connect, Task.Delay(10000, ct)) != connect || !client.Connected)
            throw new IOException("连接失败或超时（10 秒）");
        await using var stream = client.GetStream();
        stream.ReadTimeout = 10000;
        stream.WriteTimeout = 10000;

        // handshake：协议版本 -1 = 仅查询；nextState 1 = 状态
        var hs = new MemoryStream();
        WriteVarInt(hs, 0x00);
        WriteVarInt(hs, -1);
        WriteString(hs, host);
        hs.WriteByte((byte)(port >> 8));
        hs.WriteByte((byte)port);
        WriteVarInt(hs, 1);
        await SendPacketAsync(stream, hs.ToArray(), ct);

        // status request
        await SendPacketAsync(stream, [0x00], ct);

        // status response：包总长 + packet id + 字符串长度 + json
        await ReadVarIntAsync(stream, ct);
        var id = await ReadVarIntAsync(stream, ct);
        if(id != 0x00) throw new IOException("服务器响应异常");
        var jsonLen = await ReadVarIntAsync(stream, ct);
        if(jsonLen is < 0 or > 2_000_000) throw new IOException("响应长度异常");
        var json = System.Text.Encoding.UTF8.GetString(await ReadBytesAsync(stream, jsonLen, ct));

        // ping/pong 测延迟
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ping = new MemoryStream();
        WriteVarInt(ping, 0x01);
        WriteLong(ping, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await SendPacketAsync(stream, ping.ToArray(), ct);
        await ReadVarIntAsync(stream, ct);
        var pongId = await ReadVarIntAsync(stream, ct);
        if(pongId == 0x01){
            for(var i = 0; i < 8; i++) await stream.ReadByteAsync(ct);
        }
        var latency = (int)sw.ElapsedMilliseconds;

        var root = JsonNode.Parse(json) as JsonObject ?? throw new IOException("状态信息解析失败");
        var version = root["version"]?["name"]?.GetValue<string>() ?? "未知";
        var online = root["players"]?["online"]?.GetValue<int>() ?? 0;
        var max = root["players"]?["max"]?.GetValue<int>() ?? 0;
        var favicon = DecodeFavicon(root["favicon"]?.GetValue<string>());
        return new ServerStatus(Flatten(root["description"]), version, online, max, latency, favicon);
    }

    // MOTD 可能是字符串或 {text/translate/extra} 嵌套结构，递归拍平成纯文本。
    private static string Flatten(JsonNode? node){
        if(node is null) return "";
        if(node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        if(node is JsonObject o){
            var text = o["text"]?.GetValue<string>() ?? "";
            if(text.Length == 0) text = o["translate"]?.GetValue<string>() ?? "";
            return text + string.Join("", (o["extra"] as JsonArray ?? []).Select(Flatten));
        }
        return "";
    }

    private static byte[]? DecodeFavicon(string? data){
        const string prefix = "data:image/png;base64,";
        if(data is null || !data.StartsWith(prefix, StringComparison.Ordinal)) return null;
        try{ return Convert.FromBase64String(data[prefix.Length..]); }
        catch{ return null; }
    }

    private static async Task SendPacketAsync(NetworkStream stream, byte[] data, CancellationToken ct){
        var packet = new MemoryStream();
        WriteVarInt(packet, data.Length);
        packet.Write(data);
        var bytes = packet.ToArray();
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    private static void WriteVarInt(MemoryStream s, int value){
        var v = (uint)value;
        while((v & 0xFFFFFF80) != 0){
            s.WriteByte((byte)((v & 0x7F) | 0x80));
            v >>= 7;
        }
        s.WriteByte((byte)v);
    }

    private static void WriteString(MemoryStream s, string text){
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        WriteVarInt(s, bytes.Length);
        s.Write(bytes);
    }

    private static void WriteLong(MemoryStream s, long value){
        var b = BitConverter.GetBytes(value);
        if(BitConverter.IsLittleEndian) Array.Reverse(b);
        s.Write(b);
    }

    private static async Task<int> ReadVarIntAsync(NetworkStream stream, CancellationToken ct){
        var result = 0;
        for(var shift = 0; shift < 28; shift += 7){
            var b = await stream.ReadByteAsync(ct);
            if(b < 0) throw new IOException("服务器连接中断");
            result |= (b & 0x7F) << shift;
            if((b & 0x80) == 0) return result;
        }
        throw new IOException("VarInt 过长");
    }

    private static async Task<byte[]> ReadBytesAsync(NetworkStream stream, int length, CancellationToken ct){
        var bytes = new byte[length];
        for(var read = 0; read < length;){
            var n = await stream.ReadAsync(bytes.AsMemory(read, length - read), ct);
            if(n <= 0) throw new IOException("服务器连接中断");
            read += n;
        }
        return bytes;
    }

    private static async Task<int> ReadByteAsync(this NetworkStream stream, CancellationToken ct){
        var buf = new byte[1];
        var n = await stream.ReadAsync(buf, ct);
        return n == 0 ? -1 : buf[0];
    }
}
