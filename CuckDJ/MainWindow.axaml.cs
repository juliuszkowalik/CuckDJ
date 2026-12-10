using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace CuckDJ;

public sealed partial class MainWindow : Window
{
    private static readonly DataFormat<TrackRecord> LibraryDrag = DataFormat.CreateInProcessFormat<TrackRecord>("vibe-library-track");
    private static readonly DataFormat<SetEntry> SetDrag = DataFormat.CreateInProcessFormat<SetEntry>("vibe-set-entry");
    private static readonly IBrush BpmBrush = new SolidColorBrush(Color.Parse("#CCF586"));
    private static readonly IBrush ChartGridBrush = new SolidColorBrush(Color.Parse("#393B40"));
    private static readonly FilePickerFileType XmlFile = new("rekordbox XML") { Patterns = ["*.xml"] };
    private static readonly FilePickerFileType M3uFile = new("M3U8 playlist") { Patterns = ["*.m3u8"] };

    private enum TrackSortField { Bpm, Title, Camelot, Duration
    }

    private sealed record TrackSortOption(TrackSortField Field, string Label, bool Descending = false)
    {
        public override string ToString() => $"{Label} {(Descending ? "↓" : "↑")}";
    }

    private static readonly TrackSortOption[] LibrarySortOptions =
    [
        new(TrackSortField.Bpm, "BPM"),
        new(TrackSortField.Bpm, "BPM", true),
        new(TrackSortField.Title, "Title"),
        new(TrackSortField.Title, "Title", true),
        new(TrackSortField.Camelot, "Camelot"),
        new(TrackSortField.Camelot, "Camelot", true),
        new(TrackSortField.Duration, "Duration"),
        new(TrackSortField.Duration, "Duration", true)
    ];

    private readonly LocalDatabase database;
    private readonly ObservableCollection<ProjectRow> projects;
    private readonly ObservableCollection<SetEntry> entries = [];
    private ProjectRow project;
    private PointerPressedEventArgs dragPress;
    private Control dragHandle;
    private readonly Dictionary<int, Stack<int[]>> undoHistory = [];
    private bool refreshingSet;
    private bool importingLibrary;
    private bool exporting;

    public MainWindow() : this(new LocalDatabase())
    {
    }

    internal MainWindow(LocalDatabase database)
    {
        InitializeComponent();
        if (Screens.Primary is { } screen)
        {
            // The work area excludes the taskbar or Dock. Leave room for the native window frame.
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 24);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 48);
            MinWidth = Math.Min(MinWidth, Width);
            MinHeight = Math.Min(MinHeight, Height);
        }
        VersionText.Text = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        this.database = database;
        audioOutput = database.GetAudioOutputSettings();
        AudioButton.IsEnabled = OperatingSystem.IsWindows();
        Closed += (_, _) =>
        {
            StopPreview();
            this.database.Dispose();
        };
        projects = new ObservableCollection<ProjectRow>(database.GetProjects());
        LibrarySort.ItemsSource = LibrarySortOptions;
        LibrarySort.SelectedIndex = 0;
        ProjectPicker.ItemsSource = projects;
        SetList.ItemsSource = entries;
        RegisterPreviewSelection();
        KeyDown += UndoKeyDown;

        if (projects.Count > 0) ProjectPicker.SelectedIndex = 0;
        else RefreshSet();
    }

    private void MainLayoutResized(object sender, SizeChangedEventArgs e)
    {
        var layout = (Grid)sender;
        var size = ClientSize;
        layout.Classes.Set("compact", size.Width < 1000 || size.Height < 650);
        var narrow = size.Width < 950;
        if (layout.Classes.Contains("narrow") == narrow) return;

        Workspace.ColumnDefinitions = new ColumnDefinitions(narrow ? "146,*,1.2*" : "0.56*,*,1.5*");
        layout.Classes.Set("narrow", narrow);
    }

    private async void ImportRekordbox(object sender, RoutedEventArgs e)
    {
        if (importingLibrary || exporting) return;
        importingLibrary = true;
        var fromUsb = sender == ImportUsbButton;
        ImportButton.IsEnabled = ImportUsbButton.IsEnabled = false;
        RefreshSummary();
        try
        {
            var library = fromUsb ? await ReadUsbLibrary() : await ReadXmlLibrary();
            if (library == null || !IsVisible) return;
            var undoTrackIds = undoHistory.Values.SelectMany(history => history).SelectMany(snapshot => snapshot);
            database.ImportLibrary(library, undoTrackIds);
            StopPreview();
            if (project != null) RefreshPlaylistList();
            RefreshSet();
        }
        catch (Exception exception)
        {
            if (IsVisible)
                await ShowMessage("Could not read rekordbox library", exception.Message);
        }
        finally
        {
            importingLibrary = false;
            ImportButton.IsEnabled = ImportUsbButton.IsEnabled = true;
            if (IsVisible) RefreshSummary();
        }
    }

    private async Task<ImportedLibrary> ReadUsbLibrary()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select a rekordbox USB drive or export folder"
        });
        if (folders.Count == 0) return null;
        using var folder = folders[0];
        var path = folder.TryGetLocalPath();
        if (path == null) throw new InvalidDataException("Select a local drive or folder.");
        return await Task.Run(() => RekordboxUsbImporter.Parse(path));
    }

    private async Task<ImportedLibrary> ReadXmlLibrary()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import XML",
            FileTypeFilter = [XmlFile]
        });
        if (files.Count == 0) return null;
        using var file = files[0];
        await using var stream = await file.OpenReadAsync();
        return await Task.Run(() => RekordboxXmlImporter.Parse(stream));
    }

    private void NewProject(object sender, RoutedEventArgs e)
    {
        ShowNewProject(database.CreateProject($"New Set {DateTime.Now:dd.MM HH:mm}", project));
    }

    private void ShowNewProject(ProjectRow created)
    {
        projects.Insert(0, created);
        ProjectPicker.SelectedItem = created;
    }

    private void ProjectChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProjectPicker.SelectedItem is not ProjectRow selected) return;
        if (project?.Id != selected.Id)
        {
            SetPreviewSelection(null);
            StopPreview();
            refreshingSet = true;
            try
            {
                entries.Clear();
                TransitionMode.SelectedIndex = 0;
            }
            finally { refreshingSet = false; }
        }
        project = selected;
        ShowSettings();
        NoProject.IsVisible = false;
        ProjectPicker.IsEnabled = true;
        ScoringSection.IsVisible = true;
        PlaylistSection.IsVisible = true;
        LibraryToolbar.IsVisible = true;
        RefreshPlaylistList();
        RefreshSet();
    }

    private async void RenameProject(object sender, RoutedEventArgs e)
    {
        if (project == null || importingLibrary || exporting) return;
        var target = project;
        var nameBox = new TextBox { Text = target.Name, MinWidth = 280 };
        AutomationProperties.SetName(nameBox, "Set name");
        var save = new Button { Content = "Rename", IsDefault = true, IsEnabled = !string.IsNullOrWhiteSpace(target.Name) };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var dialog = CreateDialog("Rename Set", nameBox, cancel, save);
        dialog.Opened += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
        nameBox.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) => dialog.Close(nameBox.Text?.Trim());
        var name = await dialog.ShowDialog<string>(this);
        if (!IsVisible || target.Id != project?.Id || string.IsNullOrWhiteSpace(name) || name == target.Name) return;

        try
        {
            database.RenameProject(target, name);
        }
        catch (Exception exception)
        {
            await ShowMessage("Could not rename set", exception.Message);
        }
    }

    private async void DeleteProject(object sender, RoutedEventArgs e)
    {
        if (project == null || importingLibrary || exporting) return;
        var target = project;
        var cancel = new Button { Content = "Cancel", IsDefault = true, IsCancel = true };
        var delete = new Button { Content = "Delete Set" };
        var message = new TextBlock
        {
            Text = $"Permanently delete “{target.Name}” and its settings from CuckDJ? The library and music files will be kept.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 480
        };
        var dialog = CreateDialog("Delete Set", message, cancel, delete);
        cancel.Click += (_, _) => dialog.Close(false);
        delete.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this) || !IsVisible || target.Id != project?.Id) return;

        try { DeleteSavedProject(target); }
        catch (Exception exception) { await ShowMessage("Could not delete set", exception.Message); }
    }

    private void DeleteSavedProject(ProjectRow target)
    {
        var index = projects.IndexOf(projects.First(row => row.Id == target.Id));
        database.DeleteProject(target.Id);
        undoHistory.Remove(target.Id);
        ProjectPicker.SelectedItem = null;
        projects.RemoveAt(index);
        if (projects.Count > 0)
            ProjectPicker.SelectedIndex = Math.Min(index, projects.Count - 1);
        else
        {
            project = null;
            SetPreviewSelection(null);
            StopPreview();
            NoProject.IsVisible = true;
            ProjectPicker.IsEnabled = ScoringSection.IsVisible = false;
            PlaylistSection.IsVisible = false;
            LibraryToolbar.IsVisible = false;
            PlaylistList.ItemsSource = null;
            RefreshSet();
        }
    }

    private void ShowSettings()
    {
        UpdateBpmDirection();
        ShowAlgorithmWeights(project.Weights);
    }

    private void UpdateBpmDirection()
    {
        if (project.GrowBpm) GrowingBpm.IsChecked = true;
        else DecreasingBpm.IsChecked = true;
        if (BpmDirectionThumb.RenderTransform is TranslateTransform thumb)
            thumb.X = project.GrowBpm ? 0 : BpmDirectionSegments.Bounds.Width / 2;
    }

    private void BpmDirectionResized(object sender, SizeChangedEventArgs e)
    {
        if (project == null || BpmDirectionThumb.RenderTransform is not TranslateTransform thumb) return;
        var transitions = thumb.Transitions;
        thumb.Transitions = null;
        UpdateBpmDirection();
        thumb.Transitions = transitions;
    }

    private async void BpmDirectionChanged(object sender, RoutedEventArgs e)
    {
        if (project == null) return;
        var growing = sender == GrowingBpm;
        if (growing == project.GrowBpm) return;

        try { database.SaveBpmDirection(project, growing); }
        catch (SQLite.SQLiteException)
        {
            UpdateBpmDirection();
            await ShowMessage("Tempo Direction", "Could not save the tempo direction.");
            return;
        }

        UpdateBpmDirection();
        RefreshRecommendations();
    }

    private void ShowAlgorithmWeights(RecommendationWeights weights)
    {
        TempoWeightInput.Text = weights.Tempo.ToString(CultureInfo.InvariantCulture);
        CamelotWeightInput.Text = weights.Camelot.ToString(CultureInfo.InvariantCulture);
        GenreWeightInput.Text = weights.Genre.ToString(CultureInfo.InvariantCulture);
        AlgorithmWeightsError.IsVisible = false;
    }

    private void AlgorithmWeightsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.Source is not TextBox) return;
        ApplyAlgorithmWeights(sender, e);
        e.Handled = true;
    }

    private void ApplyAlgorithmWeights(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TempoWeightInput.Text, out var tempo) &&
            int.TryParse(CamelotWeightInput.Text, out var camelot) &&
            int.TryParse(GenreWeightInput.Text, out var genre))
        {
            var weights = new RecommendationWeights(tempo, camelot, genre);
            if (weights.IsValid)
            {
                SaveAlgorithmWeights(weights);
                return;
            }
        }

        AlgorithmWeightsError.Text = "Use whole numbers from 0 to 100. At least one must be above 0.";
        AlgorithmWeightsError.IsVisible = true;
    }

    private void ResetAlgorithmWeights(object sender, RoutedEventArgs e) =>
        SaveAlgorithmWeights(RecommendationWeights.Default);

    private void SaveAlgorithmWeights(RecommendationWeights weights)
    {
        if (project == null) return;
        if (weights == project.Weights)
        {
            ShowAlgorithmWeights(weights);
            return;
        }

        try { database.SaveRecommendationWeights(project, weights); }
        catch (SQLite.SQLiteException)
        {
            AlgorithmWeightsError.Text = "Could not save weights. Try again.";
            AlgorithmWeightsError.IsVisible = true;
            return;
        }

        ShowAlgorithmWeights(weights);
        RefreshRecommendations();
    }

    private void PlaylistChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: PlaylistRow playlist } checkbox || playlist.ProjectId != project?.Id)
            return;
        playlist.Selected = checkbox.IsChecked == true;
        database.SavePlaylist(playlist);
        project.UseEntireLibrary = PlaylistList.ItemsSource is IEnumerable<PlaylistRow> playlists &&
            playlists.All(row => row.Selected);
        database.SaveProject(project);
        RefreshLibrary();
        RefreshRecommendations();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (project != null) RefreshLibrary();
    }

    private void LibrarySortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (project != null) RefreshLibrary();
    }

    private void SelectAllPlaylists(object sender, RoutedEventArgs e) => SetPlaylistSelection(true);

    private void DeselectAllPlaylists(object sender, RoutedEventArgs e) => SetPlaylistSelection(false);

    private void SetPlaylistSelection(bool selected)
    {
        if (project == null) return;
        database.SavePlaylistScope(project, selected);
        RefreshPlaylistList();
        RefreshLibrary();
        RefreshRecommendations();
    }

    private void RefreshPlaylistList()
    {
        var playlists = database.GetPlaylists(project.Id);
        if (playlists.Count > 0) project.UseEntireLibrary = playlists.All(playlist => playlist.Selected);
        PlaylistList.ItemsSource = playlists;
    }

    private void RefreshLibrary()
    {
        if (!LibraryPanel.IsVisible) return;
        var tracks = project == null ? [] : database.GetTracks(project.Id, !project.UseEntireLibrary, SearchBox.Text);
        if (LibrarySort.SelectedItem is TrackSortOption sort)
            tracks = SortTracks(tracks, track => track, sort).ToList();
        foreach (var track in tracks)
            track.SetPreviewState(IsPreviewTrack(track), previewPaused);
        SetPreviewItems(LibraryList, tracks);
        LibraryCount.Text = project == null ? "" : $"{tracks.Count} · {(project.UseEntireLibrary ? "Entire library" : "Selected playlists")}";
        EmptyLibrary.IsVisible = tracks.Count == 0;
        var hasLibrary = database.HasLibrary;
        NoProject.Text = hasLibrary ? "The library is ready." : "No library imported.";
        EmptyLibrary.Text = !hasLibrary ? "Import a rekordbox XML export to add your library."
            : project == null ? "Create a set to choose your first track."
            : string.IsNullOrWhiteSpace(SearchBox.Text) ? "Select a playlist or click Select all."
            : "No tracks match your search.";
    }

    private void RefreshSet()
    {
        var selected = SetList.SelectedItem as SetEntry;
        var selectedIndex = SetList.SelectedIndex;
        var updated = project == null ? [] : database.GetSetEntries(project.Id);
        var newIds = updated.Select(entry => entry.Id).ToHashSet();
        refreshingSet = true;
        try
        {
            for (var index = entries.Count - 1; index >= 0; index--)
                if (!newIds.Contains(entries[index].Id)) entries.RemoveAt(index);

            for (var index = 0; index < updated.Count; index++)
            {
                var entry = updated[index];
                entry.Track?.SetPreviewState(IsPreviewTrack(entry.Track), previewPaused);
                var existing = index;
                while (existing < entries.Count && entries[existing].Id != entry.Id) existing++;
                if (existing == entries.Count) entries.Insert(index, entry);
                else
                {
                    if (existing != index) entries.Move(existing, index);
                    if (entries[index].TrackId != entry.TrackId || !SameTrackDetails(entries[index].Track, entry.Track))
                        entries[index] = entry;
                    else
                    {
                        entries[index].Position = entry.Position;
                        entries[index].Track?.NotifyAudioAvailability();
                    }
                }
            }
            if (selected != null)
            {
                SetList.SelectedItem = entries.FirstOrDefault(entry => entry.Id == selected.Id)
                    ?? entries.FirstOrDefault(entry => entry.TrackId == selected.TrackId)
                    ?? entries.ElementAtOrDefault(Math.Min(selectedIndex, entries.Count - 1));
            }
            if (entries.Count == 0) TransitionMode.SelectedIndex = 0;
        }
        finally { refreshingSet = false; }

        LibraryPanel.IsVisible = entries.Count == 0;
        RefreshLibrary();
        RefreshSummary();
        DrawBpmChart();
        RefreshRecommendations();
        if (LibraryPanel.IsVisible && previewSelection != LibraryList)
            SetPreviewSelection(LibraryList);
        else if (!LibraryPanel.IsVisible && previewSelection == LibraryList)
        {
            SelectPreviewRow(SetList, SetList.SelectedItem ?? entries[0]);
        }
        RefreshPreviewNavigation();
    }

    private static bool SameTrackDetails(TrackRecord left, TrackRecord right) =>
        left == null || right == null ? left == right :
        left.Title == right.Title && left.Artist == right.Artist && left.Genre == right.Genre &&
        left.Bpm.Equals(right.Bpm) && left.BeatGridStart == right.BeatGridStart && left.BeatGridBpm == right.BeatGridBpm &&
        left.Camelot == right.Camelot && left.DurationSeconds == right.DurationSeconds &&
        TrackRecord.FilePathComparer.Equals(left.FilePath, right.FilePath);

    private void RefreshSummary()
    {
        var seconds = entries.Sum(entry => (long)Math.Max(0, entry.Track?.DurationSeconds ?? 0));
        var unknown = entries.Count(entry => entry.Track == null || entry.Track.DurationSeconds <= 0);
        var tracks = entries.Count == 1 ? "track" : "tracks";
        SetSummary.Text = project == null ? "" :
            $"{entries.Count} {tracks} · {TimeLabel(seconds)} total track time" +
            (unknown == 0 ? "" : $" · {unknown} unknown duration");
        EmptySet.IsVisible = entries.Count == 0;
        SetColumns.IsVisible = entries.Count > 0;
        EmptySet.Text = project == null ? "No tracks in the setlist." : "Add your first track from the library.";
        ExportButton.IsEnabled = entries.Count > 0 && !exporting && !importingLibrary;
        ClearSetButton.IsEnabled = entries.Count > 0;
        DeleteProjectButton.IsEnabled = RenameProjectButton.IsEnabled = project != null && !exporting && !importingLibrary;
        UndoButton.IsEnabled = project != null && undoHistory.GetValueOrDefault(project.Id)?.Count > 0;
    }

    private static string TimeLabel(long seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60:00}:{seconds % 60:00}";

    private void RefreshRecommendations()
    {
        if (RecommendationList == null) return;
        RecommendationPanel.IsVisible = project != null && entries.Count > 0;
        if (!RecommendationPanel.IsVisible)
        {
            SetPreviewItems(RecommendationList, null);
            return;
        }
        if (TransitionMode.SelectedIndex > 0 && SetList.SelectedIndex < 0)
        {
            SetPreviewItems(RecommendationList, null);
            RecommendationPlacementCard.IsVisible = false;
            RecommendationHint.IsVisible = true;
            RecommendationHint.Text = "Select a track in the setlist.";
            return;
        }

        var (position, replace) = RecommendationPlacement();
        var before = TransitionMode.SelectedIndex == 1;
        var anchorIndex = replace || before ? position : position - 1;
        var anchor = entries[anchorIndex];
        var candidates = database.GetTracks(project.Id, !project.UseEntireLibrary, SuggestionSearch.Text);
        var recommendations = RecommendationEngine.Recommend(candidates, entries, position, replace,
            anchor.Track, project.GrowBpm, project.Weights);
        if (recommendations.Count > 0) recommendations[0].IsTopSuggestion = true;
        foreach (var recommendation in recommendations)
            recommendation.Track.SetPreviewState(IsPreviewTrack(recommendation.Track), previewPaused);
        SetPreviewItems(RecommendationList, recommendations);
        var target = replace ? $"Replace #{anchorIndex + 1}"
            : before ? $"Insert before #{anchorIndex + 1}" : $"Insert after #{anchorIndex + 1}";
        var matches = recommendations.Count == 0 ? "No available tracks" : $"{recommendations.Count} candidates";
        var hint = $"{target} · {matches}";
        RecommendationPlacementText.Text = target.ToUpperInvariant();
        RecommendationAnchorTitle.Text = anchor.Title;
        RecommendationAnchorArtist.Text = anchor.Artist;
        RecommendationAnchorDetails.Text = anchor.Track is { } track
            ? $"{track.BpmLabel} BPM · {track.Camelot ?? "—"}" : "";
        ToolTip.SetTip(RecommendationPlacementCard, hint);
        RecommendationPlacementCard.IsVisible = recommendations.Count > 0;
        RecommendationHint.IsVisible = recommendations.Count == 0;
        RecommendationHint.Text = hint;
    }

    private (int Position, bool Replace) RecommendationPlacement()
    {
        var selected = SetList.SelectedIndex;
        if (selected < 0) return (entries.Count, false);
        return TransitionMode.SelectedIndex switch
        {
            1 => (selected, false),
            2 => (selected + 1, false),
            3 => (selected, true),
            _ => (entries.Count, false)
        };
    }

    private void TransitionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingSet || project == null) return;
        if (sender == SetList && TransitionMode.SelectedIndex == 0) return;
        RefreshRecommendations();
    }

    private void SuggestionSearchChanged(object sender, TextChangedEventArgs e) => RefreshRecommendations();

    private static IEnumerable<T> SortTracks<T>(IEnumerable<T> rows, Func<T, TrackRecord> getTrack, TrackSortOption sort) =>
        sort.Field switch
        {
            TrackSortField.Bpm => OrderByTrackValue(rows, row => getTrack(row) is { Bpm: > 0 } track &&
                double.IsFinite(track.Bpm) ? track.Bpm : (double?)null, sort.Descending),
            TrackSortField.Title => OrderByTrackValue(rows, row => getTrack(row).Title,
                sort.Descending, StringComparer.OrdinalIgnoreCase),
            TrackSortField.Camelot => OrderByTrackValue(rows, row => HarmonicRules.NormalizeCamelot(getTrack(row).Camelot)
                is { } code ? int.Parse(code.AsSpan(0, code.Length - 1), CultureInfo.InvariantCulture) * 2 + (code[^1] - 'A')
                : (int?)null, sort.Descending),
            TrackSortField.Duration => OrderByTrackValue(rows, row => getTrack(row) is { DurationSeconds: > 0 } track
                ? track.DurationSeconds : (int?)null, sort.Descending),
            _ => rows
        };

    private static IEnumerable<T> OrderByTrackValue<T, TKey>(IEnumerable<T> rows, Func<T, TKey> getKey,
        bool descending, IComparer<TKey> comparer = null)
    {
        var keyed = rows.Select(row => (Row: row, Key: getKey(row))).OrderBy(item => item.Key is null);
        var sorted = descending ? keyed.ThenByDescending(item => item.Key, comparer) : keyed.ThenBy(item => item.Key, comparer);
        return sorted.Select(item => item.Row);
    }

    private void AddTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackRecord track }) InsertTrack(track, entries.Count);
    }

    private void AddRecommendedTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: Recommendation recommendation }) ApplyRecommendation(recommendation);
    }

    private void ApplyRecommendation(Recommendation recommendation)
    {
        var index = RecommendationList.Items.IndexOf(recommendation);
        if (project == null || recommendation.Track.ProjectId != LocalDatabase.LibraryOwnerId || index < 0) return;
        var (position, replace) = RecommendationPlacement();
        if (replace)
        {
            var before = CaptureSet();
            database.ReplaceInSet(project.Id, entries[position].Id, recommendation.Track.Id);
            RecordSetEdit(before);
            RefreshSet();
        }
        else if (!InsertTrack(recommendation.Track, position)) return;

        var remaining = RecommendationList.Items;
        if (remaining.Count > 0) SelectPreviewRow(RecommendationList, remaining[Math.Min(index, remaining.Count - 1)]);
        else SelectPreviewRow(SetList, entries[position]);
    }

    private bool InsertTrack(TrackRecord track, int index)
    {
        if (project == null || track.ProjectId != LocalDatabase.LibraryOwnerId) return false;
        var before = CaptureSet();
        if (!database.AddToSet(project.Id, track.Id, index)) return false;
        RecordSetEdit(before);
        RefreshSet();
        return true;
    }

    private void RemoveTrack(object sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: SetEntry entry } || !entries.Contains(entry)) return;
        var before = CaptureSet();
        database.RemoveFromSet(project.Id, entry.Id);
        RecordSetEdit(before);
        RefreshSet();
    }

    private async void ClearSetlist(object sender, RoutedEventArgs e)
    {
        var currentProject = project;
        if (currentProject == null || entries.Count == 0) return;

        var cancel = new Button { Content = "Cancel", IsDefault = true, IsCancel = true };
        var clear = new Button { Content = "Clear Setlist" };
        var message = new TextBlock
        {
            Text = $"Remove every track from the setlist for “{currentProject.Name}”?",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 480
        };
        var dialog = CreateDialog("Clear Setlist", message, cancel, clear);
        cancel.Click += (_, _) => dialog.Close(false);
        clear.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this) || project?.Id != currentProject.Id) return;

        var before = CaptureSet();
        database.SaveSetOrder(currentProject.Id, []);
        RecordSetEdit(before);
        RefreshSet();
    }

    private void ReorderTrack(int from, int to)
    {
        if (from == to || to < 0 || to >= entries.Count) return;
        var before = CaptureSet();
        var ordered = entries.ToList();
        ordered.RemoveAt(from);
        ordered.Insert(to, entries[from]);
        database.SaveSetOrder(project.Id, ordered);
        RecordSetEdit(before);
        entries.Move(from, to);
        RefreshSummary();
        DrawBpmChart();
        RefreshRecommendations();
    }

    private int[] CaptureSet() => entries.Select(entry => entry.TrackId).ToArray();

    private void RecordSetEdit(int[] snapshot)
    {
        if (!undoHistory.TryGetValue(project.Id, out var history))
            undoHistory[project.Id] = history = new Stack<int[]>();
        history.Push(snapshot);
    }

    private void UndoSetEdit(object sender, RoutedEventArgs e)
    {
        if (project == null || !undoHistory.TryGetValue(project.Id, out var history) || history.Count == 0) return;
        database.RestoreSet(project.Id, history.Peek());
        history.Pop();
        RefreshSet();
    }

    private void UndoKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Z || e.KeyModifiers != KeyModifiers.Control ||
            e.Source is TextBox || !UndoButton.IsEnabled) return;
        UndoSetEdit(sender, e);
        e.Handled = true;
    }

    private void LibraryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Source is Button || e.Key != Key.Enter || LibraryList.SelectedItem is not TrackRecord track) return;
        InsertTrack(track, entries.Count);
        e.Handled = true;
    }

    private void SetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Source is Button || SetList.SelectedItem is not SetEntry) return;
        if (e.Key == Key.Up && e.KeyModifiers == KeyModifiers.Alt) ReorderTrack(SetList.SelectedIndex, SetList.SelectedIndex - 1);
        else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt) ReorderTrack(SetList.SelectedIndex, SetList.SelectedIndex + 1);
        else return;
        e.Handled = true;
    }

    private void SuggestionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Source is Button || e.Key != Key.Enter || RecommendationList.SelectedItem is not Recommendation item) return;
        ApplyRecommendation(item);
        e.Handled = true;
    }

    private void ChartResized(object sender, SizeChangedEventArgs e) => DrawBpmChart();

    private void DrawBpmChart()
    {
        if (BpmChart == null) return;
        var tempos = entries.Select(entry => entry.Track?.Bpm ?? 0).ToArray();
        var known = tempos.Where(bpm => double.IsFinite(bpm) && bpm > 0).ToArray();
        BpmChart.Children.Clear();
        BpmSection.IsVisible = known.Length > 0;
        if (known.Length == 0) return;

        var min = known.Min();
        var max = known.Max();
        BpmRange.Text = min == max ? $"{min:0.##} BPM" : $"{min:0.##}–{max:0.##} BPM";
        const double inset = 5;
        var width = BpmChart.Bounds.Width;
        var height = BpmChart.Bounds.Height;
        if (width <= inset * 2 || height <= inset * 2) return;

        foreach (var y in new[] { inset, height - inset })
            BpmChart.Children.Add(new Line { StartPoint = new Point(0, y), EndPoint = new Point(width, y), Stroke = ChartGridBrush, StrokeThickness = 1 });

        Point? previous = null;
        for (var index = 0; index < tempos.Length; index++)
        {
            var bpm = tempos[index];
            if (!double.IsFinite(bpm) || bpm <= 0)
            {
                previous = null;
                continue;
            }

            var x = tempos.Length == 1 ? width / 2 : inset + index * (width - 2 * inset) / (tempos.Length - 1);
            var y = min == max ? height / 2 : height - inset - (bpm - min) / (max - min) * (height - 2 * inset);
            var point = new Point(x, y);
            if (previous is Point start)
                BpmChart.Children.Add(new Line { StartPoint = start, EndPoint = point, Stroke = BpmBrush, StrokeThickness = 2 });
            var dot = new Ellipse { Width = 6, Height = 6, Fill = BpmBrush };
            Canvas.SetLeft(dot, x - 3);
            Canvas.SetTop(dot, y - 3);
            BpmChart.Children.Add(dot);
            previous = point;
        }
    }

    private void DragHandlePressed(object sender, PointerPressedEventArgs e)
    {
        if (sender is not Control handle || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        dragPress = e;
        dragHandle = handle;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    protected override async void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragPress == null || e.Pointer != dragPress.Pointer || e.Pointer.Captured != dragHandle
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var movement = e.GetPosition(this) - dragPress.GetPosition(this);
        if (Math.Abs(movement.X) < 5 && Math.Abs(movement.Y) < 5) return;

        var press = dragPress;
        var item = dragHandle.DataContext;
        dragPress = null;
        dragHandle = null;
        var data = new DataTransfer();
        if (item is TrackRecord track)
        {
            data.Add(DataTransferItem.Create(LibraryDrag, track));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);
        }
        else if (item is SetEntry entry)
        {
            data.Add(DataTransferItem.Create(SetDrag, entry));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != dragPress?.Pointer) return;
        if (e.Pointer.Captured == dragHandle) e.Pointer.Capture(null);
        dragPress = null;
        dragHandle = null;
    }

    private void SetDragOver(object sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Formats.Contains(SetDrag) ? DragDropEffects.Move
            : e.DataTransfer.Formats.Contains(LibraryDrag) ? DragDropEffects.Copy : DragDropEffects.None;
        DropMarker.IsVisible = e.DragEffects != DragDropEffects.None;
        if (!DropMarker.IsVisible) return;

        var (_, y) = DropPosition(e.GetPosition(SetList).Y);
        Canvas.SetTop(DropMarker, Math.Clamp(y, 0, Math.Max((double)0, SetList.Bounds.Height - 2)));
        DropMarker.Width = SetList.Bounds.Width;
        e.Handled = true;
    }

    private void SetDragLeave(object sender, DragEventArgs e) => DropMarker.IsVisible = false;

    private void SetDrop(object sender, DragEventArgs e)
    {
        DropMarker.IsVisible = false;
        e.DragEffects = DragDropEffects.None;
        var (index, _) = DropPosition(e.GetPosition(SetList).Y);
        if (e.DataTransfer.TryGetValue(LibraryDrag) is { } track && InsertTrack(track, index))
            e.DragEffects = DragDropEffects.Copy;
        else if (e.DataTransfer.TryGetValue(SetDrag) is { } entry && entries.IndexOf(entry) is var from && from >= 0)
        {
            ReorderTrack(from, index > from ? index - 1 : index);
            e.DragEffects = DragDropEffects.Move;
        }
        e.Handled = true;
    }

    private (int Index, double Y) DropPosition(double pointerY)
    {
        var index = 0;
        var bottom = 0.0;
        foreach (var container in Enumerable.OrderBy<Control, int>(SetList.GetRealizedContainers(), SetList.IndexFromContainer))
        {
            if (container.TranslatePoint(default, SetList) is not { } top) continue;
            var current = SetList.IndexFromContainer(container);
            if (pointerY < top.Y + container.Bounds.Height / 2) return (current, top.Y);
            index = current + 1;
            bottom = top.Y + container.Bounds.Height;
        }
        return (index, bottom);
    }

    private Task ShowMessage(string title, string message)
    {
        var close = new Button { Content = "OK", IsDefault = true, IsCancel = true };
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
        var dialog = CreateDialog(title, new ScrollViewer { Content = text, MaxHeight = 340 }, close);
        close.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog(this);
    }

    private static Window CreateDialog(string title, Control body, params Button[] buttons)
    {
        var actions = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8
        };
        actions.Children.AddRange(buttons);
        return new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 340,
            MaxWidth = 550,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Spacing = 16,
                Children = { body, actions }
            }
        };
    }
}
