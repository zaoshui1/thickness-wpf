using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace ThicknessStation.App
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (s, args) => LogStartupError(args.ExceptionObject as Exception);
            base.OnStartup(e);

            try
            {
                // 全局运行日志缓冲：先挂到 TraceBus，任何页面都能读到完整历史
                Services.TraceLogBuffer.Attach();

                var window = new MainWindow();
                MainWindow = window;

                bool shot = Array.IndexOf(e.Args, "--shot") >= 0;
                bool check = Array.IndexOf(e.Args, "--check") >= 0;

                // 自测/截图模式：窗口挪到桌面外，不挡用户正在用的屏幕
                if (shot || check)
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -4200;
                    window.Top = 0;

                    foreach (var arg in e.Args)
                    {
                        if (!arg.StartsWith("--size=")) continue;
                        var parts = arg.Substring(7).Split('x');
                        double w, h;
                        if (parts.Length == 2 &&
                            double.TryParse(parts[0], out w) && double.TryParse(parts[1], out h) &&
                            w > 400 && h > 400)
                        {
                            window.Width = w;
                            window.Height = h;
                        }
                    }
                }

                window.Show();

                if (shot)
                {
                    int debugTab = -1;
                    foreach (var arg in e.Args)
                    {
                        if (!arg.StartsWith("--tab=")) continue;
                        int parsed;
                        if (int.TryParse(arg.Substring(6), out parsed)) debugTab = parsed;
                    }
                    if (Array.IndexOf(e.Args, "--dialog") >= 0)
                    {
                        AutoShot.RunInsertDialog(window, window.DataContext as ViewModels.MainViewModel);
                        return;
                    }
                    AutoShot.Run(window, Array.IndexOf(e.Args, "--all") >= 0, debugTab);
                }
                else if (check)
                {
                    SelfCheck.Run(window, Array.IndexOf(e.Args, "--quiet") < 0);
                }
            }
            catch (Exception ex)
            {
                LogStartupError(ex);
                MessageBox.Show(ex.ToString(), "测厚检测工位启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
            }
        }

        private static void LogStartupError(Exception ex)
        {
            if (ex == null) return;
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "start-error.txt");
                File.WriteAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + ex);
            }
            catch { }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogStartupError(e.Exception);
            MessageBox.Show(e.Exception.Message, "测厚检测工位", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        }
    }
}
