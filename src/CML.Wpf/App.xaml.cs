using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using CML.Core.Common;

namespace CML.Wpf;

public partial class App : Application{
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e){
        // 单实例：重复打开时激活已在运行的窗口，避免两个进程同时写配置/日志/下载文件
        _singleInstanceMutex = new Mutex(true, @"Local\CML.Launcher.SingleInstance", out var createdNew);
        if(!createdNew){
            ActivateRunningInstance();
            Shutdown();
            return;
        }
        _ownsMutex = true;

        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>{
            CMLLog.Error("未处理异常", args.Exception);
            var detail = args.Exception.InnerException?.Message ?? args.Exception.Message;
            Toast.Error($"CML 出错了：{detail}", args.Exception.ToString());
            args.Handled = true;
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e){
        if(_ownsMutex){
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* 已释放时忽略 */ }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    // 找到已运行的 CML 主窗口并还原到前台
    private static void ActivateRunningInstance(){
        var self = Environment.ProcessId;
        var proc = Process.GetProcessesByName("CML")
            .FirstOrDefault(p => p.Id != self && p.MainWindowHandle != IntPtr.Zero);
        if(proc is null) return;
        ShowWindow(proc.MainWindowHandle, 9); // SW_RESTORE
        SetForegroundWindow(proc.MainWindowHandle);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
