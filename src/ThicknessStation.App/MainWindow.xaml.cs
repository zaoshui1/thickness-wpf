using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ThicknessStation.App.ViewModels;

namespace ThicknessStation.App
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainViewModel();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            var vm = DataContext as MainViewModel;
            if (vm != null) vm.Shutdown();
        }

        /// <summary>点界面空白区域时移开输入焦点（输入框失焦后提交绑定，也和现场鼠标操作习惯一致）。</summary>
        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as DependencyObject;
            if (element == null) return;
            // 下拉列表是独立窗口：点条目的这次按下不属于本窗口，取不到本窗口就直接放过
            if (Window.GetWindow(element) != this) return;
            if (FindAncestor<TextBox>(element) != null) return;
            if (FindAncestor<ButtonBase>(element) != null) return;
            if (FindAncestor<ScrollBar>(element) != null) return;
            // 下拉框及其弹出条目：Preview 阶段清焦点会让 Popup 在条目选中前收起，
            // 表现为“点条目只有悬停高亮、显示值与绑定值都不变”，全部下拉框都会中招。
            if (FindAncestor<ComboBox>(element) != null) return;
            if (FindAncestor<Popup>(element) != null) return;

            Keyboard.ClearFocus();
        }

        private static T FindAncestor<T>(DependencyObject element) where T : DependencyObject
        {
            while (element != null)
            {
                var typed = element as T;
                if (typed != null) return typed;
                element = element is Visual || element is Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return null;
        }
    }
}
