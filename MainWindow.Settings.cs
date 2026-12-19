using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using GpuLens.Core;
using GpuLens.Models;

namespace GpuLens
{
    public partial class MainWindow
    {
        void OnProfileChecked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            ProfileKind kind = ReferenceEquals(sender, ProfileGaming) || ReferenceEquals(sender, ModeCardGaming) ? ProfileKind.Gaming
                             : ReferenceEquals(sender, ProfileBattery) || ReferenceEquals(sender, ModeCardBattery) ? ProfileKind.Battery
                             : ProfileKind.Normal;
            SwitchProfile(kind);
        }

        void SwitchProfile(ProfileKind kind)
        {
            if (kind == _profiles.Current)
            {
                SyncProfileUi();
                return;
            }
            string message = _profiles.Switch(kind, _rows.ToList(), _hardwareAdapterCount);
            SyncProfileUi();
            ShowNotice(message);
            if (!IsVisible) _tray.ShowAlert("GPU Lens", message, warning: false);
        }

        void SyncProfileUi()
        {
            bool wasLoading = _loading;
            _loading = true;
            ProfileNormal.IsChecked = _profiles.Current == ProfileKind.Normal;
            ProfileGaming.IsChecked = _profiles.Current == ProfileKind.Gaming;
            ProfileBattery.IsChecked = _profiles.Current == ProfileKind.Battery;
            ModeCardNormal.IsChecked = _profiles.Current == ProfileKind.Normal;
            ModeCardGaming.IsChecked = _profiles.Current == ProfileKind.Gaming;
            ModeCardBattery.IsChecked = _profiles.Current == ProfileKind.Battery;
            _loading = wasLoading;
            _tray.SetProfile(_profiles.Current);
        }


        void LoadSettingsIntoUi()
        {
            AlertsCheck.IsChecked = _settings.AlertsEnabled;
            Alert15.IsChecked = _settings.AlertAfterSeconds <= 15;
            Alert30.IsChecked = _settings.AlertAfterSeconds is > 15 and <= 30;
            Alert60.IsChecked = _settings.AlertAfterSeconds is > 30 and <= 60;
            Alert120.IsChecked = _settings.AlertAfterSeconds > 60;
            CloseToTrayCheck.IsChecked = _settings.CloseToTray;
            StartupCheck.IsChecked = StartupRegistration.IsEnabled();
            MoveAppsCheck.IsChecked = _settings.MoveAppsToPowerSavingGpu;
            HistoryCheck.IsChecked = _settings.RecordHistory;
            Keep7.IsChecked = _settings.KeepHistoryDays <= 7;
            Keep30.IsChecked = _settings.KeepHistoryDays is > 7 and <= 30;
            Keep90.IsChecked = _settings.KeepHistoryDays > 30;
        }

        void OnSettingChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _settings.AlertsEnabled = AlertsCheck.IsChecked == true;
            _settings.AlertAfterSeconds = Alert15.IsChecked == true ? 15 : Alert60.IsChecked == true ? 60 : Alert120.IsChecked == true ? 120 : 30;
            _settings.CloseToTray = CloseToTrayCheck.IsChecked == true;
            _settings.MoveAppsToPowerSavingGpu = MoveAppsCheck.IsChecked == true;
            _settings.RecordHistory = HistoryCheck.IsChecked == true;
            int keep = Keep7.IsChecked == true ? 7 : Keep90.IsChecked == true ? 90 : 30;
            bool shorter = keep < _settings.KeepHistoryDays;
            _settings.KeepHistoryDays = keep;
            _settings.Save();
            if (shorter) HistoryStore.Prune(keep);
        }

        void OnTestAlert(object sender, RoutedEventArgs e)
        {
            _tray.ShowAlert("Test: GPU Lens watchdog",
                "This is what an alert looks like. If you can see it, background GPU alerts will reach you.", warning: true);
            LogAlert("Test alert");
        }

        static void LogAlert(string text) => Log.Write("alerts.log", text);

        void OnStartupChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool want = StartupCheck.IsChecked == true;
            try
            {
                StartupRegistration.Set(want);
            }
            catch (Exception ex)
            {
                Info("Couldn't change the startup setting: " + ex.Message);
                _loading = true;
                StartupCheck.IsChecked = !want;
                _loading = false;
            }
        }

        void OnOpenHistoryFolder(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(HistoryStore.Folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{HistoryStore.Folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Info("Couldn't open the folder: " + ex.Message);
            }
        }

        void OnDeleteHistory(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(this, "Delete all saved GPU history? This can't be undone.", "Delete history",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
            try
            {
                HistoryStore.DeleteAll();
                Info("History deleted.");
            }
            catch (Exception ex)
            {
                Info("Couldn't delete everything: " + ex.Message);
            }
        }
    }
}
