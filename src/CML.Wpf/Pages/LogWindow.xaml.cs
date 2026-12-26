using System.IO;
using System.Text;
using System.Windows;

namespace CML.Wpf.Pages;

public partial class LogWindow : Window{
    private readonly StringBuilder _buffer = new();

    public LogWindow(){
        InitializeComponent();
        // 游戏退出时自动关闭日志窗口（异常退出则保留以便排查）
        GameLauncher.OnGameExited += OnGameExited;
        Closed += (_, _) => GameLauncher.OnGameExited -= OnGameExited;
    }

    private void OnGameExited(string versionName, int exitCode){
        Dispatcher.BeginInvoke(() =>{
            if(exitCode == 0){
                Close();
            }
            else{
                Append($"游戏 {versionName} 异常退出（退出码 {exitCode}），日志窗口已保留以便排查，可手动关闭。");
            }
        });
    }

    public void Append(string line){
        if(!Dispatcher.CheckAccess()){
            Dispatcher.BeginInvoke(() => Append(line));
            return;
        }
        _buffer.AppendLine(line);
        LogBox.Text = _buffer.ToString();
    }

    private void LogBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e){
        LogBox.ScrollToEnd();
    }

    private void Copy_Click(object sender, RoutedEventArgs e){
        Clipboard.SetText(_buffer.ToString());
    }

    private void Clear_Click(object sender, RoutedEventArgs e){
        _buffer.Clear();
        LogBox.Clear();
    }
}
