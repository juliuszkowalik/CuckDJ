using System.ComponentModel;
using System.Runtime.CompilerServices;
using SQLite;

namespace CuckDJ
{
    [Table("Projects")]
    public sealed class ProjectRow : INotifyPropertyChanged
    {
        private string name;
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public string Name
        {
            get => name;
            set
            {
                if (name == value) return;
                name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
        public string SourceFile { get; set; }
        public int TargetMinutes { get; set; }
        public double BpmLimit { get; set; }
        public string CreatedUtc { get; set; }
        [Ignore] public string Summary { get { return (SourceFile == null ? "Local project" : "rekordbox XML") + " · target " + TargetMinutes + " min"; } }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    [Table("Playlists")]
    public sealed class PlaylistRow
    {
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public int ProjectId { get; set; }
        public string SourceKey { get; set; }
        public string Name { get; set; }
        public bool Selected { get; set; }
    }

    [Table("Tracks")]
    public sealed class TrackRecord
    {
        internal static StringComparer FilePathComparer { get; } =
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public int ProjectId { get; set; }
        public string SourceKey { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public double Bpm { get; set; }
        public string Tonality { get; set; }
        public string Camelot { get; set; }
        public string Genre { get; set; }
        public int DurationSeconds { get; set; }
        public string FilePath { get; set; }
        public int Energy { get; set; }
        [Ignore] public bool CanPreview => OperatingSystem.IsWindows() && !String.IsNullOrEmpty(FilePath)
            && Path.IsPathFullyQualified(FilePath) && Path.GetPathRoot(FilePath)?.Length == 3 && File.Exists(FilePath);
        [Ignore] public string DurationLabel { get { return TimeLabel(DurationSeconds); } }
        [Ignore] public string ArtistLabel { get { return String.IsNullOrWhiteSpace(Artist) ? "Unknown artist" : Artist; } }
        [Ignore] public string ArtistTitle { get { return String.IsNullOrWhiteSpace(Artist) ? Title : Artist + " — " + Title; } }
        [Ignore] public string LibraryLine
        {
            get
            {
                var tempo = Bpm > 0 ? Bpm.ToString("0.#") + " BPM" : "— BPM";
                var genre = String.IsNullOrWhiteSpace(Genre) ? "" : " · " + Genre;
                return tempo + " · " + (Camelot ?? "—") + " · " + DurationLabel + genre;
            }
        }

        public static string TimeLabel(int seconds)
        {
            var safe = Math.Max(0, seconds);
            return (safe / 60).ToString("00") + ":" + (safe % 60).ToString("00");
        }
    }

    [Table("PlaylistTracks")]
    public sealed class PlaylistTrackRow
    {
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public int ProjectId { get; set; }
        public int PlaylistId { get; set; }
        public int TrackId { get; set; }
    }

    [Table("SetEntries")]
    public sealed class SetEntry : INotifyPropertyChanged
    {
        private int energy;
        private int position;
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public int ProjectId { get; set; }
        public int TrackId { get; set; }
        public int Position
        {
            get { return position; }
            set { if (position != value) { position = value; OnPropertyChanged(); } }
        }
        public int Energy
        {
            get { return energy; }
            set { if (energy != value) { energy = value; OnPropertyChanged(); } }
        }
        [Ignore] public TrackRecord Track { get; set; }
        [Ignore] public string Title { get { return Track == null ? "Track" : Track.Title; } }
        [Ignore] public string Artist { get { return Track == null ? "" : Track.ArtistLabel; } }
        [Ignore] public string DetailLine { get { return Track == null ? "" : Track.LibraryLine; } }
        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public sealed class Recommendation
    {
        public TrackRecord Track { get; set; }
        public int Score { get; set; }
        public string ScoreLabel { get { return Score.ToString(); } }
        public string Reason { get; set; }
        public string ScoreBreakdown { get; set; }
    }
}
