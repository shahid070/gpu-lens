using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GpuLens.Models;

namespace GpuLens.Core
{
    /// <summary>
    /// Gaming mode: chat apps, launchers and browsers run at lower priority while they're in the
    /// background, and (optionally) move to the power-saving GPU so a game gets the fast GPU to itself.
    /// Battery mode: the same apps always move to the power-saving GPU, run at lower priority in the
    /// background, and the watchdog becomes more sensitive.
    /// Normal mode puts every priority and GPU choice back the way it was.
    /// </summary>
    public sealed class ProfileManager
    {
        public static readonly HashSet<string> BackgroundApps = new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "msedgewebview2", "brave", "opera", "opera_gx", "firefox", "vivaldi", "arc",
            "discord", "spotify", "slack", "ms-teams", "teams", "whatsapp", "whatsapp.root", "telegram",
            "steamwebhelper", "epicgameslauncher", "epicwebhelper", "onedrive",
            "wallpaper32", "wallpaper64", "lively", "livelywpf",
        };

        readonly AppSettings _settings;
        readonly Dictionary<int, ProcessPriorityClass> _lowered = new();

        public ProfileManager(AppSettings settings) => _settings = settings;

        public ProfileKind Current => _settings.Profile;
        public int LoweredCount => _lowered.Count;

        /// <returns>A sentence telling the user what changed.</returns>
        public string Switch(ProfileKind kind, IEnumerable<ProcessRow> running, int hardwareGpuCount)
        {
            RestorePriorities();
            RestoreGpuPreferences();
            _settings.Profile = kind;

            int moved = 0;
            bool moveGpus = hardwareGpuCount >= 2 &&
                            (kind == ProfileKind.Battery || (kind == ProfileKind.Gaming && _settings.MoveAppsToPowerSavingGpu));
            if (moveGpus)
            {
                var paths = running
                    .Where(r => r.Path != null && !r.IsProtected && BackgroundApps.Contains(r.Name))
                    .Select(r => r.Path!)
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string path in paths)
                {
                    try
                    {
                        if (!_settings.SavedGpuPrefs.ContainsKey(path))
                            _settings.SavedGpuPrefs[path] = GpuPreference.Get(path);
                        GpuPreference.Set(path, 1);
                        moved++;
                    }
                    catch (Exception ex) { Log.Warn("profile gpu choice", ex); }
                }
            }
            _settings.Save();

            string gpuNote = hardwareGpuCount < 2
                ? " This PC has one GPU, so apps can't be moved to another GPU."
                : moved > 0
                    ? $" {moved} app(s) will use the power-saving GPU the next time they start."
                    : "";

            return kind switch
            {
                ProfileKind.Gaming =>
                    "Gaming mode is on. Chat apps, launchers and browsers run at lower priority while they're in the background, " +
                    "so your game gets more of the PC." + gpuNote,
                ProfileKind.Battery =>
                    "Battery mode is on. Background apps run at lower priority and alerts are more sensitive, " +
                    "so you'll hear about anything draining the GPU." + gpuNote,
                _ => "Normal mode. Every priority and GPU choice GPU Lens changed is back to how it was.",
            };
        }

        /// <summary>Call every tick. Lowers new background app processes; restores the one you switch to.</summary>
        public void Enforce(IReadOnlyCollection<ProcessRow> rows, string? foregroundName)
        {
            var alive = new HashSet<int>(rows.Select(r => r.Pid));
            foreach (int pid in _lowered.Keys.Where(p => !alive.Contains(p)).ToList())
                _lowered.Remove(pid);

            if (Current == ProfileKind.Normal)
            {
                if (_lowered.Count > 0) RestorePriorities();
                return;
            }

            foreach (ProcessRow row in rows)
            {
                if (row.IsProtected || !BackgroundApps.Contains(row.Name)) continue;

                bool inFront = foregroundName != null &&
                               string.Equals(row.Name, foregroundName, StringComparison.OrdinalIgnoreCase);
                if (inFront)
                {
                    if (_lowered.TryGetValue(row.Pid, out var original))
                    {
                        ProcessTools.TrySetPriority(row.Pid, original);
                        _lowered.Remove(row.Pid);
                    }
                    continue;
                }

                if (_lowered.ContainsKey(row.Pid)) continue;
                ProcessPriorityClass? current = ProcessTools.GetPriority(row.Pid);
                if (current is ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal or ProcessPriorityClass.High)
                {
                    if (ProcessTools.TrySetPriority(row.Pid, ProcessPriorityClass.BelowNormal) == null)
                        _lowered[row.Pid] = current.Value;
                }
            }
        }

        public void RestorePriorities()
        {
            foreach (var (pid, original) in _lowered)
                ProcessTools.TrySetPriority(pid, original);
            _lowered.Clear();
        }

        void RestoreGpuPreferences()
        {
            foreach (var (path, pref) in _settings.SavedGpuPrefs)
            {
                try { GpuPreference.Set(path, pref); } catch (Exception ex) { Log.Warn("profile restore", ex); }
            }
            _settings.SavedGpuPrefs.Clear();
        }
    }
}
