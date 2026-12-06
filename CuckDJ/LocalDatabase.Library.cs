namespace CuckDJ;

public sealed partial class LocalDatabase
{
    // Older builds stored a copy of the collection under each positive project ID.
    // The shared collection uses owner 0 so existing track and playlist IDs can be retained.
    internal const int LibraryOwnerId = 0;

    internal bool HasLibrary => connection.ExecuteScalar<bool>(
        "SELECT EXISTS(SELECT 1 FROM Tracks WHERE ProjectId = 0 AND COALESCE(Retired, 0) = 0)");

    internal int ImportLibrary(ImportedLibrary library, IEnumerable<int> undoTrackIds)
    {
        var retainedSetTracks = 0;
        connection.RunInTransaction(() =>
        {
            var existing = connection.Table<TrackRecord>().Where(track => track.ProjectId == 0).ToList();
            var paths = existing.Where(track => !string.IsNullOrWhiteSpace(track.FilePath))
                .ToLookup(track => track.FilePath, TrackRecord.FilePathComparer);
            var sourceKeys = existing.ToLookup(track => track.SourceKey, StringComparer.Ordinal);
            var activeIds = new HashSet<int>();
            var bySourceKey = new Dictionary<string, int>(StringComparer.Ordinal);
            var usedBySets = connection.QueryScalars<int>("SELECT DISTINCT TrackId FROM SetEntries").ToHashSet();
            var kept = usedBySets.ToHashSet();
            kept.UnionWith(undoTrackIds);

            foreach (var track in library.Tracks)
            {
                var matchingPaths = paths[track.FilePath].Where(old => !activeIds.Contains(old.Id)).Take(2).ToArray();
                var matchingKeys = sourceKeys[track.SourceKey].Where(old => !activeIds.Contains(old.Id) &&
                    string.Equals(old.Title, track.Title, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(old.Artist, track.Artist, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                var match = matchingPaths.Length == 1 ? matchingPaths[0] : matchingKeys.Length == 1 ? matchingKeys[0] : null;
                track.ProjectId = LibraryOwnerId;
                track.Retired = false;
                if (match == null)
                {
                    track.Id = 0;
                    connection.Insert(track);
                }
                else
                {
                    track.Id = match.Id;
                    if (!TrackRecord.FilePathComparer.Equals(track.FilePath, match.FilePath) &&
                        !track.HasLocalAudio && match.HasLocalAudio)
                        track.FilePath = match.FilePath;
                    connection.Update(track);
                }
                activeIds.Add(track.Id);
                bySourceKey.Add(track.SourceKey, track.Id);
            }

            ReplaceLibraryPlaylists(library.Playlists, bySourceKey);
            foreach (var old in existing.Where(track => !activeIds.Contains(track.Id)))
            {
                if (!kept.Contains(old.Id)) connection.Delete(old);
                else
                {
                    connection.Execute("UPDATE Tracks SET Retired = 1 WHERE Id = ?", old.Id);
                    if (usedBySets.Contains(old.Id)) retainedSetTracks++;
                }
            }
        });
        return retainedSetTracks;
    }

    private void ReplaceLibraryPlaylists(IEnumerable<ImportedPlaylist> imported, Dictionary<string, int> trackIds)
    {
        var existing = connection.Table<PlaylistRow>().Where(playlist => playlist.ProjectId == 0)
            .OrderBy(playlist => playlist.Id).ToList();
        var byName = existing.GroupBy(playlist => playlist.Name ?? "")
            .ToDictionary(group => group.Key, group => new Queue<PlaylistRow>(group));
        var retainedIds = new HashSet<int>();
        connection.Execute("DELETE FROM PlaylistTracks WHERE ProjectId = 0");
        foreach (var playlist in imported)
        {
            var existingRows = byName.GetValueOrDefault(playlist.Name);
            if (existingRows != null && existingRows.TryDequeue(out var row))
            {
                retainedIds.Add(row.Id);
                row.SourceKey = playlist.SourceKey;
                connection.Update(row);
            }
            else
            {
                row = new PlaylistRow { SourceKey = playlist.SourceKey, Name = playlist.Name, Selected = true };
                connection.Insert(row);
            }
            foreach (var key in playlist.TrackKeys.Distinct())
                if (trackIds.TryGetValue(key, out var trackId))
                    connection.Insert(new PlaylistTrackRow { PlaylistId = row.Id, TrackId = trackId });
        }

        foreach (var old in existing.Where(playlist => !retainedIds.Contains(playlist.Id)))
        {
            connection.Execute("DELETE FROM ProjectPlaylistSelections WHERE PlaylistId = ?", old.Id);
            connection.Delete(old);
        }
    }

    private void MigrateProjectLibraries()
    {
        if (!connection.ExecuteScalar<bool>(@"SELECT EXISTS(SELECT 1 FROM Tracks WHERE ProjectId > 0)
            OR EXISTS(SELECT 1 FROM Playlists WHERE ProjectId > 0)")) return;

        connection.RunInTransaction(() =>
        {
            var projects = GetProjects().ToDictionary(project => project.Id);
            var trackIds = MigrateLibraryTracks(projects);
            var playlistIds = MigrateLibraryPlaylists(projects);
            var memberships = connection.Table<PlaylistTrackRow>().Where(row => row.ProjectId > 0).ToList();
            var sharedMemberships = new HashSet<(int PlaylistId, int TrackId)>();
            foreach (var row in memberships)
                if (playlistIds.TryGetValue(row.PlaylistId, out var playlistId) &&
                    trackIds.TryGetValue(row.TrackId, out var trackId) && sharedMemberships.Add((playlistId, trackId)))
                    connection.Insert(new PlaylistTrackRow { PlaylistId = playlistId, TrackId = trackId });

            connection.Execute("DELETE FROM PlaylistTracks WHERE ProjectId > 0");
            connection.Execute("DELETE FROM Playlists WHERE ProjectId > 0");
            connection.Execute("DELETE FROM Tracks WHERE ProjectId > 0");
        });
    }

    private Dictionary<int, int> MigrateLibraryTracks(Dictionary<int, ProjectRow> projects)
    {
        var tracks = connection.Table<TrackRecord>().Where(track => track.ProjectId > 0).OrderBy(track => track.Id).ToList();
        var tracksByIdentity = new Dictionary<(string Path, string Source, string Key, string Title, string Artist), List<TrackRecord>>();
        var trackIds = new Dictionary<int, int>(tracks.Count);
        foreach (var projectTracks in tracks.GroupBy(track => track.ProjectId).OrderByDescending(group => group.Key))
        {
            var source = NormalizeLibraryPath(projects.GetValueOrDefault(projectTracks.Key)?.SourceFile);
            var occurrences = new Dictionary<(string Path, string Source, string Key, string Title, string Artist), int>();
            foreach (var track in projectTracks)
            {
                var path = NormalizeLibraryPath(track.FilePath);
                (string Path, string Source, string Key, string Title, string Artist) identity =
                    path != null ? (path, null, null, null, null)
                    : source != null && !string.IsNullOrWhiteSpace(track.SourceKey)
                        ? (null, source, track.SourceKey, track.Title, track.Artist)
                        : (null, null, track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), null, null);
                var occurrence = occurrences.GetValueOrDefault(identity);
                occurrences[identity] = occurrence + 1;
                if (!tracksByIdentity.TryGetValue(identity, out var shared))
                    tracksByIdentity[identity] = shared = [];
                if (occurrence == shared.Count)
                {
                    connection.Execute("UPDATE Tracks SET ProjectId = 0 WHERE Id = ?", track.Id);
                    shared.Add(track);
                    trackIds.Add(track.Id, track.Id);
                    continue;
                }

                var match = shared[occurrence];
                if (match.Retired && !track.Retired)
                {
                    connection.Execute("UPDATE Tracks SET Retired = 0 WHERE Id = ?", match.Id);
                    match.Retired = false;
                }
                trackIds.Add(track.Id, match.Id);
                connection.Execute(@"UPDATE SetEntries SET TrackId = ? WHERE TrackId = ? AND NOT EXISTS (
                    SELECT 1 FROM SetEntries other WHERE other.ProjectId = SetEntries.ProjectId AND other.TrackId = ?)",
                    match.Id, track.Id, match.Id);
                // Preserve both entries if a legacy set already referenced both copies.
                connection.Execute(@"UPDATE Tracks SET ProjectId = 0, Retired = 1 WHERE Id = ?
                    AND EXISTS (SELECT 1 FROM SetEntries WHERE TrackId = Tracks.Id)", track.Id);
            }
        }
        return trackIds;
    }

    private Dictionary<int, int> MigrateLibraryPlaylists(Dictionary<int, ProjectRow> projects)
    {
        var playlists = connection.Table<PlaylistRow>().Where(playlist => playlist.ProjectId > 0)
            .OrderBy(playlist => playlist.Id).ToList();
        var shared = new Dictionary<(string Name, int Occurrence), int>();
        var playlistIds = new Dictionary<int, int>(playlists.Count);
        foreach (var projectPlaylists in playlists.GroupBy(playlist => playlist.ProjectId))
        {
            var occurrences = new Dictionary<string, int>();
            foreach (var playlist in projectPlaylists)
            {
                var name = playlist.Name ?? "";
                var occurrence = occurrences.GetValueOrDefault(name);
                occurrences[name] = occurrence + 1;
                var identity = (name, occurrence);
                if (!shared.TryGetValue(identity, out var id))
                {
                    id = shared[identity] = playlist.Id;
                    connection.Execute("UPDATE Playlists SET ProjectId = 0, Selected = 1 WHERE Id = ?", id);
                }
                playlistIds.Add(playlist.Id, id);
                connection.Execute(@"INSERT OR REPLACE INTO ProjectPlaylistSelections (ProjectId, PlaylistId, Selected)
                    VALUES (?, ?, ?)", playlist.ProjectId, id, playlist.Selected);
            }
        }
        foreach (var project in projects.Values.Where(project => !project.UseEntireLibrary))
            connection.Execute(@"INSERT OR IGNORE INTO ProjectPlaylistSelections (ProjectId, PlaylistId, Selected)
                SELECT ?, Id, 0 FROM Playlists WHERE ProjectId = 0", project.Id);
        return playlistIds;
    }

    private static string NormalizeLibraryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    }
}
