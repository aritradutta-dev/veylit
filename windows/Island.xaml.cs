using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Veylit;

public partial class Island : Window
{
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(220) };
    readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(380) };
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly bool test;
    readonly string folder;
    bool expanded, pinned, privacy, floating, hoverEnabled = true, modal;
    string card = "Player";
    string? notice;
    DateTime noticeUntil;
    readonly Forms.NotifyIcon tray = new();
    readonly Dictionary<int, Action> shortcuts = new();
    nint handle;

    [STAThread]
    public static int Main(string[] args)
    {
        bool test = args.Contains("--smoke-test");
        using var instance = new System.Threading.Mutex(true, @"Local\Veylit.Windows" + (test ? ".Test" : ""), out bool first);
        if (!first) return 0;
        var app = new Application();
        var island = new Island(test);
        return app.Run(island);
    }

    public Island(bool testing)
    {
        test = testing;
        folder = test ? Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())
                      : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veylit");
        InitializeComponent();
        Center();
        Surface.SizeChanged += (_, _) => Shape();
        foreach (RadioButton tab in Tabs.Children)
            tab.Click += (_, _) => Expand((string)tab.Tag, true);
        hover.Tick += (_, _) => {
            hover.Stop();
            if (Surface.IsMouseOver && !expanded) Expand(DefaultCard(), false);
        };
        leave.Tick += (_, _) => {
            leave.Stop();
            if (!pinned && !Surface.IsMouseOver) Collapse();
        };
        Deactivated += (_, _) => { if (expanded && pinned && !modal) Collapse(); };
        SourceInitialized += (_, _) => {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(Messages);
            SetupTray();
        };
        Loaded += (_, _) => {
            SetupTools();
            SetupMedia();
            Refresh();
            clock.Tick += (_, _) => Refresh();
            clock.Start();
            if (test) Dispatcher.InvokeAsync(RunSmokeTest, DispatcherPriority.ApplicationIdle);
        };
        Closed += (_, _) => {
            foreach (int id in shortcuts.Keys) Native.UnregisterHotKey(handle, id);
            Native.RemoveClipboardFormatListener(handle);
            tray.Visible = false;
            tray.Dispose();
            SaveNote();
            StopMedia();
        };
    }

    void Center()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = floating ? 10 : 0;
    }

    void Shape()
    {
        double w = Surface.ActualWidth, h = Surface.ActualHeight;
        if (w < 10 || h < 10) return;
        if (floating)
        {
            double radius = Math.Min(h / 2, 26);
            Shell.Data = new RectangleGeometry(new Rect(1, 1, w - 2, h - 2), radius, radius);
            return;
        }
        // The small concave shoulders blend the notch into the screen edge.
        double r = Math.Min((h - 9) / 1.5, 28);
        Shell.Data = Geometry.Parse(FormattableString.Invariant(
            $"M0,0 Q9,0 9,9 L9,{h-r-1} Q9,{h-1} {9+r},{h-1} H{w-9-r} Q{w-9},{h-1} {w-9},{h-r-1} V9 Q{w-9},0 {w},0 Z"));
    }

    void ResizeIsland(double width, double height)
    {
        void Resize(DependencyProperty property, double target)
        {
            if ((double)Surface.GetValue(property) == target && !Surface.HasAnimatedProperties) return;
            var from = (double)Surface.GetValue(property);
            Surface.SetValue(property, target);
            Surface.BeginAnimation(property, test || !SystemParameters.ClientAreaAnimation ? null :
                new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(245)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }
        Resize(WidthProperty, width);
        Resize(HeightProperty, height);
    }

    string DefaultCard() => running || paused || finished ? "FocusCard" :
        !hasMedia && shelf.Count > 0 ? "Shelf" : "Player";

    void Expand(string name, bool pin)
    {
        hover.Stop();
        leave.Stop();
        Surface.Visibility = Visibility.Visible;
        if (!expanded)
        {
            ResizeIsland(524, 246);
            if (!test && SystemParameters.ClientAreaAnimation)
                Expanded.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(235)));
        }
        expanded = true;
        pinned = pin;
        card = name;
        Compact.Visibility = Visibility.Collapsed;
        Expanded.Visibility = Visibility.Visible;
        Tabs.IsEnabled = !privacy;
        foreach (RadioButton tab in Tabs.Children)
            tab.IsChecked = !privacy && (string)tab.Tag == name;
        foreach (FrameworkElement item in Cards.Children)
            item.Visibility = item.Name == (privacy ? "Private" : name) ? Visibility.Visible : Visibility.Collapsed;
        if (pin && !test) Activate();
        if (pin && name == "Note" && !privacy) Editor.Focus();
        if (name == "Shelf") ShowFiles();
        RefreshStatus();
    }

    void Collapse()
    {
        hover.Stop();
        leave.Stop();
        SaveNote();
        expanded = pinned = false;
        Expanded.Visibility = Visibility.Collapsed;
        Expanded.BeginAnimation(OpacityProperty, null);
        Compact.Visibility = Visibility.Visible;
        compactWidth = 0;
        RenderCompact();
    }

    void OnEnter(object sender, MouseEventArgs e)
    {
        leave.Stop();
        if (!expanded && hoverEnabled) hover.Start();
    }

    void OnLeave(object sender, MouseEventArgs e)
    {
        hover.Stop();
        if (expanded && !pinned) leave.Start();
    }

    void OnPress(object sender, MouseButtonEventArgs e)
    {
        if (!expanded) { Expand(DefaultCard(), true); e.Handled = true; }
        else if (!pinned) { pinned = true; Activate(); RefreshStatus(); }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Collapse();
    }

    void CollapseClick(object sender, RoutedEventArgs e) => Collapse();
    void PrivacyClick(object sender, RoutedEventArgs e) => TogglePrivacy();
    void TogglePrivacy()
    {
        privacy = !privacy;
        notice = null;
        if (expanded) Expand(card, true);
        RenderCompact();
    }

    void Notify(string message)
    {
        notice = message;
        noticeUntil = DateTime.UtcNow.AddSeconds(3);
        RefreshStatus();
        RenderCompact();
    }

    void RefreshStatus()
    {
        Status.Text = privacy ? "Veylit  /  Private" : notice ?? (card switch {
            "Note" => noteDirty ? "Saving…" : "Quick note  /  Saved on this PC",
            "Shelf" => $"{shelf.Count} on shelf  /  Originals stay in place",
            "Clips" => capturing ? "Capture on  /  Click a copy to reuse it" : "Capture off  /  Enable for this session",
            "FocusCard" => running ? "Focus in progress" : paused ? "Focus paused" : "Choose a duration in minutes",
            _ => pinned ? "Veylit  /  Esc to collapse" : "Veylit  /  Click to keep open"
        });
    }

    int compactWidth;
    void RenderCompact()
    {
        if (expanded) return;
        bool music = false;
        int width = 210;
        if (privacy) (Badge.Text, Summary.Text, Detail.Text) = ("\uED1A", "Private", "");
        else if (notice != null)
        {
            width = 310;
            (Badge.Text, Summary.Text, Detail.Text) = ("\uE73E", notice, "");
        }
        else if (running || paused || finished)
            (Badge.Text, Summary.Text, Detail.Text) = ("\uE916", finished ? "Done" : Countdown.Text, paused ? "II" : "Focus");
        else if (hasMedia)
        {
            music = true;
            width = 294;
            (Badge.Text, Summary.Text, Detail.Text) = (Cover.ImageSource == null ? "\uE8D6" : "", Track.Text, playing ? "" : "II");
        }
        else if (shelf.Count > 0)
            (Badge.Text, Summary.Text, Detail.Text) = ("\uE8B7", "Shelf", shelf.Count.ToString());
        else (Badge.Text, Summary.Text, Detail.Text) = ("\uE823", DateTime.Now.ToString("t"), battery);
        MiniCover.Source = music ? Cover.ImageSource : null;
        ShowWave(music && playing);
        Summary.TextAlignment = music ? TextAlignment.Left : TextAlignment.Center;
        if (width != compactWidth) { compactWidth = width; ResizeIsland(width, 34); }
    }

    string battery = "";
    Forms.PowerLineStatus? lastPower;
    void Refresh()
    {
        if (!expanded && !test)
            Surface.Visibility = Native.FullScreen(handle) ? Visibility.Hidden : Visibility.Visible;
        if (notice != null && DateTime.UtcNow >= noticeUntil) notice = null;
        var power = Forms.SystemInformation.PowerStatus;
        bool hasBattery = power.BatteryChargeStatus != Forms.BatteryChargeStatus.Unknown &&
                          !power.BatteryChargeStatus.HasFlag(Forms.BatteryChargeStatus.NoSystemBattery) &&
                          power.BatteryLifePercent is >= 0 and <= 1;
        battery = hasBattery ? $"{Math.Round(power.BatteryLifePercent * 100)}%" : "";
        bool charging = power.PowerLineStatus == Forms.PowerLineStatus.Online;
        Power.Text = hasBattery ? (charging ? "Plugged in   " : "") + battery : DateTime.Now.ToString("ddd, MMM d");
        if (hasBattery && lastPower != null && lastPower != power.PowerLineStatus)
            Notify((charging ? "Plugged in   " : "On battery   ") + battery);
        lastPower = power.PowerLineStatus;
        UpdateFocus();
        RefreshMedia();
        RefreshStatus();
        RenderCompact();
    }

    void Toggle() { if (expanded && pinned) Collapse(); else Expand(DefaultCard(), true); }

    void SetupTray()
    {
        var menu = new Forms.ContextMenuStrip();
        void Entry(string label, Action action, int key)
        {
            var item = menu.Items.Add(label, null, (_, _) => action());
            int id = shortcuts.Count + 1;
            if (test) return;
            if (Native.RegisterHotKey(handle, id, 0x4003, key)) shortcuts.Add(id, action);
            else item.Text += " (shortcut busy)";
        }
        Entry("Open island   Ctrl+Alt+Space", Toggle, 32);
        Entry("Quick note   Ctrl+Alt+N", () => Expand("Note", true), 'N');
        Entry("Clipboard   Ctrl+Alt+V", () => Expand("Clips", true), 'V');
        Entry("Privacy   Ctrl+Alt+P", TogglePrivacy, 'P');
        menu.Items.Add(new Forms.ToolStripSeparator());
        var floatItem = new Forms.ToolStripMenuItem("Floating capsule") { CheckOnClick = true };
        floatItem.CheckedChanged += (_, _) => { floating = floatItem.Checked; Center(); Shape(); };
        menu.Items.Add(floatItem);
        var hoverItem = new Forms.ToolStripMenuItem("Open on hover") { CheckOnClick = true, Checked = true };
        hoverItem.CheckedChanged += (_, _) => hoverEnabled = hoverItem.Checked;
        menu.Items.Add(hoverItem);
        menu.Items.Add("Quit Veylit", null, (_, _) => Close());
        tray.ContextMenuStrip = menu;
        try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!); }
        catch (ArgumentException) { /* Use the standard application icon. */ }
        tray.Icon ??= System.Drawing.SystemIcons.Application;
        tray.Text = "Veylit";
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Toggle(); };
        tray.Visible = !test;
    }

    nint Messages(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case 0x0312 when shortcuts.TryGetValue((int)wParam, out var action):
                action(); handled = true; break;
            case 0x031D: ReadClipboard(); break;
            case 0x007E: // WM_DISPLAYCHANGE
            case 0x02E0: // WM_DPICHANGED
                Dispatcher.InvokeAsync(Center); break;
        }
        return 0;
    }
}

static class Native
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(nint hwnd, out Rect bounds);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetClassName(nint hwnd, System.Text.StringBuilder name, int count);

    public static bool FullScreen(nint island)
    {
        nint window = GetForegroundWindow();
        if (window == 0 || window == island || !GetWindowRect(window, out var rect)) return false;
        var display = Forms.Screen.PrimaryScreen;
        if (display == null || rect.Left != 0 || rect.Top != 0 ||
            rect.Right != display.Bounds.Width || rect.Bottom != display.Bounds.Height) return false;
        var name = new System.Text.StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString() is not ("WorkerW" or "Progman" or "Shell_TrayWnd");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool RegisterHotKey(nint window, int id, int modifiers, int key);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(nint window, int id);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool AddClipboardFormatListener(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool RemoveClipboardFormatListener(nint window);
}
