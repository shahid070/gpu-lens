using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GpuLens.Core
{
    public static class ProcessTools
    {
        /// <summary>Ending any of these can crash, freeze or log out Windows.</summary>
        static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "Secure System",
            "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso",
            "svchost", "dwm", "fontdrvhost", "audiodg", "explorer", "sihost", "ctfmon",
            "MsMpEng", "SecurityHealthService", "spoolsv", "WUDFHost", "conhost",
            "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost",
            "LockApp", "taskhostw", "RuntimeBroker", "dllhost", "WmiPrvSE", "vmmem", "vmmemWSL",
        };

        static readonly HashSet<string> BrowserNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "msedgewebview2", "brave", "opera", "opera_gx", "firefox",
            "vivaldi", "arc", "chromium", "zen", "librewolf", "waterfox", "yandex",
        };

        public static bool IsProtected(int pid, string name) =>
            pid <= 4 || pid == Environment.ProcessId || ProtectedNames.Contains(name);

        public static bool IsBrowser(string name) => BrowserNames.Contains(name);

        public static bool IsAdmin()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        /// <summary>
        /// Brings the app's window to the front. Background helpers (like a browser's GPU process)
        /// have no window, so we fall back to any window from a process with the same name.
        /// </summary>
        public static bool FocusApp(int pid, string name)
        {
            var windows = NativeMethods.GetTopLevelWindows();
            if (!windows.TryGetValue(pid, out IntPtr hWnd))
            {
                hWnd = IntPtr.Zero;
                foreach (var (otherPid, otherWnd) in windows)
                {
                    try
                    {
                        using var p = Process.GetProcessById(otherPid);
                        if (string.Equals(p.ProcessName, name, StringComparison.OrdinalIgnoreCase))
                        {
                            hWnd = otherWnd;
                            break;
                        }
                    }
                    catch { /* process exited */ }
                }
            }
            if (hWnd == IntPtr.Zero) return false;
            if (NativeMethods.IsIconic(hWnd)) NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
            NativeMethods.SetForegroundWindow(hWnd);
            return true;
        }

        public static void OpenFileLocation(string path)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }

        /// <returns>null on success, otherwise a message for the user.</returns>
        public static string? TryKill(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
                return null;
            }
            catch (ArgumentException) { return null; }            // already gone
            catch (InvalidOperationException) { return null; }     // already exiting
            catch (Win32Exception)
            {
                return "Windows didn't allow this. The app is probably running as administrator. " +
                       "Close GPU Lens and reopen it with \"Run as administrator\" to end it.";
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static ProcessPriorityClass? GetPriority(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.PriorityClass;
            }
            catch { return null; }
        }

        public static string? TrySetPriority(int pid, ProcessPriorityClass priority)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.PriorityClass = priority;
                return null;
            }
            catch (ArgumentException) { return "That app has already closed."; }
            catch (Win32Exception)
            {
                return "Windows didn't allow this. Run GPU Lens as administrator to change this app's priority.";
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Small icon for an .exe. Call on the UI thread.</summary>
        public static ImageSource? GetIcon(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var info = new NativeMethods.SHFILEINFO();
            NativeMethods.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON);
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch { return null; }
            finally { NativeMethods.DestroyIcon(info.hIcon); }
        }
    }
}
