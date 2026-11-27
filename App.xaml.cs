using System;
using System.Threading.Tasks;
using System.Windows;

namespace RedBeastTool.Wpf
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Log.Info("========== 应用启动 ==========");

            DispatcherUnhandledException += (s, a) =>
            {
                var ex = a.Exception;
                // WPF DataGrid 偶发布局竞态：ComputeCellsPanelHorizontalOffset 在视觉树尚未接好时
                // 调 TransformToAncestor 抛 InvalidOperationException，非致命、后续布局会自愈，静默掉不弹窗。
                if (ex is InvalidOperationException &&
                    (ex.Message?.Contains("不是此 Visual 的上级") == true ||
                     ex.Message?.Contains("not an ancestor of this Visual") == true) &&
                    ex.StackTrace?.Contains("DataGridCellsPanel") == true)
                {
                    Log.Warn("忽略 DataGrid 布局竞态: " + ex.Message);
                    a.Handled = true;
                    return;
                }
                // WPF 延迟 BAML 资源解析失败（XamlParseException，内部 FormatException "令牌无效"、
                // "找不到资源"等）：属于 XAML 本身的错误，必须暴露出来，否则会掩盖真正的 bug。
                // 注：曾在此静默，导致「点魔物显示页卡死」被掩盖。
                Log.Error("UI 线程未处理异常", ex);
                MessageBox.Show("发生错误：" + ex.Message, "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                a.Handled = true;
            };

            TaskScheduler.UnobservedTaskException += (s, a) =>
            {
                Log.Error("未观察的 Task 异常", a.Exception);
                a.SetObserved();
            };

            AppDomain.CurrentDomain.UnhandledException += (s, a) =>
                Log.Error("致命未处理异常", a.ExceptionObject as Exception);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Log.Info($"应用退出（code={e.ApplicationExitCode}）");
            base.OnExit(e);
        }
    }
}
