using System.Collections;
using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CuckDJ;

public sealed partial class MainWindow
{
    private IWavePlayer previewPlayer;
    private AudioFileReader previewReader;
    private AudioFileReader mixReader;
    private MixPreviewSource previewMix;
    private TrackRecord mixTrack;
    private bool mixSynced;
    private IDisposable previewEndpoint;
    private int? previewTrackId;
    private bool previewPaused;
    private bool updatingPreviewPosition;
    private DispatcherTimer previewTimer;
    private ListBox previewSelection;
    private bool refreshingPreviewItems;

    private void RegisterPreviewSelection()
    {
        foreach (var list in new[] { LibraryList, SetList, RecommendationList })
        {
            list.SelectionChanged += PreviewSelectionChanged;
            list.AddHandler(PointerPressedEvent, PreviewRowPressed, RoutingStrategies.Tunnel);
        }
        AddHandler(KeyDownEvent, PreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private static TrackRecord TrackFrom(object item) => item switch
    {
        TrackRecord track => track,
        SetEntry entry => entry.Track,
        Recommendation recommendation => recommendation.Track,
        _ => null
    };

    private void PreviewSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingSet || refreshingPreviewItems || sender is not ListBox list || !list.IsVisible) return;
        if (list.SelectedItem != null) SetPreviewSelection(list);
        else RefreshPreviewNavigation();
    }

    private void PreviewRowPressed(object sender, PointerPressedEventArgs e)
    {
        if (sender is ListBox list && e.GetCurrentPoint(list).Properties.IsLeftButtonPressed &&
            e.Source is Control source && source.FindAncestorOfType<ListBoxItem>(true) != null)
            SetPreviewSelection(list);
    }

    private void SetPreviewSelection(ListBox list)
    {
        if (previewSelection != list)
        {
            previewSelection?.Classes.Remove("playback-selection");
            previewSelection = list;
            previewSelection?.Classes.Add("playback-selection");
        }
        RefreshPreviewNavigation();
    }

    private void SetPreviewItems(ListBox list, IEnumerable items)
    {
        var selectedId = TrackFrom(list.SelectedItem)?.Id;
        refreshingPreviewItems = true;
        try
        {
            list.ItemsSource = items;
            if (selectedId != null)
                list.SelectedItem = list.Items.FirstOrDefault(item => TrackFrom(item)?.Id == selectedId);
        }
        finally { refreshingPreviewItems = false; }
        RefreshPreviewNavigation();
    }

    private void SelectPreviewRow(ListBox list, object item)
    {
        list.SelectedItem = item;
        SetPreviewSelection(list);
        list.ScrollIntoView(item);
        if (list.ContainerFromItem(item) is Control container) container.Focus();
        else list.Focus();
    }

    private void PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None ||
            TrackFrom(previewSelection?.SelectedItem) is not { } track) return;
        if (e.Source is Control source && (source.FindAncestorOfType<TextBox>(true) != null ||
            source.FindAncestorOfType<Button>(true) != null || source.FindAncestorOfType<ComboBox>(true) != null ||
            source.FindAncestorOfType<Slider>(true) != null)) return;
        StartPreview(track);
        e.Handled = true;
    }

    private void PlayPreview(object sender, RoutedEventArgs e)
    {
        if (sender is not Control control || TrackFrom(control.DataContext) is not { } track) return;
        var list = control.DataContext switch
        {
            SetEntry => SetList,
            Recommendation => RecommendationList,
            _ => LibraryList
        };
        SelectPreviewRow(list, control.DataContext);
        StartPreview(track);
    }

    private void StartPreview(TrackRecord track)
    {
        if (project == null || track is not { ProjectId: LocalDatabase.LibraryOwnerId }) return;
        if (!OperatingSystem.IsWindows() || !track.CanPreview)
        {
            StopPreview();
            return;
        }

        if (previewPlayer != null && IsPreviewTrack(track))
        {
            TogglePreview(this, new RoutedEventArgs());
            return;
        }

        StartPreview(track, null, 0, false);
    }

    [SupportedOSPlatform("windows")]
    private void StartPreview(TrackRecord track, TrackRecord follow, double position, bool paused)
    {
        StopPreview();
        try
        {
            previewReader = new AudioFileReader(track.FilePath);
            previewTrackId = track.Id;
            previewPaused = paused;
            if (follow != null)
            {
                mixReader = new AudioFileReader(follow.FilePath);
                previewMix = new MixPreviewSource(previewReader, mixReader, track, follow, position);
                mixTrack = follow;
                mixSynced = previewMix.CanSync;
                if (mixSynced) previewMix.SetSync(true, atStart: true);
                MixBalance.Value = 0.5;
            }
            else if (position > 0) previewReader.CurrentTime = TimeSpan.FromSeconds(position);

            InitializePreviewPlayer();
            previewPlayer.PlaybackStopped += PreviewFinished;
            if (!previewPaused) previewPlayer.Play();
            PreviewTrackText.Text = track.ArtistTitle;
            UpdatePreviewPosition();
            previewTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background,
                (_, _) => UpdatePreviewPosition());
            previewTimer.Start();
            UpdatePreviewRows();
            RefreshPreviewNavigation();
        }
        catch (Exception exception)
        {
            ReportPreviewError(exception);
        }
    }

    private bool IsPreviewTrack(TrackRecord track) =>
        (previewReader != null && previewTrackId == track.Id &&
            TrackRecord.FilePathComparer.Equals(previewReader.FileName, track.FilePath)) ||
        (mixTrack?.Id == track.Id && TrackRecord.FilePathComparer.Equals(mixTrack.FilePath, track.FilePath));

    private void UpdatePreviewRows()
    {
        var library = LibraryList.ItemsSource as IEnumerable<TrackRecord> ?? [];
        var suggestions = RecommendationList.ItemsSource as IEnumerable<Recommendation> ?? [];
        foreach (var track in library.Concat(entries.Select(entry => entry.Track))
            .Concat(suggestions.Select(item => item.Track)).Where(track => track != null))
            track.SetPreviewState(IsPreviewTrack(track), previewPaused);
    }

    private void UpdatePreviewPosition()
    {
        if (previewReader == null) return;
        updatingPreviewPosition = true;
        try
        {
            var duration = previewReader.TotalTime.TotalSeconds;
            var elapsed = previewMix?.LeadPosition ?? previewReader.CurrentTime.TotalSeconds;
            PreviewSeek.Maximum = Math.Max(0.01, duration);
            PreviewSeek.Value = Math.Clamp(elapsed, 0, PreviewSeek.Maximum);
            PreviewTime.Text = $"{TimeLabel((long)elapsed)} / {TimeLabel((long)duration)}";
        }
        finally { updatingPreviewPosition = false; }
    }

    private void PreviewSeekChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!updatingPreviewPosition) SeekPreview(e.NewValue);
    }

    private void PreviewPrevious(object sender, RoutedEventArgs e) => StepPreview(-1);

    private void PreviewNext(object sender, RoutedEventArgs e) => StepPreview(1);

    private void StepPreview(int offset)
    {
        if (previewSelection is not { SelectedIndex: >= 0 } list) return;
        var next = list.SelectedIndex + offset;
        if (next < 0 || next >= list.Items.Count) return;
        var item = list.Items[next];
        SelectPreviewRow(list, item);
        if (TrackFrom(item) is { } track) StartPreview(track);
        else StopPreview();
    }

    private void RefreshPreviewNavigation()
    {
        var selectedTrack = TrackFrom(previewSelection?.SelectedItem);
        var hasPreview = previewReader != null;
        var supportsPreview = OperatingSystem.IsWindows();
        var index = previewSelection?.SelectedIndex ?? -1;
        PreviousPreviewButton.IsEnabled = supportsPreview && index > 0;
        NextPreviewButton.IsEnabled = supportsPreview && index >= 0 && index < previewSelection.Items.Count - 1;
        TogglePreviewButton.IsEnabled = hasPreview || (supportsPreview && selectedTrack != null);
        var toggleAction = hasPreview ? previewPaused ? "Resume preview" : "Pause preview" : "Play preview";
        TogglePreviewButton.Content = hasPreview && !previewPaused ? "Ⅱ" : "▶";
        AutomationProperties.SetName(TogglePreviewButton, toggleAction);
        ToolTip.SetTip(TogglePreviewButton, toggleAction);
        PreviewSeek.IsEnabled = hasPreview;
        var mixing = previewMix != null;
        MixControls.IsVisible = mixing;
        MixButton.Content = mixing ? "End mix" : "Mix selected";
        MixButton.IsEnabled = supportsPreview && (mixing || (hasPreview && selectedTrack is { CanPreview: true } &&
            !IsPreviewTrack(selectedTrack) && !TrackRecord.FilePathComparer.Equals(previewReader.FileName, selectedTrack.FilePath)));
        MixTrackText.Text = mixTrack?.ArtistTitle;
        SyncMixButton.IsEnabled = previewMix?.CanSync == true;
        SyncMixButton.Content = mixSynced ? previewMix.HasBeatGrids ? "Beat sync on" : "BPM sync on" : "Sync off";
        ToolTip.SetTip(SyncMixButton, previewMix?.CanSync == false
            ? "Sync needs BPM on both tracks and a tempo change within 25%."
            : "Match tempo, and align beats when both tracks have an imported beatgrid.");
        if (!hasPreview)
        {
            PreviewTrackText.Text = "Nothing playing";
            PreviewTime.Text = "";
            PreviewSeek.Value = 0;
        }
    }

    private void SeekPreview(double seconds)
    {
        if (previewReader == null) return;
        try
        {
            if (previewMix != null) previewMix.SeekLead(seconds);
            else previewReader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, previewReader.TotalTime.TotalSeconds));
            UpdatePreviewPosition();
        }
        catch (Exception exception)
        {
            ReportPreviewError(exception);
        }
    }

    [SupportedOSPlatform("windows")]
    private void InitializePreviewPlayer()
    {
        ISampleProvider source = previewMix != null ? previewMix : previewReader;
        if (audioOutput.Driver == AudioDriver.Asio)
        {
            var asio = new AsioOut(audioOutput.DeviceId);
            previewPlayer = asio;
            if (source.WaveFormat.Channels == 1 && asio.DriverOutputChannelCount >= 2)
                source = new MonoToStereoSampleProvider(source);
            if (!asio.IsSampleRateSupported(source.WaveFormat.SampleRate))
            {
                int[] fallbackRates = [48000, 44100, 96000, 88200];
                var rate = fallbackRates.FirstOrDefault(asio.IsSampleRateSupported);
                if (rate == 0) throw new NotSupportedException("No compatible ASIO sample rate was found.");
                source = new WdlResamplingSampleProvider(source, rate);
            }
            asio.Init(source.ToWaveProvider());
            return;
        }

        using var enumerator = new MMDeviceEnumerator();
        var endpoint = audioOutput.DeviceId == null
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console)
            : enumerator.GetDevice(audioOutput.DeviceId);
        previewEndpoint = endpoint;
        if (endpoint.State != DeviceState.Active || endpoint.DataFlow != DataFlow.Render)
            throw new InvalidOperationException("The selected audio output is unavailable.");
        previewPlayer = new WasapiPlayerBuilder().WithDevice(endpoint).Build();
        previewPlayer.Init(previewMix == null ? previewReader : source.ToWaveProvider());
    }

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        if (previewPlayer == null)
        {
            StartPreview(TrackFrom(previewSelection?.SelectedItem));
            return;
        }
        try
        {
            if (previewPaused) previewPlayer.Play();
            else previewPlayer.Pause();
            previewPaused = !previewPaused;
            UpdatePreviewRows();
            RefreshPreviewNavigation();
        }
        catch (Exception exception)
        {
            ReportPreviewError(exception);
        }
    }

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
        if (IsVisible) _ = ShowMessage("Could not play preview", "Check the file or choose another output in Audio.");
    }

    private void StopPreview()
    {
        var player = previewPlayer;
        var reader = previewReader;
        var secondReader = mixReader;
        var endpoint = previewEndpoint;
        previewPlayer = null;
        previewReader = null;
        mixReader = null;
        previewMix = null;
        mixTrack = null;
        mixSynced = false;
        previewTrackId = null;
        previewEndpoint = null;
        previewPaused = false;
        previewTimer?.Stop();
        UpdatePreviewRows();
        RefreshPreviewNavigation();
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
            endpoint?.Dispose();
            reader?.Dispose();
            secondReader?.Dispose();
        }
    }

    private void ToggleMixPreview(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows() || previewReader == null || previewTrackId is not int leadId ||
            database.GetTrack(leadId) is not { CanPreview: true } lead) return;

        var position = previewMix?.LeadPosition ?? previewReader.CurrentTime.TotalSeconds;
        if (previewMix != null)
        {
            if (previewReader.Position >= previewReader.Length) StopPreview();
            else StartPreview(lead, null, position, previewPaused);
            return;
        }

        if (TrackFrom(previewSelection?.SelectedItem) is { CanPreview: true } follow &&
            !LocalDatabase.IsDuplicate(lead, follow))
            StartPreview(lead, follow, position, previewPaused);
    }

    private void ToggleMixSync(object sender, RoutedEventArgs e)
    {
        if (previewMix?.CanSync != true) return;
        try
        {
            previewMix.SetSync(!mixSynced);
            mixSynced = !mixSynced;
            RefreshPreviewNavigation();
        }
        catch (Exception exception) { ReportPreviewError(exception); }
    }

    private void NudgeMixEarlier(object sender, RoutedEventArgs e) => NudgeMix(0.02);

    private void NudgeMixLater(object sender, RoutedEventArgs e) => NudgeMix(-0.02);

    private void NudgeMix(double seconds)
    {
        try { previewMix?.NudgeFollow(seconds); }
        catch (Exception exception) { ReportPreviewError(exception); }
    }

    private void MixBalanceChanged(object sender, RangeBaseValueChangedEventArgs e) => previewMix?.SetBalance(e.NewValue);
}
