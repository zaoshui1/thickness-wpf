using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ThicknessStation.App.Behaviors
{
    /// <summary>串口列表可在下拉弹出前重扫的视图模型。</summary>
    public interface IPortListRefresh
    {
        void RefreshPorts();
    }

    /// <summary>当前是否有下拉框正在展开（供后台周期扫描避让）。</summary>
    public static class ComboOpenState
    {
        private static readonly System.Collections.Generic.HashSet<ComboBox> Open =
            new System.Collections.Generic.HashSet<ComboBox>();

        public static bool AnyOpen
        {
            get { return Open.Count > 0; }
        }

        internal static void Opened(ComboBox combo)
        {
            if (combo != null) Open.Add(combo);
        }

        internal static void Closed(ComboBox combo)
        {
            Open.Remove(combo);
        }
    }

    /// <summary>
    /// 串口下拉在弹出「之前」重扫本机串口。
    /// 挂在 PreviewMouseLeftButtonDown（隧道阶段，先于切换按钮的按下处理）：
    /// 未展开时先刷新数据源，弹出后条目就已是最终条目，点条目由原生 Selector 选中并回写。
    /// 不要在 DropDownOpened 里刷新——那时条目容器已生成，重建会导致点条目选不中。
    /// </summary>
    public static class ComboPortRefresh
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(ComboPortRefresh), new PropertyMetadata(false, OnEnabledChanged));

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
            var combo = d as ComboBox;
            if (combo == null) return;

            combo.PreviewMouseLeftButtonDown -= OnBeforeOpen;
            combo.DropDownOpened -= OnDropDownOpened;
            combo.DropDownClosed -= OnDropDownClosed;
            combo.Unloaded -= OnUnloaded;

            if (e.NewValue is bool && (bool)e.NewValue)
            {
                combo.PreviewMouseLeftButtonDown += OnBeforeOpen;
                combo.DropDownOpened += OnDropDownOpened;
                combo.DropDownClosed += OnDropDownClosed;
                combo.Unloaded += OnUnloaded;
            }
        }

        private static void OnDropDownOpened(object sender, System.EventArgs e)
        {
            ComboOpenState.Opened(sender as ComboBox);
        }

        private static void OnDropDownClosed(object sender, System.EventArgs e)
        {
            ComboOpenState.Closed(sender as ComboBox);
        }

        // 视图被卸载（切页/关窗）时把展开记录撤掉，避免展开集合只增不减，让周期扫描永远避让
        private static void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ComboOpenState.Closed(sender as ComboBox);
        }

        private static void OnBeforeOpen(object sender, MouseButtonEventArgs e)
        {
            var combo = sender as ComboBox;
            if (combo == null || combo.IsDropDownOpen) return;
            var refreshable = combo.DataContext as IPortListRefresh;
            if (refreshable != null) refreshable.RefreshPorts();
        }
    }
}
