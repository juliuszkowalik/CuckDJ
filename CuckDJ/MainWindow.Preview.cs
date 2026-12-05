using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NAudio.Wave;

namespace CuckDJ;

public sealed partial class MainWindow
{
    private IWavePlayer previewPlayer;
    private AudioFileReader previewReader;

    private void PlayPreview(object sender, RoutedEventArgs e)
    {
        var track = (sender as Control)?.DataContext switch
        {
            TrackRecord fromLibrary => fromLibrary,
            SetEntry fromSetlist => fromSetlist.Track,
            Recommendation fromSuggestions => fromSuggestions.Track,
            _ => null
        };
        if (track == null || track.ProjectId != project?.Id) return;
        if (!OperatingSystem.IsWindows() || !track.CanPreview)
        {
            StatusText.Text = "The audio file is unavailable for preview.";
            return;
        }

        if (previewPlayer is { PlaybackState: not PlaybackState.Stopped }
            && TrackRecord.FilePathComparer.Equals(previewReader.FileName, track.FilePath))
        {
            TogglePreview(sender, e);
            return;
        }

        StopPreview();
        try
        {
            previewReader = new AudioFileReader(track.FilePath);
            previewPlayer = new WasapiPlayerBuilder().Build();
            previewPlayer.Init(previewReader);
            previewPlayer.PlaybackStopped += PreviewFinished;
            previewPlayer.Play();
            PreviewTrackText.Text = track.ArtistTitle;
            TogglePreviewButton.Content = "Pause";
            PreviewControls.IsVisible = true;
        }
        catch (Exception exception)
        {
            ReportPreviewError(exception);
        }
    }

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        try
        {
            switch (previewPlayer?.PlaybackState)
            {
                case PlaybackState.Playing:
                    previewPlayer.Pause();
                    TogglePreviewButton.Content = "Resume";
                    break;
                case PlaybackState.Paused:
                    previewPlayer.Play();
                    TogglePreviewButton.Content = "Pause";
                    break;
            }
        }
        catch (Exception exception)
        {
            ReportPreviewError(exception);
        }
    }

    private void StopPreviewClicked(object sender, RoutedEventArgs e) => StopPreview();

    private void PreviewFinished(object sender, StoppedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(previewPlayer, sender)) return;
            if (e.Exception == null) StopPreview();
            else ReportPreviewError(e.Exception);
        });

    private void ReportPreviewError(Exception exception)
    {
        Trace.WriteLine(exception);
        StopPreview();
        StatusText.Text = "Could not play this preview. Check the audio file and your playback device.";
    }

    private void StopPreview()
    {
        var player = previewPlayer;
        var reader = previewReader;
        previewPlayer = null;
        previewReader = null;
        PreviewControls.IsVisible = false;
        if (player != null) player.PlaybackStopped -= PreviewFinished;
        try
        {
            player?.Dispose();
        }
        catch (Exception exception)
        {
            Trace.WriteLine(exception);
        }
        finally
        {
            reader?.Dispose();
        }
    }
}
