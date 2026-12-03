using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using KeyPulse.Core;

namespace KeyPulse
{
    public partial class App : Application
    {
        DateTime lastErrorBox = DateTime.MinValue;

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnDispatcherException;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => WriteError(a.ExceptionObject as Exception);
            base.OnStartup(e);
        }

        void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            string path = WriteError(e.Exception);
            e.Handled = true;

            // Failed before the main window came up: report and exit instead of lingering invisibly.
            if (MainWindow == null || !MainWindow.IsLoaded)
            {
                MessageBox.Show("KeyPulse 启动失败：\n\n" + e.Exception.Message +
                                (path != null ? "\n\n详细信息已写入：\n" + path : ""),
                                "KeyPulse", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            if ((DateTime.Now - lastErrorBox).TotalSeconds < 5) return;
            lastErrorBox = DateTime.Now;
            MessageBox.Show(
                "KeyPulse 遇到了一个问题，但会继续运行。\n\n" + e.Exception.Message +
                (path != null ? "\n\n详细信息已写入：\n" + path : ""),
                "KeyPulse", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        static string WriteError(Exception ex)
        {
            if (ex == null) return null;
            try
            {
                Directory.CreateDirectory(Storage.Dir);
                string path = Path.Combine(Storage.Dir, "error.log");
                var sb = new StringBuilder();
                sb.AppendLine("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====");
                sb.AppendLine(ex.ToString());
                sb.AppendLine();
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                return path;
            }
            catch { return null; }
        }
    }
}
