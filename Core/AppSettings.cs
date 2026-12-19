using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace GpuLens.Core
{
    public enum ProfileKind { Normal = 0, Gaming = 1, Battery = 2 }

    /// <summary>User settings, saved as JSON in %LocalAppData%\GpuLens\settings.json.</summary>
    public sealed class AppSettings
    {
        public bool CloseToTray { get; set; } = true;
        public bool AlertsEnabled { get; set; } = true;
        public int AlertAfterSeconds { get; set; } = 30;
        public bool RecordHistory { get; set; } = true;
        public int KeepHistoryDays { get; set; } = 30;
        public ProfileKind Profile { get; set; } = ProfileKind.Normal;
        public bool MoveAppsToPowerSavingGpu { get; set; } = true;
        public bool ShownTrayHint { get; set; }

        /// <summary>GPU choices we changed for a profile, keyed by .exe path, so Normal mode can put them back.</summary>
        public Dictionary<string, int> SavedGpuPrefs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GpuLens");

        static string FilePath => Path.Combine(Folder, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null)
                    {
                        s.SavedGpuPrefs = new Dictionary<string, int>(s.SavedGpuPrefs ?? new(), StringComparer.OrdinalIgnoreCase);
                        return s;
                    }
                }
            }
            catch (Exception ex) { Log.Warn("settings load", ex); }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Warn("settings save", ex); }
        }
    }

    /// <summary>"Start with Windows" through the current user's Run key (no admin needed).</summary>
    public static class StartupRegistration
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "GpuLens";

        public static bool IsEnabled()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string;
            }
            catch { return false; }
        }

        public static void Set(bool enabled)
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find GPU Lens's .exe path.");
                key.SetValue(ValueName, $"\"{exe}\" --tray", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
    }
}
