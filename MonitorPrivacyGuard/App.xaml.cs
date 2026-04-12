using Microsoft.UI.Xaml;
using System;
using System.IO;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace MonitorPrivacyGuard
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private Window? _window;

        /// <summary>
        /// メインウインドウの HWND。ページからファイルピッカー等で使用する。
        /// </summary>
        public static IntPtr MainWindowHandle { get; private set; }

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            InitializeComponent();
            UnhandledException += App_UnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            MainWindow mainWindow = new(args.Arguments);
            _window = mainWindow;
            if (mainWindow.ShouldStartMinimized)
            {
                mainWindow.MinimizeToTray();
                return;
            }

            _window.Activate();
        }

        /// <summary>
        /// メインウインドウの HWND をアプリケーションスコープに登録する。
        /// </summary>
        internal static void RegisterMainWindowHandle(IntPtr hwnd)
        {
            MainWindowHandle = hwnd;
        }

        private static void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            WriteCrashLog(e.Exception);
        }

        private static void CurrentDomain_UnhandledException(object sender, System.UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                WriteCrashLog(exception);
            }
        }

        private static void WriteCrashLog(Exception exception)
        {
            string directory = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MonitorPrivacyGuard");

            Directory.CreateDirectory(directory);
            File.AppendAllText(System.IO.Path.Combine(directory, "crash.log"), exception + Environment.NewLine);
        }
    }
}
