using System;
using System.Threading.Tasks;
using System.Windows;
using DeskDrawer.Services;

namespace DeskDrawer
{
    public partial class App : Application
    {
        public static AppHost Host { get; private set; } = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (_, a) =>
            {
                Log.Error("未处理的异常", a.Exception);
                MessageBox.Show("发生错误：" + a.Exception.Message, "桌面抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
                a.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("未处理的异常（非 UI 线程）", a.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, a) => Log.Error("Task 异常", a.Exception);

            Host = new AppHost();
            Host.Start(e.Args);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Host?.Shutdown();
            base.OnExit(e);
        }
    }
}
