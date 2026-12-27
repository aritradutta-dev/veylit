using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Veylit;

public partial class Island
{
    // Exercise the published WPF executable on Windows without using personal data.
    void RunSmokeTest()
    {
        try
        {
            clock.Stop();
            void Check(bool value, string message)
            {
                if (!value) throw new InvalidOperationException(message);
            }
            void Snapshot(string name)
            {
                UpdateLayout();
                var bitmap = new RenderTargetBitmap(536, 300, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(this);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(name + ".png");
                png.Save(file);
            }

            ++generation;
            hasMedia = false;
            Cover.ImageSource = null;
            notice = null;
            Collapse();
            Snapshot("Compact");
            Check(tray.Icon != null && tray.ContextMenuStrip != null, "Tray setup");
            _ = Native.FullScreen(handle);
            hasMedia = playing = true;
            string title = Track.Text;
            Track.Text = "Music playback";
            RenderCompact();
            Check(Wave.IsVisible && Wave.Children.Count == 5, "Playback animation");
            Snapshot("Music");
            Track.Text = title;
            hasMedia = playing = false;
            RenderCompact();
            foreach (RadioButton tab in Tabs.Children)
            {
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(expanded && card == (string)tab.Tag && ((FrameworkElement)FindName(card)).IsVisible, "Tab failed");
                if (card == "Note")
                {
                    Editor.Text = "Remember the milk";
                    SaveNote();
                    Check(File.ReadAllText(NotePath) == Editor.Text, "Note did not save");
                }
                if (card == "Clips")
                {
                    for (int i = 0; i < 23; i++) Remember("Sample " + i);
                    Remember("Sample 20");
                    Check(history.Count == 20 && history[0] == "Sample 20", "Clipboard bounds");
                }
                if (card == "Shelf")
                {
                    AddPaths(new[] { "report.pdf", "Report.pdf", "Photo.jpg" });
                    Check(shelf.Count == 2, "Duplicate shelf entry");
                }
                Snapshot(card);
            }
            Expand("FocusCard", true);
            var click = new RoutedEventArgs(Button.ClickEvent);
            Minutes.Text = "0";
            StartFocus(this, click);
            Check(!running, "Zero duration accepted");
            Minutes.Text = "15";
            StartFocus(this, click);
            StartFocus(this, click);
            Check(paused && !running, "Pause");
            AddMinutes(this, click);
            Check(duration.TotalMinutes == 20 && remaining.TotalMinutes > 19, "Extend");
            StartFocus(this, click);
            Check(running && !paused, "Resume");
            end = DateTime.UtcNow.AddSeconds(-1);
            UpdateFocus();
            Check(finished && !running, "Completion");
            ResetFocus(this, click);
            Check(!finished && Countdown.Text == "15:00", "Reset");
            Expand("Note", true);
            TogglePrivacy();
            Check(!Editor.IsVisible && Private.IsVisible, "Private content visible");
            Snapshot("Private");
            Collapse();
            Check(Summary.Text == "Private" && Compact.IsVisible, "Compact privacy");
            TogglePrivacy();
            floating = true;
            Shape();
            Snapshot("Floating");
            File.Delete(NotePath);
            Directory.Delete(folder);
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            File.WriteAllText("smoke-error.txt", ex.ToString());
            Application.Current.Shutdown(1);
        }
    }
}
