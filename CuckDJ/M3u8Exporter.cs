using System.Globalization;
using System.Text;

namespace CuckDJ
{
    public sealed class M3uExportResult
    {
        public string Content { get; set; }
        public List<string> MissingPaths { get; set; }
        public int ReadyCount { get; set; }
        public int UnavailableCount { get; set; }
        public int OmittedCount { get; set; }
    }

    public static class M3u8Exporter
    {
        public static M3uExportResult Build(IList<SetEntry> entries, Func<string, bool> fileExists)
        {
            var content = new StringBuilder("#EXTM3U\r\n");
            var missing = new List<string>();
            var ready = 0;
            var unavailable = 0;
            var omitted = 0;
            foreach (var entry in entries)
            {
                var track = entry.Track;
                var name = track?.ArtistTitle ?? $"Track #{entry.Position}";
                var path = track?.FilePath;
                if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(['\r', '\n', '\0']) >= 0)
                {
                    omitted++;
                    missing.Add($"{name} · {(string.IsNullOrWhiteSpace(path) ? "No audio path" : "Invalid audio path")}");
                    continue;
                }
                if (fileExists != null && !fileExists(path))
                {
                    unavailable++;
                    missing.Add($"{name} · {path}");
                }
                else ready++;
                content.Append("#EXTINF:").Append(Math.Max(0, track.DurationSeconds).ToString(CultureInfo.InvariantCulture))
                    .Append(',').Append(name.Replace('\r', ' ').Replace('\n', ' ')).Append("\r\n");
                content.Append(path).Append("\r\n");
            }
            return new M3uExportResult
            {
                Content = content.ToString(), MissingPaths = missing,
                ReadyCount = ready, UnavailableCount = unavailable, OmittedCount = omitted
            };
        }
    }
}
