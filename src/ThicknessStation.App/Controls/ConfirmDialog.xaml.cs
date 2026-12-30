using System.Windows;

namespace ThicknessStation.App.Controls
{
    public partial class ConfirmDialog : Window
    {
        public ConfirmDialog()
        {
            InitializeComponent();
        }

        public bool InputVisible
        {
            set { InputPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
        }

        public string InputLabelText
        {
            set { InputLabel.Text = value ?? string.Empty; }
        }

        public string InputText
        {
            get { return InputBox.Text; }
            set { InputBox.Text = value ?? string.Empty; }
        }

        private void OnOk(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }

    /// <summary>现场用的两个对话框：是/否确认、带原因的输入确认。</summary>
    public static class Dialogs
    {
        public static bool Confirm(Window owner, string title, string message)
        {
            var dialog = new ConfirmDialog
            {
                Title = title,
                Owner = owner,
                TitleText = { Text = title },
                MessageText = { Text = message }
            };
            return dialog.ShowDialog() == true;
        }

        public static bool Prompt(Window owner, string title, string message, string label, out string text)
        {
            text = null;
            var dialog = new ConfirmDialog
            {
                Title = title,
                Owner = owner,
                TitleText = { Text = title },
                MessageText = { Text = message },
                InputVisible = true,
                InputLabelText = label
            };
            dialog.InputBox.Focus();
            if (dialog.ShowDialog() != true) return false;
            text = dialog.InputText;
            return true;
        }
    }
}
