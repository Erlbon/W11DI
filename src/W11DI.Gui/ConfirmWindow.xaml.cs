using System;
using System.Windows;

namespace W11DI.Gui
{
    /// <summary>A themed yes/no dialog. Cancel is the default button, so Enter never confirms by accident.</summary>
    public partial class ConfirmWindow : Window
    {
        public ConfirmWindow(Window owner, string title, string heading, string body, string list, string okText)
        {
            InitializeComponent();
            Owner = owner;
            Title = title;
            TxtHeading.Text = heading;
            TxtBody.Text = body;
            TxtList.Text = list ?? "";
            TxtList.Visibility = string.IsNullOrEmpty(list) ? Visibility.Collapsed : Visibility.Visible;
            BtnOk.Content = okText;
            SourceInitialized += (s, e) => ThemeManager.SetTitleBar(this, ThemeManager.IsDark);
        }

        public static bool Ask(Window owner, string title, string heading, string body, string list, string okText)
        {
            return new ConfirmWindow(owner, title, heading, body, list, okText).ShowDialog() == true;
        }

        /// <summary>A message with one OK button.</summary>
        public static void Tell(Window owner, string heading, string body, string list = null)
        {
            var w = new ConfirmWindow(owner, "W11DI", heading, body, list, "OK");
            w.BtnCancel.Visibility = Visibility.Collapsed;
            w.BtnCancel.IsDefault = false;
            w.BtnOk.IsDefault = true;
            w.ShowDialog();
        }

        private void Ok_Click(object sender, RoutedEventArgs e) { DialogResult = true; }
        private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; }
    }
}
