using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Windows.Media.Control;
using NAudio.CoreAudioApi;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace Veylit;

public partial class Island
{
    Manager? manager;
    Session? session;
    MMDeviceEnumerator? devices;
    MMDevice? output;
    bool hasMedia, playing, readingVolume;
    int generation;
    int? lastVolume;

    void ShowWave(bool show)
    {
        if (show == (Wave.Visibility == Visibility.Visible)) return;
        Wave.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            foreach (Border bar in Wave.Children) bar.BeginAnimation(HeightProperty, null);
            Wave.Children.Clear();
            return;
        }
        foreach (int height in new[] { 8, 14, 18, 11, 7 })
        {
            var bar = new Border {
                Width = 3, Height = height, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1), CornerRadius = new CornerRadius(2),
                Background = (Brush)FindResource("Mint")
            };
            Wave.Children.Add(bar);
            if (SystemParameters.ClientAreaAnimation)
                bar.BeginAnimation(HeightProperty, new DoubleAnimation(4, height, TimeSpan.FromMilliseconds(105 + height * 10)) {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
                });
        }
    }

    async void SetupMedia()
    {
        Volume.ValueChanged += (_, _) => {
            if (readingVolume || output == null) return;
            try
            {
                var endpoint = output.AudioEndpointVolume;
                endpoint.MasterVolumeLevelScalar = (float)(Volume.Value / 100);
                if (endpoint.Mute) endpoint.Mute = false;
                Level.Text = $"{Volume.Value:0}%";
            }
            catch (Exception) { DisconnectAudio(); }
        };
        try
        {
            manager = await Manager.RequestAsync();
            manager.CurrentSessionChanged += SessionChanged;
            Connect();
        }
        catch (Exception) { Artist.Text = "Windows media sessions are unavailable."; }
    }

    void SessionChanged(Manager sender, CurrentSessionChangedEventArgs e) => Dispatcher.InvokeAsync(Connect);
    void MetadataChanged(Session sender, MediaPropertiesChangedEventArgs e) => Dispatcher.InvokeAsync(ReadTrack);

    void Connect()
    {
        try
        {
            if (session != null) session.MediaPropertiesChanged -= MetadataChanged;
            session = manager?.GetCurrentSession();
            if (session != null) session.MediaPropertiesChanged += MetadataChanged;
        }
        catch (Exception) { session = null; }
        ReadTrack();
    }

    async void ReadTrack()
    {
        int request = ++generation;
        Session? current = session;
        try
        {
            var info = current == null ? null : await current.TryGetMediaPropertiesAsync();
            if (generation != request) return;
            string previous = Track.Text;
            hasMedia = !string.IsNullOrWhiteSpace(info?.Title);
            Track.Text = hasMedia ? info!.Title.ReplaceLineEndings(" ") : "Nothing playing";
            Artist.Text = hasMedia ? (string.IsNullOrEmpty(info!.Artist) ? info.AlbumTitle : info.Artist).ReplaceLineEndings(" ")
                                   : "Start music or video in a Windows media app.";
            Cover.ImageSource = null;
            if (hasMedia && previous != Track.Text && !privacy && !running && !paused) Notify(Track.Text);
            if (info?.Thumbnail == null) return;
            using var stream = await info.Thumbnail.OpenReadAsync();
            if (generation != request || stream.Size is 0 or > 10000000) return;
            using var input = stream.AsStreamForRead();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 160;
            image.StreamSource = input;
            image.EndInit();
            image.Freeze();
            Cover.ImageSource = image;
        }
        catch (Exception) { /* Some players omit thumbnails or close during a read. */ }
    }

    void RefreshMedia()
    {
        try
        {
            playing = session?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            Play.Content = playing ? "\uE769" : "\uE768";
            var time = expanded && card == "Player" ? session?.GetTimelineProperties() : null;
            if (time != null && time.EndTime > time.StartTime)
            {
                var elapsed = playing ? DateTimeOffset.UtcNow - time.LastUpdatedTime : TimeSpan.Zero;
                Timeline.Value = Math.Clamp((time.Position + elapsed - time.StartTime) / (time.EndTime - time.StartTime), 0, 1);
            }
            else Timeline.Value = 0;
        }
        catch (Exception) { Connect(); }
        ReadVolume();
    }

    async void Transport(object sender, RoutedEventArgs e)
    {
        var current = session;
        if (current == null) { Notify("Start playback in a media app"); return; }
        try
        {
            bool ok = (string)((Button)sender).Tag switch {
                "Previous" => await current.TrySkipPreviousAsync(),
                "Next" => await current.TrySkipNextAsync(),
                _ => await current.TryTogglePlayPauseAsync()
            };
            if (!ok) Notify("Unavailable in this player");
            RefreshMedia();
        }
        catch (Exception) { Notify("Media app unavailable"); Connect(); }
    }

    void ReadVolume()
    {
        readingVolume = true;
        try
        {
            devices ??= new MMDeviceEnumerator();
            var active = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (output == null || active.ID != output.ID)
            {
                output?.Dispose();
                output = active;
                lastVolume = null;
            }
            else active.Dispose();
            var endpoint = output.AudioEndpointVolume;
            int level = (int)Math.Round(endpoint.MasterVolumeLevelScalar * 100);
            int current = endpoint.Mute ? -1 : level;
            Volume.IsEnabled = Mute.IsEnabled = true;
            if (!Volume.IsMouseCaptureWithin) Volume.Value = level;
            Level.Text = $"{level}%";
            Mute.Content = endpoint.Mute ? "\uE74F" : "\uE767";
            if (lastVolume != null && lastVolume != current && !expanded)
                Notify(endpoint.Mute ? "Muted" : $"Volume   {level}%");
            lastVolume = current;
        }
        catch (Exception) { DisconnectAudio(); }
        finally { readingVolume = false; }
    }

    void ToggleMute(object sender, RoutedEventArgs e)
    {
        try
        {
            if (output == null) return;
            var endpoint = output.AudioEndpointVolume;
            endpoint.Mute = !endpoint.Mute;
            ReadVolume();
        }
        catch (Exception) { DisconnectAudio(); }
    }

    void DisconnectAudio()
    {
        output?.Dispose();
        output = null;
        Volume.IsEnabled = Mute.IsEnabled = false;
        Level.Text = "—";
    }

    void StopMedia()
    {
        if (manager != null) manager.CurrentSessionChanged -= SessionChanged;
        if (session != null) session.MediaPropertiesChanged -= MetadataChanged;
        output?.Dispose();
        devices?.Dispose();
    }
}
