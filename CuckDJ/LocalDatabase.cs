using System.Globalization;
using SQLite;

namespace CuckDJ
{
    public sealed partial class LocalDatabase : IDisposable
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
            connection.CreateTable<AudioOutputSettings>();
            connection.Execute("CREATE UNIQUE INDEX IF NOT EXISTS SetProjectTrack ON SetEntries(ProjectId, TrackId)");
            connection.Execute("CREATE INDEX IF NOT EXISTS SetProjectPosition ON SetEntries(ProjectId, Position)");
            connection.Execute("CREATE INDEX IF NOT EXISTS TracksProject ON Tracks(ProjectId)");
            connection.Execute("CREATE INDEX IF NOT EXISTS MembershipPlaylist ON PlaylistTracks(PlaylistId)");
            connection.Execute("CREATE INDEX IF NOT EXISTS MembershipTrack ON PlaylistTracks(TrackId)");
            connection.Execute(@"CREATE TABLE IF NOT EXISTS ProjectPlaylistSelections (
                ProjectId INTEGER NOT NULL, PlaylistId INTEGER NOT NULL, Selected INTEGER NOT NULL,
                PRIMARY KEY (ProjectId, PlaylistId))");
            MigrateProjectLibraries();
        }

        public void Dispose() { connection.Dispose(); }

        internal AudioOutputSettings GetAudioOutputSettings() =>
            connection.Find<AudioOutputSettings>(1) ?? new AudioOutputSettings();

        internal void SaveAudioOutputSettings(AudioOutputSettings settings) => connection.InsertOrReplace(settings);

        public List<ProjectRow> GetProjects()
        {
            return connection.Table<ProjectRow>().OrderByDescending(p => p.Id).ToList();
        }

        public ProjectRow GetProject(int id)
        {
            return connection.Find<ProjectRow>(id);
        }

        internal void RenameProject(ProjectRow project, string name)
        {
            connection.Execute("UPDATE Projects SET Name = ? WHERE Id = ?", name, project.Id);
            project.Name = name;
        }

        internal void DeleteProject(int projectId)
        {
            connection.RunInTransaction(() =>
            {
                connection.Execute("DELETE FROM SetEntries WHERE ProjectId = ?", projectId);
                connection.Execute("DELETE FROM ProjectPlaylistSelections WHERE ProjectId = ?", projectId);
                connection.Delete<ProjectRow>(projectId);
            });
        }

        public ProjectRow CreateProject(string name, ProjectRow source)
        {
            var project = new ProjectRow
            {
                Name = string.IsNullOrWhiteSpace(name) ? "New Set" : name.Trim(),
                BpmLimit = source?.BpmLimit ?? 8,
                MinBpmChange = source?.MinBpmChange,
                MaxBpmChange = source?.MaxBpmChange,
                PreferGrowingBpm = source?.GrowBpm,
                TempoWeight = source?.TempoWeight,
                CamelotWeight = source?.CamelotWeight,
                GenreWeight = source?.GenreWeight,
                UseEntireLibrary = source?.UseEntireLibrary ?? true,
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            };
            connection.RunInTransaction(() =>
            {
                connection.Insert(project);
                if (source != null)
                    connection.Execute(@"INSERT INTO ProjectPlaylistSelections (ProjectId, PlaylistId, Selected)
                        SELECT ?, PlaylistId, Selected FROM ProjectPlaylistSelections WHERE ProjectId = ?", project.Id, source.Id);
            });
            return project;
        }

        public List<PlaylistRow> GetPlaylists(int projectId)
        {
            return connection.Query<PlaylistRow>(@"SELECT p.Id, ? AS ProjectId, p.SourceKey, p.Name,
                COALESCE(s.Selected, 1) AS Selected
                FROM Playlists p LEFT JOIN ProjectPlaylistSelections s ON s.PlaylistId = p.Id AND s.ProjectId = ?
                WHERE p.ProjectId = 0 ORDER BY p.Name", projectId, projectId);
        }

        public void SavePlaylist(PlaylistRow playlist)
        {
            connection.Execute(@"INSERT OR REPLACE INTO ProjectPlaylistSelections (ProjectId, PlaylistId, Selected)
                VALUES (?, ?, ?)", playlist.ProjectId, playlist.Id, playlist.Selected);
        }

        internal void SavePlaylistScope(ProjectRow project, bool selected)
        {
            connection.RunInTransaction(() =>
            {
                connection.Execute(@"INSERT OR REPLACE INTO ProjectPlaylistSelections (ProjectId, PlaylistId, Selected)
                    SELECT ?, Id, ? FROM Playlists WHERE ProjectId = 0", project.Id, selected);
                connection.Execute("UPDATE Projects SET UseEntireLibrary = ? WHERE Id = ?", selected, project.Id);
            });
            project.UseEntireLibrary = selected;
        }

        public List<TrackRecord> GetTracks(int projectId, bool selectedPlaylistsOnly, string filter)
        {
            var needle = "%" + (filter ?? "").Trim() + "%";
            const string textMatch = " AND (t.Title LIKE ? OR t.Artist LIKE ? OR t.Genre LIKE ? OR t.Camelot = ? COLLATE NOCASE)";
            var sql = "SELECT t.* FROM Tracks t WHERE t.ProjectId = 0 AND COALESCE(t.Retired, 0) = 0";
            var args = new List<object>();
            if (selectedPlaylistsOnly)
            {
                sql += @" AND EXISTS (SELECT 1 FROM PlaylistTracks m
                    LEFT JOIN ProjectPlaylistSelections s ON s.PlaylistId = m.PlaylistId AND s.ProjectId = ?
                    WHERE m.TrackId = t.Id AND m.ProjectId = 0 AND COALESCE(s.Selected, 1) = 1)";
                args.Add(projectId);
            }
            if (!string.IsNullOrWhiteSpace(filter))
            {
                sql += textMatch;
                args.AddRange([needle, needle, needle, filter.Trim()]);
            }
            return connection.Query<TrackRecord>(sql + " ORDER BY t.Title COLLATE NOCASE", args.ToArray());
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
            if (projectId <= 0 || GetProject(projectId) == null || track is not { ProjectId: 0, Retired: false } ||
                existing.Any(e => IsDuplicate(e.Track, track))) return false;
            var insertAt = position < 0 || position > existing.Count ? existing.Count : position;
            existing.Insert(insertAt, new SetEntry { ProjectId = projectId, TrackId = trackId });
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
            if (entry == null || track is not { ProjectId: 0, Retired: false } ||
                entries.Any(e => e.Id != entryId && IsDuplicate(e.Track, track))) return;
            entry.TrackId = trackId;
            WriteSetOrder(projectId, entries);
        }

        public void SaveSetOrder(int projectId, IList<SetEntry> entries) { WriteSetOrder(projectId, entries); }

        internal void RestoreSet(int projectId, IEnumerable<int> trackIds)
        {
            var current = GetSetEntries(projectId).ToDictionary(entry => entry.TrackId);
            var restored = trackIds.Select(id => current.GetValueOrDefault(id) ??
                new SetEntry { ProjectId = projectId, TrackId = id }).ToList();
            WriteSetOrder(projectId, restored);
        }

        internal void RelinkTracks(int projectId, IReadOnlyDictionary<int, string> paths)
        {
            connection.RunInTransaction(() =>
            {
                foreach (var (trackId, path) in paths)
                    connection.Execute(@"UPDATE Tracks SET FilePath = ? WHERE Id = ? AND ProjectId = 0
                        AND (COALESCE(Retired, 0) = 0 OR EXISTS (
                            SELECT 1 FROM SetEntries WHERE ProjectId = ? AND TrackId = Tracks.Id))", path, trackId, projectId);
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

        internal void SaveRecommendationWeights(ProjectRow project, RecommendationWeights weights)
        {
            connection.Execute("UPDATE Projects SET TempoWeight = ?, CamelotWeight = ?, GenreWeight = ? WHERE Id = ?",
                weights.Tempo, weights.Camelot, weights.Genre, project.Id);
            project.TempoWeight = weights.Tempo;
            project.CamelotWeight = weights.Camelot;
            project.GenreWeight = weights.Genre;
        }

        internal void SaveBpmDirection(ProjectRow project, bool growing)
        {
            connection.Execute("UPDATE Projects SET PreferGrowingBpm = ? WHERE Id = ?", growing, project.Id);
            project.PreferGrowingBpm = growing;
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
    }
}
