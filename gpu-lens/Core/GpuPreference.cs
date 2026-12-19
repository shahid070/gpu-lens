using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace GpuLens.Core
{
    /// <summary>
    /// The per-app GPU choice from Windows Settings > System > Display > Graphics.
    /// Stored per .exe path. 0 = let Windows decide, 1 = power saving, 2 = high performance.
    /// The app has to be restarted for a change to apply.
    /// </summary>
    public static class GpuPreference
    {
        const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string Name = "GpuPreference";

        public static int Get(string exePath)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
                if (key?.GetValue(exePath) is not string value) return 0;
                foreach (string part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = part.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Trim().Equals(Name, StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(kv[1].Trim(), out int v))
                        return v;
                }
            }
            catch { /* treat as default */ }
            return 0;
        }

        public static void Set(string exePath, int preference)
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            var parts = new List<string>();
            if (key.GetValue(exePath) is string existing)
            {
                // Keep any other per-app DirectX settings Windows stored in the same value.
                parts.AddRange(existing.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Where(p => !p.Trim().StartsWith(Name + "=", StringComparison.OrdinalIgnoreCase)));
            }
            parts.Insert(0, $"{Name}={preference}");
            key.SetValue(exePath, string.Join(";", parts) + ";", RegistryValueKind.String);
        }
    }
}
