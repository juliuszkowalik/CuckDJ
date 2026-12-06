using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace CuckDJ;

public sealed partial class MainWindow
{
    private async void ExportM3u(object sender, RoutedEventArgs e)
    {
        if (project == null || entries.Count == 0 || exporting || importingLibrary) return;
        CommitSettings();
        var exportProject = project;
        var snapshot = entries.ToList();
        var fileName = string.Join("_", project.Name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        exporting = true;
        ImportButton.IsEnabled = false;
        RefreshSummary();
        try
        {
            var export = await Task.Run(() => M3u8Exporter.Build(snapshot, path => Path.IsPathFullyQualified(path) && File.Exists(path)));
            if (!IsVisible) return;
            if (project?.Id != exportProject.Id || !entries.SequenceEqual(snapshot))
            {
                StatusText.Text = "The set changed during the file check. Export again to check the latest version.";
                return;
            }
            if (export.MissingPaths.Count > 0 && !await ConfirmExport(export)) return;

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

            await WriteExport(file, export.Content);
            if (IsVisible)
                StatusText.Text = $"Exported “{file.Name}” · {export.ReadyCount} ready · {export.UnavailableCount} unavailable · {export.OmittedCount} omitted";
        }
        catch (Exception exception)
        {
            if (IsVisible) await ShowMessage("Could not export M3U8", exception.Message);
        }
        finally
        {
            exporting = false;
            ImportButton.IsEnabled = true;
            if (IsVisible) RefreshSummary();
        }
    }

    private static async Task WriteExport(IStorageFile file, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        if (file.TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path))
        {
            await WriteLocalExport(path, bytes);
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        if (stream.CanSeek) stream.SetLength(0);
        await stream.WriteAsync(bytes);
    }

    private static async Task WriteLocalExport(string path, byte[] bytes)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path), $".cuckdj-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private async Task<bool> ConfirmExport(M3uExportResult export)
    {
        var repair = new Button { Content = "Fix in Setlist", IsDefault = true };
        var proceed = new Button { Content = "Export Anyway", IsEnabled = export.ReadyCount + export.UnavailableCount > 0 };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var summary = $"{export.ReadyCount} ready · {export.UnavailableCount} unavailable paths kept · {export.OmittedCount} omitted";
        var message = new TextBlock
        {
            Text = summary + "\n\n" + string.Join("\n", export.MissingPaths),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 480
        };
        var dialog = CreateDialog("Review M3U8 Export", new ScrollViewer { Content = message, MaxHeight = 340 },
            repair, proceed, cancel);
        repair.Click += (_, _) => dialog.Close(1);
        proceed.Click += (_, _) => dialog.Close(2);
        cancel.Click += (_, _) => dialog.Close(0);
        var action = await dialog.ShowDialog<int>(this);
        if (action == 1 && entries.FirstOrDefault(entry => entry.Track?.HasLocalAudio != true) is { } entry)
        {
            SetList.SelectedItem = entry;
            SetList.ScrollIntoView(entry);
            SetList.Focus();
        }
        return action == 2;
    }

    private async void RelinkTrack(object sender, RoutedEventArgs e)
    {
        if (project == null || sender is not Control { DataContext: SetEntry { Track: { } track } }) return;
        var projectId = project.Id;
        try
        {
            var previousPath = track.FilePath?.Replace('\\', '/');
            var lastSlash = previousPath?.LastIndexOf('/') ?? -1;
            var previousFolder = lastSlash >= 0 ? previousPath[..(lastSlash + 1)] : null;
            var fileButton = new Button { Content = "Choose File", IsDefault = true };
            var folderButton = new Button { Content = "Choose Folder", IsEnabled = previousFolder != null };
            var cancel = new Button { Content = "Cancel", IsCancel = true };
            var instructions = new TextBlock
            {
                Text = $"Relink “{track.ArtistTitle}”. Choose a file for this track or a folder to repair missing paths under {previousFolder ?? "the original folder"}.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 480
            };
            var dialog = CreateDialog("Relink Audio", instructions, fileButton, folderButton, cancel);
            fileButton.Click += (_, _) => dialog.Close(1);
            folderButton.Click += (_, _) => dialog.Close(2);
            cancel.Click += (_, _) => dialog.Close(0);
            var action = await dialog.ShowDialog<int>(this);
            Dictionary<int, string> paths = [];
            if (action == 1)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose the audio file" });
                if (files.Count == 0) return;
                using var file = files[0];
                if (file.TryGetLocalPath() is { } path && File.Exists(path)) paths.Add(track.Id, path);
            }
            else if (action == 2)
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the replacement folder" });
                if (folders.Count == 0) return;
                using var folder = folders[0];
                if (folder.TryGetLocalPath() is { } newFolder && IsVisible && project?.Id == projectId)
                {
                    var tracks = database.GetTracks(projectId, false, "").Concat(entries.Select(entry => entry.Track))
                        .Where(candidate => candidate != null).DistinctBy(candidate => candidate.Id).ToArray();
                    paths = await Task.Run(() => FindRelinkedPaths(tracks, previousFolder, newFolder));
                }
            }
            else return;

            if (!IsVisible || project?.Id != projectId) return;
            if (paths.Count == 0)
            {
                StatusText.Text = "No matching local audio files found.";
                return;
            }
            database.RelinkTracks(projectId, paths);
            RefreshSet();
            StatusText.Text = $"Relinked {paths.Count} audio {(paths.Count == 1 ? "file" : "files")}.";
        }
        catch (Exception exception)
        {
            if (IsVisible) await ShowMessage("Could not relink audio", exception.Message);
        }
    }

    private static Dictionary<int, string> FindRelinkedPaths(IEnumerable<TrackRecord> tracks, string oldFolder, string newFolder)
    {
        Dictionary<int, string> paths = [];
        var comparison = oldFolder.StartsWith('/') && !oldFolder.StartsWith("//", StringComparison.Ordinal)
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var track in tracks)
        {
            var oldPath = track.FilePath?.Replace('\\', '/');
            if (oldPath?.StartsWith(oldFolder, comparison) != true || track.HasLocalAudio) continue;
            var parts = oldPath[oldFolder.Length..].Split('/');
            if (parts.Any(part => string.IsNullOrEmpty(part) || part == "." || part == ".." ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.IsPathRooted(part))) continue;
            var replacement = Path.Combine(newFolder, Path.Combine(parts));
            if (File.Exists(replacement)) paths[track.Id] = replacement;
        }
        return paths;
    }
}
