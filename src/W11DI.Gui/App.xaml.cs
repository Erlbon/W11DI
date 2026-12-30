using System;
using System.Windows;

namespace W11DI.Gui
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (s, ex) =>
            {
                MessageBox.Show(ex.Exception.Message, "W11DI", MessageBoxButton.OK, MessageBoxImage.Error);
                ex.Handled = true;
            };
            // -Snapshot <file.png> [-Theme light|dark]: scan, draw the window into a picture and quit. Read-only; used to
            // check the look without anyone sitting at the window.
            // -Packs <folder>: start on this pack folder instead of the remembered one (it is not remembered).
            // -Online, with -Snapshot: press "Look online" before the picture. It asks the sources and downloads no driver.
            string snapshot = null, theme = null, packs = null;
            bool online = Array.Exists(e.Args, a => a.Equals("-Online", StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i + 1 < e.Args.Length; i++)
            {
                if (e.Args[i].Equals("-Snapshot", StringComparison.OrdinalIgnoreCase)) snapshot = e.Args[i + 1];
                if (e.Args[i].Equals("-Theme", StringComparison.OrdinalIgnoreCase)) theme = e.Args[i + 1];
                if (e.Args[i].Equals("-Packs", StringComparison.OrdinalIgnoreCase)) packs = e.Args[i + 1];
            }
            var w = new MainWindow(snapshot, theme, packs, online);
            MainWindow = w;
            w.Show();
        }
    }
}
