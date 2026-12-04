using System.Globalization;
using SQLite;

namespace CuckDJ
{
    public sealed class LocalDatabase : IDisposable
    {
        private readonly SQLiteConnection connection;

        public LocalDatabase()
            : this(GetDefaultPath())
        {
        }

        private static string GetDefaultPath()
        {
            const string databaseName = "vibesetlist.sqlite3";
            var dataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var folder = Path.Combine(dataDirectory, "CuckDJ");
            var path = Path.Combine(folder, databaseName);
            var previousPath = Path.Combine(dataDirectory, "VibeSetlistCreator", databaseName);
            if (!File.Exists(path) && File.Exists(previousPath)) return previousPath;

            Directory.CreateDirectory(folder);
            return path;
        }

        public LocalDatabase(string path)
        {
            connection = new SQLiteConnection(path);
            connection.CreateTable<ProjectRow>();
            connection.CreateTable<PlaylistRow>();
            connection.CreateTable<TrackRecord>();
            connection.CreateTable<PlaylistTrackRow>();
            connection.CreateTable<SetEntry>();
            connection.Execute("CREATE UNIQUE INDEX IF NOT EXISTS SetProjectTrack ON SetEntries(ProjectId, TrackId)");
            connection.Execute("CREATE INDEX IF NOT EXISTS SetProjectPosition ON SetEntries(ProjectId, Position)");
            connection.Execute("CREATE INDEX IF NOT EXISTS TracksProject ON Tracks(ProjectId)");
            connection.Execute("CREATE INDEX IF NOT EXISTS MembershipPlaylist ON PlaylistTracks(PlaylistId)");
        }

        public void Dispose() { connection.Dispose(); }

        public List<ProjectRow> GetProjects()
        {
            return connection.Table<ProjectRow>().OrderByDescending(p => p.Id).ToList();
        }

        public ProjectRow GetProject(int id)
        {
            return connection.Find<ProjectRow>(id);
        }

        public ProjectRow CreateProject(string name, ProjectRow source)
        {
            var project = NewProject(name, source.SourceFile);
            project.TargetMinutes = source.TargetMinutes;
            project.BpmLimit = source.BpmLimit;
            connection.RunInTransaction(() =>
            {
                connection.Insert(project);
                connection.Execute(@"INSERT INTO Tracks (ProjectId, SourceKey, Title, Artist, Bpm, Tonality, Camelot, Genre, DurationSeconds, FilePath, Energy)
                    SELECT ?, SourceKey, Title, Artist, Bpm, Tonality, Camelot, Genre, DurationSeconds, FilePath, Energy FROM Tracks WHERE ProjectId = ?", project.Id, source.Id);
                connection.Execute(@"INSERT INTO Playlists (ProjectId, SourceKey, Name, Selected)
                    SELECT ?, SourceKey, Name, Selected FROM Playlists WHERE ProjectId = ?", project.Id, source.Id);
                connection.Execute(@"INSERT INTO PlaylistTracks (ProjectId, PlaylistId, TrackId)
                    SELECT ?, newPlaylist.Id, newTrack.Id FROM PlaylistTracks m
                    JOIN Playlists oldPlaylist ON oldPlaylist.Id = m.PlaylistId
                    JOIN Tracks oldTrack ON oldTrack.Id = m.TrackId
                    JOIN Playlists newPlaylist ON newPlaylist.ProjectId = ? AND newPlaylist.SourceKey = oldPlaylist.SourceKey
                    JOIN Tracks newTrack ON newTrack.ProjectId = ? AND newTrack.SourceKey = oldTrack.SourceKey
                    WHERE m.ProjectId = ?", project.Id, project.Id, project.Id, source.Id);
            });
            return project;
        }

        public ProjectRow ImportProject(string name, string sourceFile, ImportedLibrary library)
        {
            var project = NewProject(name, sourceFile);
            connection.RunInTransaction(() =>
            {
                connection.Insert(project);
                var bySourceKey = new Dictionary<string, int>();
                foreach (var track in library.Tracks)
                {
                    track.ProjectId = project.Id;
                    connection.Insert(track);
                    bySourceKey[track.SourceKey] = track.Id;
                }
                foreach (var playlist in library.Playlists)
                {
                    var row = new PlaylistRow
                    {
                        ProjectId = project.Id,
                        SourceKey = playlist.SourceKey,
                        Name = playlist.Name,
                        Selected = true
                    };
                    connection.Insert(row);
                    foreach (var sourceTrackKey in playlist.TrackKeys.Distinct())
                    {
                        int trackId;
                        if (!bySourceKey.TryGetValue(sourceTrackKey, out trackId)) continue;
                        connection.Insert(new PlaylistTrackRow { ProjectId = project.Id, PlaylistId = row.Id, TrackId = trackId });
                    }
                }
            });
            return project;
        }

        public List<PlaylistRow> GetPlaylists(int projectId)
        {
            return connection.Table<PlaylistRow>().Where(p => p.ProjectId == projectId).OrderBy(p => p.Name).ToList();
        }

        public void SavePlaylist(PlaylistRow playlist) { connection.Update(playlist); }

        public List<TrackRecord> GetTracks(int projectId, bool selectedPlaylistsOnly, string filter)
        {
            var needle = "%" + (filter ?? "").Trim() + "%";
            const string textMatch = " AND (t.Title LIKE ? OR t.Artist LIKE ? OR t.Genre LIKE ?)";
            string sql;
            if (selectedPlaylistsOnly)
                sql = "SELECT DISTINCT t.* FROM Tracks t JOIN PlaylistTracks m ON m.TrackId = t.Id JOIN Playlists p ON p.Id = m.PlaylistId " +
                    "WHERE t.ProjectId = ? AND p.Selected = 1" + (String.IsNullOrWhiteSpace(filter) ? "" : textMatch) + " ORDER BY t.Title COLLATE NOCASE";
            else
                sql = "SELECT t.* FROM Tracks t WHERE t.ProjectId = ?" + (String.IsNullOrWhiteSpace(filter) ? "" : textMatch) + " ORDER BY t.Title COLLATE NOCASE";
            return String.IsNullOrWhiteSpace(filter)
                ? connection.Query<TrackRecord>(sql, projectId)
                : connection.Query<TrackRecord>(sql, projectId, needle, needle, needle);
        }

        public TrackRecord GetTrack(int id) { return connection.Find<TrackRecord>(id); }

        public List<SetEntry> GetSetEntries(int projectId)
        {
            var entries = connection.Table<SetEntry>().Where(e => e.ProjectId == projectId).OrderBy(e => e.Position).ToList();
            var tracks = connection.Query<TrackRecord>("SELECT t.* FROM Tracks t JOIN SetEntries s ON s.TrackId = t.Id WHERE s.ProjectId = ?", projectId)
                .ToDictionary(t => t.Id);
            foreach (var entry in entries)
            {
                TrackRecord track;
                if (tracks.TryGetValue(entry.TrackId, out track)) entry.Track = track;
            }
            return entries;
        }

        public bool AddToSet(int projectId, int trackId, int position)
        {
            var existing = GetSetEntries(projectId);
            var track = GetTrack(trackId);
            if (track == null || track.ProjectId != projectId || existing.Any(e => IsDuplicate(e.Track, track))) return false;
            var insertAt = position < 0 || position > existing.Count ? existing.Count : position;
            existing.Insert(insertAt, new SetEntry { ProjectId = projectId, TrackId = trackId, Energy = track.Energy });
            WriteSetOrder(projectId, existing);
            return true;
        }

        public void RemoveFromSet(int projectId, int entryId)
        {
            var entries = connection.Table<SetEntry>().Where(e => e.ProjectId == projectId).OrderBy(e => e.Position).ToList();
            entries.RemoveAll(e => e.Id == entryId);
            WriteSetOrder(projectId, entries);
        }

        public void ReplaceInSet(int projectId, int entryId, int trackId)
        {
            var entries = GetSetEntries(projectId);
            var entry = entries.FirstOrDefault(e => e.Id == entryId);
            var track = GetTrack(trackId);
            if (entry == null || track == null || track.ProjectId != projectId ||
                entries.Any(e => e.Id != entryId && IsDuplicate(e.Track, track))) return;
            entry.TrackId = trackId;
            entry.Energy = track.Energy;
            WriteSetOrder(projectId, entries);
        }

        public void SaveSetOrder(int projectId, IList<SetEntry> entries) { WriteSetOrder(projectId, entries); }
        public void SaveEntry(SetEntry entry)
        {
            connection.RunInTransaction(() =>
            {
                connection.Execute("UPDATE SetEntries SET Energy = ? WHERE Id = ?", entry.Energy, entry.Id);
                connection.Execute("UPDATE Tracks SET Energy = ? WHERE Id = ?", entry.Energy, entry.TrackId);
            });
        }

        public static bool IsDuplicate(TrackRecord first, TrackRecord second)
        {
            return first != null && (first.Id == second.Id || (!String.IsNullOrWhiteSpace(first.FilePath) &&
                TrackRecord.FilePathComparer.Equals(first.FilePath, second.FilePath)));
        }

        public void SaveProject(ProjectRow project)
        {
            connection.Update(project);
        }

        private void WriteSetOrder(int projectId, IList<SetEntry> entries)
        {
            connection.RunInTransaction(() =>
            {
                for (var index = 0; index < entries.Count; index++)
                {
                    var entry = entries[index];
                    entry.ProjectId = projectId;
                    entry.Position = index + 1;
                    if (entry.Id == 0) connection.Insert(entry);
                    else connection.Update(entry);
                }
                var keep = new HashSet<int>(entries.Select(e => e.Id));
                var all = connection.Table<SetEntry>().Where(e => e.ProjectId == projectId).ToList();
                foreach (var removed in all.Where(e => !keep.Contains(e.Id))) connection.Delete(removed);
            });
        }

        private static ProjectRow NewProject(string name, string sourceFile)
        {
            return new ProjectRow
            {
                Name = String.IsNullOrWhiteSpace(name) ? "Nowy set" : name.Trim(),
                SourceFile = sourceFile,
                TargetMinutes = 60,
                BpmLimit = 8,
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            };
        }
    }
}
