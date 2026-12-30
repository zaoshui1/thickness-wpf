using System;
using System.Windows;
using System.Windows.Controls;
using ThicknessStation.App.Services;
using ThicknessStation.App.ViewModels;

namespace ThicknessStation.App.Views
{
    public partial class DataView : UserControl
    {
        private DataPageViewModel _vm;

        public DataView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _vm = DataContext as DataPageViewModel;
            if (_vm != null) _vm.SampleArrived += OnSample;
            TraceLogBuffer.Changed += OnLogChanged;
            OnLogChanged();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_vm != null) _vm.SampleArrived -= OnSample;
            TraceLogBuffer.Changed -= OnLogChanged;
        }

        private void OnSample(DateTime time, double a, double b, double thickness)
        {
            Chart.AddPoint(time, a, b, thickness, _vm.UpperLimit, _vm.LowerLimit);
        }

        private void OnLogChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnLogChanged));
                return;
            }

            LogText.Text = TraceLogBuffer.SnapshotText();
            LogCount.Text = TraceLogBuffer.Count + " 条";
            LogScroll.ScrollToEnd();
        }
    }
}
