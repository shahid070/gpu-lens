using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GpuLens.Core;
using GpuLens.Models;

namespace GpuLens
{
    /// <summary>Live tab: the app list, its filter, and the details panel for the selected app.</summary>
    public partial class MainWindow
    {
        ProcessRow? _detailsRow;

        // ---------- List ----------

        bool FilterRow(object o)
        {
            if (o is not ProcessRow r) return false;
            if (ShowIdleBox.IsChecked != true && r.Gpu < IdleThreshold && r.BackgroundBusySeconds == 0) return false;

            string q = SearchBox.Text.Trim();
            if (q.Length == 0) return true;
            return r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Pid.ToString().Contains(q)
                || r.AdapterName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.What.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshList();

        void OnFilterChanged(object sender, RoutedEventArgs e) => RefreshList();

        void RefreshList()
        {
            if (_loading) return;
            _view.Refresh();
            UpdateEmptyState();
        }

        void UpdateEmptyState()
        {
            bool empty = _view.IsEmpty;
            EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (!empty) return;
            if (SearchBox.Text.Trim().Length > 0)
            {
                EmptyTitle.Text = "No apps match your search";
                EmptyHint.Text = "Try part of the app's name, its process ID or the GPU's name.";
            }
            else if (ShowIdleBox.IsChecked == true)
            {
                EmptyTitle.Text = "No app has a GPU open";
                EmptyHint.Text = "Apps appear here as soon as they start using a GPU.";
            }
            else
            {
                EmptyTitle.Text = "Nothing is using your GPUs right now";
                EmptyHint.Text = "Turn on Show idle apps to see everything that has a GPU open.";
            }
        }

        // Rows re-sort every second by GPU use. Hold them still while the pointer is over the
        // list, so the row you're aiming at doesn't move away.
        void OnListMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_live != null) _live.IsLiveSorting = false;
        }

        void OnListMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_live != null) _live.IsLiveSorting = true;
        }

        void OnPauseClick(object sender, RoutedEventArgs e)
        {
            _paused = !_paused;
            PauseButton.Content = _paused ? "Resume" : "Pause";
            if (_paused) StatusText.Text = "Paused. Numbers, alerts and history are frozen.";
        }

        void OnTabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || !ReferenceEquals(e.OriginalSource, Tabs)) return;
            if (HistoryTab.IsSelected) LoadReport();
        }

        // ---------- Details panel ----------

        void OnRowSelected(object sender, SelectionChangedEventArgs e)
        {
            if (ProcessGrid.SelectedItem is ProcessRow row) ShowDetails(row);
        }

        void ShowDetails(ProcessRow row)
        {
            bool wasOpen = DetailsPanel.Visibility == Visibility.Visible;
            _detailsRow = row;
            DetailsPanel.DataContext = row;
            RefreshDetailsControls(row);
            if (!wasOpen) SlideIn(DetailsPanel, DetailsShift, System.Windows.Media.TranslateTransform.XProperty, 24);
        }

        void CloseDetails()
        {
            _detailsRow = null;
            DetailsPanel.Visibility = Visibility.Collapsed;
            DetailsPanel.DataContext = null;
            ProcessGrid.SelectedItem = null;
        }

        void OnDetailsClose(object sender, RoutedEventArgs e) => CloseDetails();

        void RefreshDetailsControls(ProcessRow row)
        {
            ProtectedNote.Visibility = row.IsProtected ? Visibility.Visible : Visibility.Collapsed;
            ActionsPanel.Visibility = row.IsProtected ? Visibility.Collapsed : Visibility.Visible;
            if (row.IsProtected) return;

            bool running = !row.IsGone;
            bool hasPath = row.Path != null;
            GoToWindowButton.IsEnabled = running;
            OpenFolderButton.IsEnabled = hasPath;
            EndButton.IsEnabled = running;

            int pref = hasPath ? GpuPreference.Get(row.Path!) : 0;
            RunOnAuto.IsChecked = pref == 0;
            RunOnSaving.IsChecked = pref == 1;
            RunOnFast.IsChecked = pref == 2;
            RunOnGroup.IsEnabled = hasPath && _hardwareAdapterCount >= 2;
            RunOnNote.Text = _hardwareAdapterCount < 2 ? "This PC has one GPU, so there's nothing to switch to."
                           : !hasPath ? "Windows doesn't show where this app lives, so it can't be switched."
                           : "Takes effect the next time the app starts.";

            ProcessPriorityClass? priority = running ? ProcessTools.GetPriority(row.Pid) : null;
            PriorityNormal.IsChecked = priority == ProcessPriorityClass.Normal;
            PriorityBelow.IsChecked = priority == ProcessPriorityClass.BelowNormal;
            PriorityLow.IsChecked = priority == ProcessPriorityClass.Idle;
            PriorityNormal.IsEnabled = PriorityBelow.IsEnabled = PriorityLow.IsEnabled = priority != null;
        }

        void OnGoToWindow(object sender, RoutedEventArgs e)
        {
            if (_detailsRow is not { } row) return;
            if (!ProcessTools.FocusApp(row.Pid, row.Name))
                Info($"{row.Name} has no window to switch to. It's running in the background.");
        }

        void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            if (_detailsRow?.Path is not { } path) return;
            try { ProcessTools.OpenFileLocation(path); }
            catch (Exception ex) { Info("Couldn't open the folder: " + ex.Message); }
        }

        void OnRunOnClick(object sender, RoutedEventArgs e)
        {
            if (_detailsRow is not { Path: { } path } row) return;
            (int value, string label) = ReferenceEquals(sender, RunOnSaving) ? (1, "power-saving GPU")
                                      : ReferenceEquals(sender, RunOnFast) ? (2, "fastest GPU")
                                      : (0, "GPU Windows picks");
            try
            {
                GpuPreference.Set(path, value);
                ShowNotice($"Saved. {row.Name} will use the {label} the next time it starts.");
            }
            catch (Exception ex)
            {
                Info("Couldn't save the setting: " + ex.Message);
                RefreshDetailsControls(row);
            }
        }

        void OnPriorityClick(object sender, RoutedEventArgs e)
        {
            if (_detailsRow is not { } row) return;
            ProcessPriorityClass priority = ReferenceEquals(sender, PriorityBelow) ? ProcessPriorityClass.BelowNormal
                                          : ReferenceEquals(sender, PriorityLow) ? ProcessPriorityClass.Idle
                                          : ProcessPriorityClass.Normal;
            string? error = ProcessTools.TrySetPriority(row.Pid, priority);
            if (error != null) Info(error);
            RefreshDetailsControls(row);
        }

        void OnEndClick(object sender, RoutedEventArgs e)
        {
            if (_detailsRow is not { } row || row.IsGone) return;
            if (row.IsProtected)
            {
                Info($"{row.Name} is part of Windows. Ending it could crash or freeze your PC, so GPU Lens won't do it.");
                return;
            }

            string browserNote = row.IsBrowser ? "\n\nThis is a browser process. Ending it may reload tabs or close the browser." : "";
            var answer = MessageBox.Show(this,
                $"End {row.Name} (PID {row.Pid})?\n\nAny unsaved work in this app will be lost.{browserNote}",
                "End process", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            string? error = ProcessTools.TryKill(row.Pid);
            if (error != null) Info(error);
        }
    }
}
