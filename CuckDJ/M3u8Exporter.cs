using System.Globalization;
using System.Text;

namespace CuckDJ
{
    public sealed class M3uExportResult
    {
        public string Content { get; set; }
        public List<string> MissingPaths { get; set; }
    }

    public static class M3u8Exporter
    {
        public static M3uExportResult Build(IList<SetEntry> entries, Func<string, bool> fileExists)
        {
            var content = new StringBuilder("#EXTM3U\r\n");
            var missing = new List<string>();
            foreach (var entry in entries)
            {
                var track = entry.Track;
                if (track == null) continue;
                var path = track.FilePath ?? "";
                if (String.IsNullOrWhiteSpace(path)) missing.Add(track.Title + " — ścieżka nieobecna w XML");
                else if (path.IndexOfAny(new[] { '\r', '\n' }) >= 0) missing.Add(track.Title + " — nieprawidłowa ścieżka");
                else
                {
                    if (fileExists != null && !fileExists(path)) missing.Add(track.Title + " — " + path);
                    content.Append("#EXTINF:").Append(Math.Max(0, track.DurationSeconds).ToString(CultureInfo.InvariantCulture))
                        .Append(',').Append(track.ArtistTitle.Replace('\r', ' ').Replace('\n', ' ')).Append("\r\n");
                    content.Append(path).Append("\r\n");
                }
            }
            return new M3uExportResult { Content = content.ToString(), MissingPaths = missing };
        }
    }
}
