using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Veylit;

public partial class Island
{
    readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(450) };
    bool noteDirty;
    string NotePath => Path.Combine(folder, "note.txt");

    void SetupTools()
    {
        try
        {
            if (File.Exists(NotePath)) Editor.Text = File.ReadAllText(NotePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Editor.IsReadOnly = true;
            Editor.Text = "Could not read the saved note. Check access to " + NotePath;
        }
        save.Tick += (_, _) => SaveNote();
        Editor.TextChanged += (_, _) => {
            noteDirty = true;
            RefreshStatus();
            save.Stop();
            save.Start();
        };
        Minutes.TextChanged += (_, _) => UpdateFocus();
        UpdateFocus();
    }

    void SaveNote()
    {
        save.Stop();
        if (!noteDirty) return;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(NotePath + ".tmp", Editor.Text);
            File.Move(NotePath + ".tmp", NotePath, true);
            noteDirty = false;
            RefreshStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify("Unable to save the note");
        }
    }

    // Recalculate from the deadline so missed UI ticks and sleep don't extend a session.
    DateTime end;
    TimeSpan duration, remaining;
    bool running, paused, finished;

    void Preset(object sender, RoutedEventArgs e) => Minutes.Text = ((Button)sender).Content.ToString();

    void StartFocus(object sender, RoutedEventArgs e)
    {
        UpdateFocus();
        if (running)
        {
            paused = true;
            running = false;
        }
        else
        {
            if (!paused)
            {
                if (!int.TryParse(Minutes.Text, out int min) || min is < 1 or > 999)
                {
                    Notify("Enter 1–999 minutes");
                    return;
                }
                duration = remaining = TimeSpan.FromMinutes(min);
            }
            paused = finished = false;
            end = DateTime.UtcNow + remaining;
            running = true;
        }
        UpdateFocus();
    }

    void ResetFocus(object sender, RoutedEventArgs e)
    {
        paused = running = finished = false;
        UpdateFocus();
    }

    void AddMinutes(object sender, RoutedEventArgs e)
    {
        if (!running && !paused) return;
        duration += TimeSpan.FromMinutes(5);
        remaining += TimeSpan.FromMinutes(5);
        end = end.AddMinutes(5);
        UpdateFocus();
    }

    void UpdateFocus()
    {
        if (running)
        {
            remaining = end - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                remaining = TimeSpan.Zero;
                running = false;
                finished = true;
                if (!test) System.Media.SystemSounds.Asterisk.Play();
                Notify("Focus complete");
            }
        }
        bool active = running || paused;
        Presets.IsEnabled = !active;
        Extend.IsEnabled = active;
        Start.Content = running ? "Pause" : paused ? "Resume" : "Start focus";
        if (!active && !finished)
            remaining = TimeSpan.FromMinutes(int.TryParse(Minutes.Text, out int min) ? Math.Clamp(min, 0, 999) : 0);
        int secs = (int)Math.Ceiling(remaining.TotalSeconds);
        Countdown.Text = $"{secs / 60:00}:{secs % 60:00}";
        Progress.Value = active ? 1 - remaining / duration : finished ? 1 : 0;
    }

    readonly List<string> shelf = new();

    void OnDragOver(object sender, DragEventArgs e)
    {
        bool accept = !privacy && e.Data.GetDataPresent(DataFormats.FileDrop) &&
                      (e.AllowedEffects & DragDropEffects.Copy) != 0;
        e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (accept) Shell.Stroke = (Brush)FindResource("Mint");
    }

    void OnDragLeave(object sender, DragEventArgs e) => Shell.Stroke = null;

    void OnDrop(object sender, DragEventArgs e)
    {
        OnDragOver(sender, e);
        Shell.Stroke = null;
        if (e.Effects == DragDropEffects.Copy && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddPaths(paths);
            Expand("Shelf", true);
        }
    }

    void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true };
        modal = true;
        try { if (picker.ShowDialog(this) == true) AddPaths(picker.FileNames); }
        finally { modal = false; }
    }

    void AddPaths(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (shelf.Count >= 100) { Notify("Shelf holds up to 100 items"); break; }
            if (!shelf.Contains(path, StringComparer.OrdinalIgnoreCase)) shelf.Add(path);
        }
        ShowFiles();
        RefreshStatus();
    }

    void ClearShelf(object sender, RoutedEventArgs e)
    {
        shelf.Clear();
        ShowFiles();
        RefreshStatus();
    }

    void ShowFiles()
    {
        Files.Children.Clear();
        foreach (string path in shelf)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var remove = new Button { Content = "×", ToolTip = "Remove from shelf" };
            DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) => { shelf.Remove(path); ShowFiles(); RefreshStatus(); };
            row.Children.Add(remove);
            var item = new Button {
                Content = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 358 },
                ToolTip = path + "\nClick to show in Explorer, drag to copy"
            };
            Point start = default;
            item.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(item);
            item.PreviewMouseMove += (_, e) => {
                if (!item.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
                    (e.GetPosition(item) - start).Length < SystemParameters.MinimumHorizontalDragDistance) return;
                item.ReleaseMouseCapture();
                DragDrop.DoDragDrop(item, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy);
            };
            item.Click += (_, _) => {
                if (!File.Exists(path) && !Directory.Exists(path)) { Notify("Item no longer available"); return; }
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            };
            row.Children.Add(item);
            Files.Children.Add(row);
        }
    }

    bool capturing;
    readonly List<string> history = new();

    void ToggleCapture(object sender, RoutedEventArgs e)
    {
        if (capturing)
        {
            Native.RemoveClipboardFormatListener(handle);
            ClearClips(sender, e);
            capturing = false;
        }
        else capturing = Native.AddClipboardFormatListener(handle);
        Capture.Content = capturing ? "Disable" : "Enable";
        RefreshStatus();
    }

    void ReadClipboard()
    {
        if (!capturing || privacy) return;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data == null || data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
                data.GetDataPresent("CanIncludeInClipboardHistory") || data.GetDataPresent("Clipboard Viewer Ignore")) return;
            if (data.GetData(DataFormats.UnicodeText) is string value) Remember(value);
        }
        catch (System.Runtime.InteropServices.COMException) { /* Clipboard is busy. */ }
    }

    void Remember(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 16384) return;
        history.Remove(value);
        history.Insert(0, value);
        if (history.Count > 20) history.RemoveAt(20);
        Copies.Children.Clear();
        foreach (string copy in history)
        {
            var item = new Button {
                Margin = new Thickness(0, 0, 0, 4),
                Content = new TextBlock {
                    Text = copy.ReplaceLineEndings(" "), MaxWidth = 390, TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            item.Click += (_, _) => {
                try { Clipboard.SetText(copy); Collapse(); }
                catch (System.Runtime.InteropServices.COMException) { Notify("Clipboard busy"); }
            };
            Copies.Children.Add(item);
        }
    }

    void ClearClips(object sender, RoutedEventArgs e)
    {
        history.Clear();
        Copies.Children.Clear();
    }
}
