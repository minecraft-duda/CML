using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;

namespace CML.Wpf.Pages;

public partial class AboutPage : UserControl, IStatusConsumer{
    public AboutPage(){
        InitializeComponent();
        // 版本号取自程序集信息，避免发版时忘记改文案
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"v{ver?.ToString(3) ?? "0.0.1"} （Beta Version）";
        EnvText.Text = $".NET {Environment.Version} · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture}";
    }

    public void Attach(MainWindow window){
        // 关于页不需要状态栏交互
    }
}
