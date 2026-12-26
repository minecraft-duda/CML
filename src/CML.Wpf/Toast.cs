namespace CML.Wpf;

// 提示条类型（对应 PCL 的四色 hint）
public enum ToastKind{ Info, Success, Warning, Error }

// 全局提示条门面：任意页面/弹层可直接调用，不必持有主窗口引用。
public static class Toast{
    private static MainWindow? _host;

    public static bool HasHost => _host is not null;

    public static void Attach(MainWindow host) => _host = host;

    public static void Info(string text) => Show(text, ToastKind.Info);
    public static void Success(string text) => Show(text, ToastKind.Success);
    public static void Warning(string text) => Show(text, ToastKind.Warning);

    // detail：完整错误信息，点击提示条可查看
    public static void Error(string text, string? detail = null) => Show(text, ToastKind.Error, detail);

    private static void Show(string text, ToastKind kind, string? detail = null){
        if(text.Length == 0) return;
        if(_host is not null){
            _host.ShowToast(text, kind, detail);
            return;
        }
        // 主窗口尚未创建（如启动阶段崩溃）：回退系统对话框，避免信息丢失
        System.Windows.MessageBox.Show(text, "CML", System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Warning);
    }
}
