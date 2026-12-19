using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using Forms = System.Windows.Forms;

namespace GpuLens.Core
{
    /// <summary>System tray icon with a menu and pop-up alerts (Windows toasts on 10/11).</summary>
    public sealed class TrayService : IDisposable
    {
        readonly Forms.NotifyIcon _icon;
        readonly Forms.ToolStripMenuItem _normal, _gaming, _battery;

        public event Action? OpenRequested;
        public event Action? ExitRequested;
        public event Action<ProfileKind>? ProfileRequested;
        /// <summary>The user clicked the last alert.</summary>
        public event Action? AlertClicked;

        public TrayService()
        {
            _icon = new Forms.NotifyIcon
            {
                Text = "GPU Lens",
                Icon = LoadIcon(),
                Visible = true,
            };

            var menu = new Forms.ContextMenuStrip();
            var open = new Forms.ToolStripMenuItem("Open GPU Lens");
            open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
            open.Click += (_, _) => OpenRequested?.Invoke();
            menu.Items.Add(open);
            menu.Items.Add(new Forms.ToolStripSeparator());

            _normal = new Forms.ToolStripMenuItem("Normal mode");
            _gaming = new Forms.ToolStripMenuItem("Gaming mode");
            _battery = new Forms.ToolStripMenuItem("Battery mode");
            _normal.Click += (_, _) => ProfileRequested?.Invoke(ProfileKind.Normal);
            _gaming.Click += (_, _) => ProfileRequested?.Invoke(ProfileKind.Gaming);
            _battery.Click += (_, _) => ProfileRequested?.Invoke(ProfileKind.Battery);
            menu.Items.Add(_normal);
            menu.Items.Add(_gaming);
            menu.Items.Add(_battery);
            menu.Items.Add(new Forms.ToolStripSeparator());

            var exit = new Forms.ToolStripMenuItem("Exit");
            exit.Click += (_, _) => ExitRequested?.Invoke();
            menu.Items.Add(exit);

            _icon.ContextMenuStrip = menu;
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
            };
            _icon.BalloonTipClicked += (_, _) => AlertClicked?.Invoke();

            _toastsReady = RegisterForToasts();
        }

        const string AppId = "GpuLens.App";
        readonly bool _toastsReady;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        /// <summary>
        /// Registers GPU Lens with Windows so its toasts show with its name and icon,
        /// and so it gets its own entry in Settings → System → Notifications.
        /// </summary>
        static bool RegisterForToasts()
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                string iconPath = Path.Combine(AppSettings.Folder, "icon.png");
                if (!File.Exists(iconPath))
                {
                    var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/GpuLens.png"));
                    if (res != null)
                    {
                        using Stream src = res.Stream;
                        using FileStream dst = File.Create(iconPath);
                        src.CopyTo(dst);
                    }
                }

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId, writable: true))
                {
                    key.SetValue("DisplayName", "GPU Lens");
                    if (File.Exists(iconPath)) key.SetValue("IconUri", iconPath);
                }

                // gpulens: link, so clicking a toast (pop-up or notification centre) always reaches GPU Lens.
                string? exe = Environment.ProcessPath;
                if (exe != null)
                {
                    using RegistryKey proto = Registry.CurrentUser.CreateSubKey(@"Software\Classes\gpulens", writable: true);
                    proto.SetValue("", "URL:GPU Lens");
                    proto.SetValue("URL Protocol", "");
                    using RegistryKey cmd = proto.CreateSubKey(@"shell\open\command", writable: true);
                    cmd.SetValue("", $"\"{exe}\" \"%1\"");
                }
                SetCurrentProcessExplicitAppUserModelID(AppId);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void SetProfile(ProfileKind kind)
        {
            _normal.Checked = kind == ProfileKind.Normal;
            _gaming.Checked = kind == ProfileKind.Gaming;
            _battery.Checked = kind == ProfileKind.Battery;
        }

        public void SetTooltip(string text)
        {
            // NotifyIcon tooltips are limited in length.
            _icon.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text;
        }

        /// <summary>
        /// Shows a Windows toast notification (listed as "GPU Lens" in Settings → Notifications).
        /// Falls back to a tray balloon if toasts aren't available.
        /// </summary>
        public void ShowAlert(string title, string text, bool warning)
        {
            if (_toastsReady)
            {
                try
                {
                    var xml = new XmlDocument();
                    xml.LoadXml(
                        "<toast activationType=\"protocol\" launch=\"gpulens:alert\"><visual><binding template=\"ToastGeneric\">" +
                        $"<text>{System.Security.SecurityElement.Escape(title)}</text>" +
                        $"<text>{System.Security.SecurityElement.Escape(text)}</text>" +
                        "</binding></visual></toast>");
                    var toast = new ToastNotification(xml);
                    ToastNotificationManager.CreateToastNotifier(AppId).Show(toast);
                    return;
                }
                catch (Exception ex) { Log.Warn("toast notification", ex); }
            }
            _icon.ShowBalloonTip(8000, title, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }

        static System.Drawing.Icon LoadIcon()
        {
            try
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/GpuLens.ico"));
                if (info != null)
                {
                    using var stream = info.Stream;
                    return new System.Drawing.Icon(stream, new System.Drawing.Size(16, 16));
                }
            }
            catch { /* fall back */ }
            return System.Drawing.SystemIcons.Application;
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
    }
}
