using System.Windows.Controls;

namespace ThicknessStation.App.Views
{
    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
        }

        // 串口列表在弹出前重扫：见 Behaviors\ComboPortRefresh.cs（XAML 里 bh:ComboPortRefresh.Enabled="True"）
    }
}
