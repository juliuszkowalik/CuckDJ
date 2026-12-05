using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private static readonly IBrush EnergyBrush = new SolidColorBrush(Color.Parse("#C3F385"));
    private static readonly IBrush ChartGridBrush = new SolidColorBrush(Color.Parse("#343740"));
    private static readonly FilePickerFileType XmlFile = new("rekordbox XML") { Patterns = ["*.xml"] };
    private static readonly FilePickerFileType M3uFile = new("M3U8 playlist") { Patterns = ["*.m3u8"] };

    private readonly LocalDatabase database;
    private readonly ObservableCollection<ProjectRow> projects;
    private readonly ObservableCollection<SetEntry> entries = [];
    private ProjectRow project;
    private PointerPressedEventArgs dragPress;
    private Control dragHandle;

    public MainWindow() : this(new LocalDatabase())
    {
    }

    internal MainWindow(LocalDatabase database)
    {
        InitializeComponent();
        VersionText.Text = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        this.database = database;
        Closed += (_, _) =>
        {
            StopPreview();
            this.database.Dispose();
        };
        projects = new ObservableCollection<ProjectRow>(database.GetProjects());
        ProjectPicker.ItemsSource = projects;
        SetList.ItemsSource = entries;

        if (projects.Count > 0) ProjectPicker.SelectedIndex = 0;
        else
        {
            RefreshLibrary();
            RefreshSet();
        }
    }

    private async void ImportXml(object sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open rekordbox XML",
                FileTypeFilter = [XmlFile]
            });
            if (files.Count == 0) return;

            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            var library = await Task.Run(() => RekordboxXmlImporter.Parse(stream));
            if (!IsVisible) return;
            var imported = database.ImportProject(System.IO.Path.GetFileNameWithoutExtension(file.Name),
                file.TryGetLocalPath() ?? file.Name, library);
            ShowNewProject(imported);
            StatusText.Text = $"Import complete · Tracks: {library.Tracks.Count} · Playlists: {library.Playlists.Count}";
        }
        catch (Exception exception)
        {
            if (IsVisible) await ShowMessage("Could not import XML", exception.Message);
        }
    }

    private void NewProject(object sender, RoutedEventArgs e)
    {
        if (project == null) return;
        CommitSettings();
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
        if (project?.Id != selected.Id) StopPreview();
        project = selected;
        ShowSettings();
        NoProject.IsVisible = false;
        ProjectPicker.IsVisible = true;
        ProjectSettings.IsVisible = true;
        NewProjectButton.IsVisible = true;
        PlaylistSection.IsVisible = true;
        SearchBox.IsVisible = true;
        PlaylistList.ItemsSource = database.GetPlaylists(project.Id);
        RefreshLibrary();
        RefreshSet();
        StatusText.Text = $"Opened “{project.Name}”.";
    }

    private void ShowSettings()
    {
        ProjectName.Text = project.Name;
        TargetMinutes.Text = project.TargetMinutes.ToString(CultureInfo.InvariantCulture);
        BpmLimit.Text = project.BpmLimit.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private void SaveSettings(object sender, RoutedEventArgs e) => CommitSettings();

    private void SettingsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitSettings();
        e.Handled = true;
    }

    private void CommitSettings()
    {
        if (project == null) return;
        var name = ProjectName.Text?.Trim();
        if (string.IsNullOrEmpty(name)) name = project.Name;
        if (!int.TryParse((string)TargetMinutes.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes)
            || minutes is < 1 or > 1440)
            minutes = project.TargetMinutes;

        var bpm = project.BpmLimit;
        var shownLimit = bpm.ToString("0.#", CultureInfo.InvariantCulture);
        var inputLimit = BpmLimit.Text?.Replace(',', '.');
        if (inputLimit != shownLimit && double.TryParse((string)inputLimit, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed) && parsed is >= 0 and <= 300)
            bpm = Math.Round(parsed, 1);

        var changed = name != project.Name || minutes != project.TargetMinutes || bpm != project.BpmLimit;
        project.Name = name;
        project.TargetMinutes = minutes;
        project.BpmLimit = bpm;
        ShowSettings();
        if (!changed) return;

        database.SaveProject(project);
        RefreshSummary();
        RefreshRecommendations();
    }

    private void PlaylistChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: PlaylistRow playlist } checkbox || playlist.ProjectId != project?.Id)
            return;
        playlist.Selected = checkbox.IsChecked == true;
        database.SavePlaylist(playlist);
        RefreshLibrary();
        RefreshRecommendations();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (project != null) RefreshLibrary();
    }

    private void RefreshLibrary()
    {
        var tracks = project == null ? [] : database.GetTracks(project.Id, true, SearchBox.Text);
        LibraryList.ItemsSource = tracks;
        LibraryCount.Text = project == null ? "" : tracks.Count.ToString(CultureInfo.CurrentCulture);
        EmptyLibrary.IsVisible = tracks.Count == 0;
        EmptyLibrary.Text = project == null ? "Open a rekordbox XML export to add your library."
            : string.IsNullOrWhiteSpace(SearchBox.Text) ? "Select a playlist that contains tracks."
            : "No tracks match your search.";
    }

    private void RefreshSet()
    {
        entries.Clear();
        if (project != null)
            foreach (var entry in database.GetSetEntries(project.Id)) entries.Add(entry);

        RefreshSummary();
        DrawEnergyChart();
        RefreshRecommendations();
    }

    private void RefreshSummary()
    {
        var seconds = entries.Sum(entry => (long)(entry.Track?.DurationSeconds ?? 0));
        SetSummary.Text = project == null ? "" : $"{entries.Count} · {TimeLabel(seconds)} / {TimeLabel(project.TargetMinutes * 60L)}";
        EmptySet.IsVisible = entries.Count == 0;
        EmptySet.Text = project == null ? "No tracks in the setlist." : "Add your first track from the library.";
        EnergySection.IsVisible = entries.Count > 0;
        ExportButton.IsEnabled = entries.Count > 0;
        ClearSetButton.IsEnabled = entries.Count > 0;
    }

    private static string TimeLabel(long seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60:00}:{seconds % 60:00}";

    private void RefreshRecommendations()
    {
        RecommendationPanel.IsVisible = entries.Count > 0;
        if (project == null || entries.Count == 0)
        {
            RecommendationList.ItemsSource = null;
            return;
        }

        var candidates = database.GetTracks(project.Id, true, "");
        var recommendations = RecommendationEngine.Recommend(candidates, entries, project.BpmLimit, project.TargetMinutes);
        RecommendationList.ItemsSource = recommendations;
        var last = entries[^1].Track;
        var elapsed = entries.Sum(entry => (double)(entry.Track?.DurationSeconds ?? 0));
        var energy = RecommendationEngine.EnergyTarget(elapsed / Math.Max(60, project.TargetMinutes * 60.0));
        RecommendationHint.Text = last == null || last.Bpm <= 0 || string.IsNullOrWhiteSpace(last.Camelot)
            ? "The last track has no BPM or recognized key."
            : recommendations.Count == 0
                ? "No matching tracks. Check the selected playlists and the BPM limit."
                : $"Target energy for the next track · {energy}/10";
    }

    private void AddTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackRecord track }) InsertTrack(track, entries.Count);
    }

    private void AddRecommendedTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: Recommendation recommendation }) InsertTrack(recommendation.Track, entries.Count);
    }

    private bool InsertTrack(TrackRecord track, int index)
    {
        if (track.ProjectId != project?.Id) return false;
        if (!database.AddToSet(project.Id, track.Id, index))
        {
            StatusText.Text = "This track is already in the setlist.";
            return false;
        }
        RefreshSet();
        StatusText.Text = $"Added “{track.Title}”.";
        return true;
    }

    private void RemoveTrack(object sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: SetEntry entry } || !entries.Contains(entry)) return;
        database.RemoveFromSet(project.Id, entry.Id);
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

        database.SaveSetOrder(currentProject.Id, []);
        RefreshSet();
        StatusText.Text = "Setlist cleared.";
    }

    private void MoveUp(object sender, RoutedEventArgs e) => MoveTrack(sender, -1);
    private void MoveDown(object sender, RoutedEventArgs e) => MoveTrack(sender, 1);

    private void MoveTrack(object sender, int offset)
    {
        if (sender is not Control { DataContext: SetEntry entry }) return;
        var index = entries.IndexOf(entry);
        if (index >= 0) ReorderTrack(index, index + offset);
    }

    private void ReorderTrack(int from, int to)
    {
        if (from == to || to < 0 || to >= entries.Count) return;
        var ordered = entries.ToList();
        ordered.RemoveAt(from);
        ordered.Insert(to, entries[from]);
        database.SaveSetOrder(project.Id, ordered);
        entries.Move(from, to);
        DrawEnergyChart();
        RefreshRecommendations();
    }

    private async void ReplaceTrack(object sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: SetEntry entry } || !entries.Contains(entry)) return;
        var choices = database.GetTracks(project.Id, true, "")
            .Where(track => !entries.Any(existing => LocalDatabase.IsDuplicate(existing.Track, track))).ToList();
        if (choices.Count == 0)
        {
            StatusText.Text = "No replacement tracks are available.";
            return;
        }

        var picker = new ComboBox
        {
            ItemsSource = choices.Select(track => track.ArtistTitle).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        var replace = new Button { Content = "Replace", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var dialog = CreateDialog("Replace Track", picker, replace, cancel);
        replace.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        if (await dialog.ShowDialog<bool>(this) && picker.SelectedIndex >= 0 && entries.Contains(entry))
        {
            database.ReplaceInSet(project.Id, entry.Id, choices[picker.SelectedIndex].Id);
            RefreshSet();
        }
    }

    private void EnergyChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (sender is not Slider { DataContext: SetEntry entry } slider || !entries.Contains(entry)
            || !slider.IsLoaded) return;
        var energy = (int)Math.Round(e.NewValue);
        if (entry.Energy == energy) return;
        entry.Energy = energy;
        database.SaveEntry(entry);
        DrawEnergyChart();
        RefreshRecommendations();
    }

    private void ChartResized(object sender, SizeChangedEventArgs e) => DrawEnergyChart();

    private void DrawEnergyChart()
    {
        if (EnergyChart == null) return;
        var width = EnergyChart.Bounds.Width;
        var height = EnergyChart.Bounds.Height;
        if (width <= 10 || height <= 8) return;
        EnergyChart.Children.Clear();
        double Y(int energy) => height - 4 - (Math.Clamp(energy, 1, 10) - 1) / 9.0 * (height - 8);

        for (var level = 1; level <= 10; level += 3)
            EnergyChart.Children.Add(new Line { StartPoint = new Point(0, Y(level)), EndPoint = new Point(width, Y(level)), Stroke = ChartGridBrush, StrokeThickness = 1 });
        if (entries.Count == 0) return;
        var line = new Polyline { Stroke = EnergyBrush, StrokeThickness = 2 };
        EnergyChart.Children.Add(line);
        for (var index = 0; index < entries.Count; index++)
        {
            var x = entries.Count == 1 ? width / 2 : 5 + index * (width - 10) / (entries.Count - 1);
            var y = Y(entries[index].Energy);
            line.Points.Add(new Point(x, y));
            var dot = new Ellipse { Width = 6, Height = 6, Fill = EnergyBrush };
            Canvas.SetLeft(dot, x - 3);
            Canvas.SetTop(dot, y - 3);
            EnergyChart.Children.Add(dot);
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

    private async void ExportM3u(object sender, RoutedEventArgs e)
    {
        if (project == null || entries.Count == 0) return;
        CommitSettings();
        var snapshot = entries.ToList();
        var fileName = string.Join("_", project.Name.Split(System.IO.Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        try
        {
            var selection = await StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
            {
                Title = "Export M3U8",
                DefaultExtension = "m3u8",
                SuggestedFileName = fileName.Length == 0 ? "Setlist" : fileName,
                FileTypeChoices = [M3uFile],
                ShowOverwritePrompt = true
            });
            using var file = selection.File;
            if (file == null) return;

            var export = await Task.Run(() => M3u8Exporter.Build(snapshot, File.Exists));
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(export.Content));
            }
            if (!IsVisible) return;
            StatusText.Text = $"Exported “{file.Name}” · Tracks: {snapshot.Count}";
            if (export.MissingPaths.Count > 0)
            {
                var preview = string.Join("\n", export.MissingPaths.Take(12));
                if (export.MissingPaths.Count > 12) preview += $"\n… and {export.MissingPaths.Count - 12} more.";
                await ShowMessage("Unavailable Track Paths", preview);
            }
        }
        catch (Exception exception)
        {
            if (IsVisible) await ShowMessage("Could not export M3U8", exception.Message);
        }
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
