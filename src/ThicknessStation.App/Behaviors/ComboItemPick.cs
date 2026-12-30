using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ThicknessStation.App.Behaviors
{
    /// <summary>
    /// 下拉条目按下鼠标就直接选中。
    /// 为什么需要：本工程的下拉框用了自写 ComboBox 模板，Popup 打开期间 ComboBox 以 SubTree 方式
    /// 捕获鼠标，条目此时 IsMouseCaptured 为 true，ListBoxItem 自己的按下逻辑会直接放弃选中
    /// （表现为“条目只有悬停高亮/焦点框，选中与绑定值都不变”）。这里在隧道阶段先把
    /// ComboBox.SelectedItem 设成该条目的数据项，选中、双向回写、框内显示全部走既有绑定。
    /// 挂在 ComboBoxItem 的隐式样式上，所有下拉自动生效，不需要逐个视图接线。
    /// </summary>
    public static class ComboItemPick
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(ComboItemPick), new PropertyMetadata(false, OnEnabledChanged));

        public static bool GetEnabled(DependencyObject element)
        {
            return element != null && (bool)element.GetValue(EnabledProperty);
        }

        public static void SetEnabled(DependencyObject element, bool value)
        {
            if (element != null) element.SetValue(EnabledProperty, value);
        }

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var item = d as ComboBoxItem;
            if (item == null) return;

            item.PreviewMouseLeftButtonDown -= OnPreviewDown;
            if (e.NewValue is bool && (bool)e.NewValue)
                item.PreviewMouseLeftButtonDown += OnPreviewDown;
        }

        private static void OnPreviewDown(object sender, MouseButtonEventArgs e)
        {
            var item = sender as ComboBoxItem;
            if (item == null) return;

            var combo = ItemsControl.ItemsControlFromItemContainer(item) as ComboBox;
            if (combo == null) return;

            // 条目的 DataContext 继承自下拉框本身（视图模型），不能用；优先问容器生成器要数据项
            object data = null;
            if (combo.ItemContainerGenerator != null)
            {
                object fromGenerator = combo.ItemContainerGenerator.ItemFromContainer(item);
                if (!Equals(fromGenerator, DependencyProperty.UnsetValue)) data = fromGenerator;
            }
            if (data == null) data = item.Content;
            if (data == null) return;

            combo.SelectedItem = data;
            combo.IsDropDownOpen = false;
        }
    }
}
