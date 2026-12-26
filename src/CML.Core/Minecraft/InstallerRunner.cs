using System.Diagnostics;
using System.IO;
using CML.Core.Common;

namespace CML.Core.Minecraft;

// 以 --installClient 方式运行 Forge / NeoForge 官方安装器。
public static class InstallerRunner{
    // 运行安装器 jar。优先用较高版本的 Java（Forge/NeoForge 1.17+ 安装器需要 Java 16+）。
    public static async Task RunInstallerAsync(string installerJar, string gameDir, CancellationToken ct = default){
        var java = JavaFinder.FindBest(minMajor: 17)
                   ?? JavaFinder.FindBest(minMajor: 8)
                   ?? throw new IOException("未找到可用的 Java 17+ 来运行加载器安装器，请先安装 Java 或在设置中指定 Java 路径");

        // NeoForge 安装器 --installClient 要求游戏目录存在启动器 profile，没有会直接报错退出；
        // Forge 安装器也会因此告警。启动器们（PCL/HMCL）的做法就是预置一份空骨架。
        var profilePath = Path.Combine(gameDir, "launcher_profiles.json");
        if(!File.Exists(profilePath))
            File.WriteAllText(profilePath, """{"profiles": {}, "settings": {}}""");

        CMLLog.Info($"运行安装器：{java.Path} -jar {installerJar} --installClient {gameDir}");
        var psi = new ProcessStartInfo
        {
            FileName = java.Path,
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(installerJar);
        psi.ArgumentList.Add("--installClient");
        psi.ArgumentList.Add(gameDir);

        using var process = Process.Start(psi) ?? throw new IOException("安装器进程启动失败");
        process.OutputDataReceived += (_, e) => { if (e.Data != null) CMLLog.Info("[installer] " + e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) CMLLog.Warn("[installer] " + e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(ct);
        if(process.ExitCode != 0)
            throw new IOException($"安装器退出码 {process.ExitCode}，安装可能未完成（详情见日志）");
        CMLLog.Info("加载器安装器运行完毕");
    }
}
