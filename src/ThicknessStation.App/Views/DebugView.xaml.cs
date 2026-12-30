using System.Windows.Controls;

namespace ThicknessStation.App.Views
{
    public partial class DebugView : UserControl
    {
        public DebugView()
        {
            InitializeComponent();
        }

        // 串口列表在弹出前重扫：见 Behaviors\ComboPortRefresh.cs（XAML 里 bh:ComboPortRefresh.Enabled="True"）
    }
}
