using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ThicknessStation.App.Controls;
using ThicknessStation.App.ViewModels;

namespace ThicknessStation.App
{
    /// <summary>
    /// 离屏截图（--shot，加 --all 逐页）：窗口在桌面外渲染，逐页存到 exe 同级的 shots\ 目录。
    /// 只用于开发期自检，不影响正常启动。
    /// </summary>
    internal static class AutoShot
    {
        private static readonly int[] AllPages = { 0, 1, 2, 3 };
        private static readonly string[] PageNames = { "01-数据页", "02-设置页", "03-调试页", "04-数据库页" };

        public static void Run(Window window, bool allPages, int debugTab)
        {
            var vm = window.DataContext as MainViewModel;
            if (vm == null)
            {
                Shutdown();
                return;
            }

            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shots");
            try { Directory.CreateDirectory(dir); } catch { }

            if (debugTab >= 0)
            {
                RunDebugTab(window, vm, dir, debugTab);
                return;
            }

            int[] pages = allPages ? AllPages : new[] { 0 };
            int step = 0;

            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2200) };
            timer.Tick += (sender, args) =>
            {
                try
                {
                    if (step >= pages.Length)
                    {
                        timer.Stop();
                        try { vm.Shutdown(); } catch { }
                        Shutdown();
                        return;
                    }

                    vm.SelectedPageIndex = pages[step];

                    if (pages[step] == 0) SeedChart(window);

                    // 让绑定、布局与曲线完成一轮渲染再抓图
                    window.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);
                    window.UpdateLayout();

                    string path = Path.Combine(dir, PageNames[pages[step]] + ".png");
                    Capture(window, path);
                    step++;
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.AppendAllText(Path.Combine(dir, "shot-error.txt"),
                            DateTime.Now.ToString("HH:mm:ss") + "  " + ex + Environment.NewLine);
                    }
                    catch { }
                    step++;
                }
            };

            timer.Start();
        }

        /// <summary>单独截调试页的某个页签（IF-01 / IF-02 / IF-03 / IF-04），供开发期逐页核对。</summary>
        private static void RunDebugTab(Window window, MainViewModel vm, string dir, int tabIndex)
        {
            int step = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2200) };
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                try
                {
                    vm.SelectedPageIndex = 2;
                    window.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);
                    window.UpdateLayout();

                    var tabs = FindChild<TabControl>(window);
                    if (tabs != null) tabs.SelectedIndex = tabIndex;

                    window.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);
                    window.UpdateLayout();

                    Capture(window, Path.Combine(dir, "0" + (5 + tabIndex) + "-调试页-" + (tabIndex + 1) + ".png"));
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(dir, "shot-error.txt"), ex.ToString() + Environment.NewLine); } catch { }
                }

                step++;
                try { vm.Shutdown(); } catch { }
                Shutdown();
            };
            timer.Start();
        }

        /// <summary>单独截“插入记录”表单（--dialog），供开发期核对表单布局。</summary>
        public static void RunInsertDialog(Window owner, MainViewModel vm)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shots");
            try { Directory.CreateDirectory(dir); } catch { }

            var dialog = new InsertRecordDialog(vm)
            {
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4200,
                Top = 0
            };
            dialog.Show();

            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                try
                {
                    dialog.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);
                    dialog.UpdateLayout();
                    Capture(dialog, Path.Combine(dir, "05-插入记录表单.png"));
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(dir, "shot-error.txt"), ex.ToString() + Environment.NewLine); } catch { }
                }

                try { dialog.Close(); } catch { }
                try { vm.Shutdown(); } catch { }
                Shutdown();
            };
            timer.Start();
        }

        /// <summary>仅截图用：给曲线灌一段演示数据，正式运行不执行。</summary>
        private static void SeedChart(Window window)
        {
            var chart = FindChild<TrendChart>(window);
            if (chart == null || chart.HasSamples) return;

            DateTime t0 = DateTime.Now.AddSeconds(-40);
            var rnd = new Random(7);
            for (int i = 0; i < 72; i++)
            {
                double a = 3.2700 + 0.0014 * Math.Sin(i / 5.0) + (rnd.NextDouble() - 0.5) * 0.0008;
                double b = 3.2900 + 0.0011 * Math.Cos(i / 6.0) + (rnd.NextDouble() - 0.5) * 0.0008;
                double t = 23.4525 - (a - 3.2700) - (b - 3.2900) + (rnd.NextDouble() - 0.5) * 0.0012;
                chart.AddPoint(t0.AddSeconds(i * 0.5), a, b, t, 23.5000, 23.4000);
            }
        }

        private static T FindChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var typed = child as T;
                if (typed != null) return typed;
                var nested = FindChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void Capture(Window window, string path)
        {
            var element = window.Content as FrameworkElement ?? window;

            double w = element.ActualWidth > 1 ? element.ActualWidth : window.Width;
            double h = element.ActualHeight > 1 ? element.ActualHeight : window.Height;
            if (w < 10 || h < 10) throw new InvalidOperationException("窗口尺寸无效：" + w + "x" + h);

            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);

            // 白底，避免透明区域在查看器里发黑
            var background = new DrawingVisual();
            using (var dc = background.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF9)), null, new Rect(0, 0, w, h));
            }
            bitmap.Render(background);
            bitmap.Render(element);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                encoder.Save(stream);
            }
        }

        private static void Shutdown()
        {
            var app = Application.Current;
            if (app != null) app.Shutdown(0);
        }
    }
}
