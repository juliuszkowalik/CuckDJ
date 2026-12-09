using System.ComponentModel;
using System.Runtime.CompilerServices;
using SQLite;

namespace CuckDJ
{
    internal enum AudioDriver { Wasapi, Asio }

    internal readonly record struct RecommendationWeights(int Tempo, int Camelot, int Genre)
    {
        internal static RecommendationWeights Default => new(24, 40, 8);
        internal int Total => Tempo + Camelot + Genre;
        internal bool IsValid => Tempo is >= 0 and <= 100 && Camelot is >= 0 and <= 100 &&
            Genre is >= 0 and <= 100 && Total > 0;
    }

    internal readonly record struct BpmRange(double Minimum, double Maximum)
    {
        internal double Midpoint => (Minimum + Maximum) / 2;

        internal BpmRange Widen()
        {
            var extra = Math.Max(8, 16 - (Maximum - Minimum) / 2);
            return new BpmRange(Minimum - extra, Maximum + extra);
        }

        internal bool Includes(double change) => change >= Minimum - 1e-9 && change <= Maximum + 1e-9;
    }

    [Table("AudioOutputSettings")]
    internal sealed class AudioOutputSettings
    {
        [PrimaryKey] public int Id { get; set; } = 1;
        public AudioDriver Driver { get; set; }
        public string DeviceId { get; set; }
    }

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
        // Keep this value mapped for older databases with a required TargetMinutes column.
        public int TargetMinutes { get; set; } = 60;
        public double BpmLimit { get; set; }
        public double? MinBpmChange { get; set; }
        public double? MaxBpmChange { get; set; }
        internal BpmRange TempoRange => new(MinBpmChange ?? -BpmLimit, MaxBpmChange ?? BpmLimit);
        public int? TempoWeight { get; set; }
        public int? CamelotWeight { get; set; }
        public int? GenreWeight { get; set; }
        internal RecommendationWeights Weights
        {
            get
            {
                var defaults = RecommendationWeights.Default;
                var weights = new RecommendationWeights(TempoWeight ?? defaults.Tempo,
                    CamelotWeight ?? defaults.Camelot, GenreWeight ?? defaults.Genre);
                return weights.IsValid ? weights : defaults;
            }
        }
        public bool UseEntireLibrary { get; set; }
        public string CreatedUtc { get; set; }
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
    public sealed class TrackRecord : INotifyPropertyChanged
    {
        private bool isPreviewing;
        private bool previewPaused;
        internal static StringComparer FilePathComparer { get; } =
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public int ProjectId { get; set; }
        public string SourceKey { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public double Bpm { get; set; }
        public double? BeatGridStart { get; set; }
        public double? BeatGridBpm { get; set; }
        public string Tonality { get; set; }
        public string Camelot { get; set; }
        public string Genre { get; set; }
        public int DurationSeconds { get; set; }
        public string FilePath { get; set; }
        public bool Retired { get; set; }

        [Ignore] public bool IsPreviewing
        {
            get => isPreviewing;
            set
            {
                if (isPreviewing == value) return;
                isPreviewing = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPreviewing)));
                NotifyPreviewAction();
            }
        }
        [Ignore] public string PreviewButtonLabel => IsPreviewing && !previewPaused ? "Ⅱ" : "▶";

        internal void SetPreviewState(bool active, bool paused)
        {
            paused = active && paused;
            if (previewPaused != paused)
            {
                previewPaused = paused;
                if (IsPreviewing == active) NotifyPreviewAction();
            }
            IsPreviewing = active;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        [Ignore] public bool HasLocalAudio => !string.IsNullOrWhiteSpace(FilePath) &&
            Path.IsPathFullyQualified(FilePath) && File.Exists(FilePath);
        [Ignore] public bool CanPreview => OperatingSystem.IsWindows() && HasLocalAudio;
        [Ignore] public string PreviewHint => !OperatingSystem.IsWindows() ? "Preview is available on Windows"
            : IsPreviewing ? (previewPaused ? "Resume preview" : "Pause preview")
            : HasLocalAudio ? "Preview track" : "Audio file unavailable";

        private void NotifyPreviewAction()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewButtonLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewHint)));
        }

        internal void NotifyAudioAvailability()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasLocalAudio)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewHint)));
        }
        [Ignore] public string DurationLabel { get { return DurationSeconds > 0 ? TimeLabel(DurationSeconds) : "—"; } }
        [Ignore] public string BpmLabel => double.IsFinite(Bpm) && Bpm > 0 ? Bpm.ToString("0.#") : "—";
        [Ignore] public string ArtistLabel { get { return String.IsNullOrWhiteSpace(Artist) ? "Unknown artist" : Artist; } }
        [Ignore] public string ArtistTitle { get { return String.IsNullOrWhiteSpace(Artist) ? Title : Artist + " — " + Title; } }
        [Ignore] public string LibraryLine
        {
            get
            {
                var genre = String.IsNullOrWhiteSpace(Genre) ? "" : " · " + Genre;
                return BpmLabel + " BPM · " + (Camelot ?? "—") + " · " + DurationLabel + genre;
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
        private int position;
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public int ProjectId { get; set; }
        public int TrackId { get; set; }
        public int Position
        {
            get { return position; }
            set { if (position != value) { position = value; OnPropertyChanged(); } }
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
        public bool HasTransitionScore { get; set; }
        public bool IsTopSuggestion { get; internal set; }
        public string ScoreLabel => HasTransitionScore ? $"{Score}/100" : "—";
        public string ScoreBreakdown { get; set; }
    }
}
