using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace GpuLens
{
    public partial class App : Application
    {
        const string MutexName = @"Local\GpuLens.SingleInstance";
        const string ShowEventName = @"Local\GpuLens.Show";
        const string AlertEventName = @"Local\GpuLens.Alert";

        Mutex? _mutex;
        EventWaitHandle? _showEvent;
        EventWaitHandle? _alertEvent;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int processId);
        MainWindow? _window;

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += (_, args) =>
            {
                MessageBox.Show(args.Exception.Message, "GPU Lens hit an error", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            // Opened by clicking an alert (gpulens:alert link)?
            bool fromAlert = e.Args.Any(a => a.StartsWith("gpulens:", StringComparison.OrdinalIgnoreCase));

            // Only one GPU Lens at a time. A second launch just brings the first one to the front.
            _mutex = new Mutex(true, MutexName, out bool firstInstance);
            if (!firstInstance)
            {
                try
                {
                    AllowSetForegroundWindow(-1); // let the running copy come to the front
                    using var existing = EventWaitHandle.OpenExisting(fromAlert ? AlertEventName : ShowEventName);
                    existing.Set();
                }
                catch { /* first instance is still starting */ }
                Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _alertEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AlertEventName);
            var handles = new WaitHandle[] { _showEvent, _alertEvent };
            var listener = new Thread(() =>
            {
                while (true)
                {
                    int which = WaitHandle.WaitAny(handles);
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (which == 1) _window?.OpenFromAlert();
                        else _window?.ShowFromTray();
                    });
                }
            })
            { IsBackground = true, Name = "GpuLens show listener" };
            listener.Start();

            base.OnStartup(e);

            bool startInTray = e.Args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
            _window = new MainWindow();
            MainWindow = _window;
            if (!startInTray) _window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _mutex?.ReleaseMutex(); } catch { /* not owned */ }
            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
