using System.Windows;
using System.Windows.Controls;
using ThicknessStation.App.ViewModels;
using ThicknessStation.Core.Data;

namespace ThicknessStation.App.Views
{
    /// <summary>
    /// 数据库页后台：勾选删除与改判必须先拿到 DataGrid 的 SelectedItems，所以在 code-behind 里转交 VM。
    /// </summary>
    public partial class DatabaseView : UserControl
    {
        public DatabaseView()
        {
            InitializeComponent();
        }

        private DatabasePageViewModel Vm
        {
            get { return DataContext as DatabasePageViewModel; }
        }

        private void OnQuery(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.Query();
        }

        private void OnQueryAll(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.Refresh(true);
        }

        private void OnExport(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.ExportQuery();
        }

        private void OnInsert(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.Insert();
        }

        private void OnDeleteByCondition(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.DeleteByCondition();
        }

        private void OnDeleteSelected(object sender, RoutedEventArgs e)
        {
            CommitEdit();
            if (Vm != null) Vm.DeleteSelected(Grid.SelectedItems);
        }

        private void OnDeleteBySn(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.DeleteBySn();
        }

        private void OnDeleteAll(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.DeleteAll();
        }

        private void OnRejudgePass(object sender, RoutedEventArgs e)
        {
            CommitEdit();
            if (Vm != null) Vm.Rejudge(Grid.SelectedItems, true);
        }

        private void OnRejudgeFail(object sender, RoutedEventArgs e)
        {
            CommitEdit();
            if (Vm != null) Vm.Rejudge(Grid.SelectedItems, false);
        }

        private void CommitEdit()
        {
            try
            {
                if (Grid.CommitEdit(DataGridEditingUnit.Row, true)) return;
            }
            catch { }
        }
    }
}
