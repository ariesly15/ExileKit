using System;
using System.Threading.Tasks;
using System.Windows;

namespace ExileKit
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // 无窗口检测子进程：结果写 JSON 后立即退出，绝不创建 MainWindow。
            // 1466 个 env 文件的枚举/解压全部留在这个进程里，退出时内存随进程销毁彻底归还，
            // 主进程因此不会把 LOH 撑到 GB 级再靠 GC 慢慢回收。
            if (e.Args.Length >= 3 && e.Args[0] == ExileKit.Core.PatchStateProbe.Arg)
            {
                var result = ExileKit.Core.PatchStateProbe.Run(
                    e.Args[1], e.Args.Length >= 4 ? e.Args[3] : "purple");
                ExileKit.Core.PatchStateProbe.WriteResult(e.Args[2], result);
                Environment.Exit(result.Ok ? 0 : 1);
                return;
            }

            // 先注册异常处理器再调用 base.OnStartup：后者会创建 MainWindow，
            // 启动期 XAML/构造异常若晚注册就捕获不到，只剩静默崩溃。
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

            Log.Info("========== 应用启动 ==========");

            // 原生标题栏归 DWM 管，WPF 改不到；深色主题下不同步会留一条白标题栏。
            // 类处理器对之后创建的所有窗口都生效（主窗口与各弹窗），不必逐个窗口写代码。
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) =>
                {
                    if (s is Window w)
                        Utils.WindowChrome.SetDarkTitleBar(w, Utils.ThemePalette.IsDark);
                }));

            base.OnStartup(e);   // 放在最后：MainWindow 构造期间的异常也能被上面的处理器捕获
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Log.Info($"应用退出（code={e.ApplicationExitCode}）");
            base.OnExit(e);
        }
    }
}
