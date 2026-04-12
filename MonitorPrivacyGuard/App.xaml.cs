using Microsoft.UI.Xaml;
using System;
using System.IO;
using System.Threading;
using MonitorPrivacyGuard.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace MonitorPrivacyGuard
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private const string MainInstanceMutexName = @"Local\MonitorPrivacyGuard.MainInstance";
        private const string MainActivationEventName = @"Local\MonitorPrivacyGuard.ActivateMainWindow";

        private Window? _window;
        private ElevatedOverlayHelperHost? _elevatedOverlayHelperHost;
        private Mutex? _mainInstanceMutex;
        private EventWaitHandle? _mainActivationEvent;
        private RegisteredWaitHandle? _mainActivationWaitHandle;
        private int _hasPendingActivationRequest;
        private bool _ownsMainInstance;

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
            if (ElevatedOverlayHelperHost.TryParseLaunchArguments(args.Arguments, out int parentProcessId, out string shutdownEventName))
            {
                _elevatedOverlayHelperHost = new ElevatedOverlayHelperHost(parentProcessId, shutdownEventName);
                _elevatedOverlayHelperHost.Start();
                return;
            }

            if (!TryRegisterMainInstance())
            {
                SignalMainInstance();
                Exit();
                return;
            }

            MainWindow mainWindow = new(args.Arguments);
            _window = mainWindow;
            if (mainWindow.ShouldStartMinimized)
            {
                mainWindow.MinimizeToTray();
                ActivateMainWindowIfRequested();
                return;
            }

            ActivateMainWindowIfRequested();
            _window.Activate();
        }

        /// <summary>
        /// メインウインドウの HWND をアプリケーションスコープに登録する。
        /// </summary>
        internal static void RegisterMainWindowHandle(IntPtr hwnd)
        {
            MainWindowHandle = hwnd;
        }

        internal static void ReleaseMainInstance()
        {
            if (Current is App app)
            {
                app.DisposeMainInstanceRegistration();
            }
        }

        private bool TryRegisterMainInstance()
        {
            _mainInstanceMutex = new Mutex(initiallyOwned: true, MainInstanceMutexName, out bool createdNew);
            if (!createdNew)
            {
                _mainInstanceMutex.Dispose();
                _mainInstanceMutex = null;
                return false;
            }

            _ownsMainInstance = true;
            _mainActivationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, MainActivationEventName);
            _mainActivationWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _mainActivationEvent,
                (_, _) => RequestMainWindowActivation(),
                null,
                Timeout.InfiniteTimeSpan,
                executeOnlyOnce: false);

            return true;
        }

        private static void SignalMainInstance()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using EventWaitHandle activationEvent = EventWaitHandle.OpenExisting(MainActivationEventName);
                    activationEvent.Set();
                    return;
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    Thread.Sleep(50);
                }
                catch (UnauthorizedAccessException)
                {
                    return;
                }
            }
        }

        private void RequestMainWindowActivation()
        {
            if (_window is not MainWindow mainWindow)
            {
                Interlocked.Exchange(ref _hasPendingActivationRequest, 1);
                return;
            }

            mainWindow.DispatcherQueue.TryEnqueue(mainWindow.ActivateFromExternalInstance);
        }

        private void ActivateMainWindowIfRequested()
        {
            if (Interlocked.Exchange(ref _hasPendingActivationRequest, 0) == 0 ||
                _window is not MainWindow mainWindow)
            {
                return;
            }

            mainWindow.ActivateFromExternalInstance();
        }

        private void DisposeMainInstanceRegistration()
        {
            _mainActivationWaitHandle?.Unregister(null);
            _mainActivationWaitHandle = null;
            _mainActivationEvent?.Dispose();
            _mainActivationEvent = null;

            if (_mainInstanceMutex is not null)
            {
                if (_ownsMainInstance)
                {
                    _mainInstanceMutex.ReleaseMutex();
                }

                _mainInstanceMutex.Dispose();
                _mainInstanceMutex = null;
                _ownsMainInstance = false;
            }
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
