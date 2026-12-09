using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace CuckDJ
{
    public sealed class ImportedPlaylist
    {
        public string SourceKey { get; set; }
        public string Name { get; set; }
        public List<string> TrackKeys { get; set; }
    }

    public sealed class ImportedLibrary
    {
        public List<TrackRecord> Tracks { get; private set; }
        public List<ImportedPlaylist> Playlists { get; private set; }
        public ImportedLibrary() { Tracks = new List<TrackRecord>(); Playlists = new List<ImportedPlaylist>(); }
    }

    public static class RekordboxXmlImporter
    {
        public static ImportedLibrary Parse(Stream xmlStream)
        {
            XDocument document;
            using (var reader = XmlReader.Create(xmlStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                document = XDocument.Load(reader);
            if (document.Root == null || document.Root.Name.LocalName != "DJ_PLAYLISTS")
                throw new InvalidDataException("The file is missing the DJ_PLAYLISTS element required by rekordbox XML.");
            var collection = document.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "COLLECTION");
            if (collection == null) throw new InvalidDataException("The rekordbox XML is missing its COLLECTION section.");

            var result = new ImportedLibrary();
            var knownKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in collection.Elements().Where(e => e.Name.LocalName == "TRACK"))
            {
                var key = Attr(element, "TrackID");
                if (String.IsNullOrWhiteSpace(key) || !knownKeys.Add(key)) continue;
                var bpm = Number(Attr(element, "AverageBpm"));
                var rawKey = Attr(element, "Tonality");
                var beatGrid = element.Elements().Where(child => child.Name.LocalName == "TEMPO")
                    .Select(ReadBeatGrid).OrderBy(grid => grid?.Start ?? double.PositiveInfinity).FirstOrDefault();
                result.Tracks.Add(new TrackRecord
                {
                    SourceKey = key,
                    Title = First(Attr(element, "Name"), "Unknown track"),
                    Artist = Attr(element, "Artist").Trim(),
                    Bpm = bpm,
                    BeatGridStart = beatGrid?.Start,
                    BeatGridBpm = beatGrid?.Bpm,
                    Tonality = rawKey,
                    Camelot = HarmonicRules.ToCamelot(rawKey),
                    Genre = Attr(element, "Genre"),
                    DurationSeconds = IntNumber(Attr(element, "TotalTime")),
                    FilePath = ParseLocation(Attr(element, "Location"))
                });
            }
            if (result.Tracks.Count == 0) throw new InvalidDataException("The COLLECTION section contains no tracks with a TrackID.");

            var root = document.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "PLAYLISTS");
            if (root != null)
            {
                var ordinal = 0;
                var locationKeys = result.Tracks.Where(track => !String.IsNullOrWhiteSpace(track.FilePath))
                    .GroupBy(track => track.FilePath, TrackRecord.FilePathComparer)
                    .ToDictionary(group => group.Key, group => group.First().SourceKey, TrackRecord.FilePathComparer);
                foreach (var node in root.Elements().Where(e => e.Name.LocalName == "NODE"))
                    ReadNode(node, "", result.Playlists, locationKeys, ref ordinal);
            }

            if (result.Playlists.Count == 0)
            {
                result.Playlists.Add(new ImportedPlaylist
                {
                    SourceKey = "library",
                    Name = "Entire Library",
                    TrackKeys = result.Tracks.Select(t => t.SourceKey).ToList()
                });
            }
            return result;
        }

        private static void ReadNode(XElement node, string folder, List<ImportedPlaylist> playlists,
            Dictionary<string, string> locationKeys, ref int ordinal)
        {
            var type = Attr(node, "Type");
            var name = First(Attr(node, "Name"), "Playlist");
            var path = folder.Length == 0 ? name : folder + " / " + name;
            if (type == "1")
            {
                var keys = node.Elements().Where(e => e.Name.LocalName == "TRACK").Select(e => Attr(e, "Key"));
                if (Attr(node, "KeyType") == "1")
                    keys = keys.Select(location => locationKeys.TryGetValue(ParseLocation(location), out var trackKey) ? trackKey : "");
                playlists.Add(new ImportedPlaylist
                {
                    SourceKey = (ordinal++).ToString(CultureInfo.InvariantCulture),
                    Name = path,
                    TrackKeys = keys.Where(k => !String.IsNullOrWhiteSpace(k)).ToList()
                });
            }

            foreach (var child in node.Elements().Where(e => e.Name.LocalName == "NODE"))
                ReadNode(child, folder.Length == 0 && name == "ROOT" ? "" : path, playlists, locationKeys, ref ordinal);
        }

        private static string ParseLocation(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return "";
            var value = raw.Trim();
            if (!value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return HasDriveLetter(value) || value.StartsWith("//", StringComparison.Ordinal)
                    ? value.Replace('/', '\\') : value;

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsFile) return "";
            // Keep the source path syntax even when the XML was exported on a different OS.
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (path.Length > 0 && path[0] == '/' && HasDriveLetter(path.AsSpan(1))) path = path.Substring(1);
            if (HasDriveLetter(path)) return path.Replace('/', '\\');
            if (!uri.IsLoopback && uri.Host.Length > 0) return "\\\\" + uri.Host + path.Replace('/', '\\');
            return path;
        }

        private static bool HasDriveLetter(ReadOnlySpan<char> path) =>
            path.Length >= 3 && Char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '/' || path[2] == '\\');

        private static string Attr(XElement element, string name)
        {
            var attribute = element.Attributes().FirstOrDefault(a => a.Name.LocalName == name);
            return attribute == null ? "" : attribute.Value;
        }

        private static (double Start, double Bpm)? ReadBeatGrid(XElement element)
        {
            var bpm = Number(Attr(element, "Bpm"));
            return bpm > 0 && double.TryParse(Attr(element, "Inizio"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var start) && double.IsFinite(start) && start >= 0
                ? (start, bpm) : null;
        }

        private static string First(string value, string fallback) { return String.IsNullOrWhiteSpace(value) ? fallback : value.Trim(); }
        private static double Number(string value)
        {
            double parsed;
            return Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                parsed > 0 && !Double.IsInfinity(parsed) ? parsed : 0;
        }
        private static int IntNumber(string value)
        {
            int parsed;
            return Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? Math.Max(0, parsed) : 0;
        }
    }

    public static class HarmonicRules
    {
        private static readonly Dictionary<string, string> MinorKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "G#", "1A" }, { "D#", "2A" }, { "A#", "3A" }, { "F", "4A" }, { "C", "5A" }, { "G", "6A" },
            { "D", "7A" }, { "A", "8A" }, { "E", "9A" }, { "B", "10A" }, { "F#", "11A" }, { "C#", "12A" }
        };
        private static readonly Dictionary<string, string> MajorKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "B", "1B" }, { "F#", "2B" }, { "C#", "3B" }, { "G#", "4B" }, { "D#", "5B" }, { "A#", "6B" },
            { "F", "7B" }, { "C", "8B" }, { "G", "9B" }, { "D", "10B" }, { "A", "11B" }, { "E", "12B" }
        };

        public static string ToCamelot(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return null;
            var value = raw.Trim().Replace('♯', '#').Replace('♭', 'b');
            var direct = NormalizeCamelot(value);
            if (direct != null) return direct;

            var lower = value.ToLowerInvariant();
            var minor = lower.Contains("minor") || lower.Contains("min") || lower.EndsWith("m");
            var note = System.Text.RegularExpressions.Regex.Replace(value, "major|minor|maj|min", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            note = System.Text.RegularExpressions.Regex.Replace(note, "flat|sharp",
                match => match.Value.Equals("flat", StringComparison.OrdinalIgnoreCase) ? "b" : "#", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (note.EndsWith("m", StringComparison.OrdinalIgnoreCase)) note = note.Substring(0, note.Length - 1).Trim();
            note = Enharmonic(note);
            string camelot;
            return (minor ? MinorKeys : MajorKeys).TryGetValue(note, out camelot) ? camelot : null;
        }

        public static string NormalizeCamelot(string raw)
        {
            var code = raw?.Trim().ToUpperInvariant().Replace(" ", "");
            return code != null && System.Text.RegularExpressions.Regex.IsMatch(code, @"\A(?:1[0-2]|[1-9])[AB]\z")
                ? code : null;
        }

        public static bool IsCompatible(string left, string right)
        {
            var a = NormalizeCamelot(left);
            var b = NormalizeCamelot(right);
            if (a == null || b == null) return false;
            var na = Number(a);
            var nb = Number(b);
            var ma = a[a.Length - 1];
            var mb = b[b.Length - 1];
            return (na == nb && ma == mb) || (ma == mb && (na == (nb % 12) + 1 || nb == (na % 12) + 1)) || (na == nb && ma != mb);
        }

        public static int Score(string left, string right)
        {
            var a = NormalizeCamelot(left);
            var b = NormalizeCamelot(right);
            if (a == null || b == null || !IsCompatible(a, b)) return 0;
            if (a == b) return 24;
            if (a[a.Length - 1] == b[b.Length - 1]) return 19;
            return 14;
        }

        private static int Number(string camelot) { return Int32.Parse(camelot.Substring(0, camelot.Length - 1), CultureInfo.InvariantCulture); }
        private static string Enharmonic(string note)
        {
            switch (note.Replace(" ", "").ToUpperInvariant())
            {
                case "AB": return "G#"; case "BB": return "A#"; case "DB": return "C#";
                case "EB": return "D#"; case "GB": return "F#";
                default: return note.Replace(" ", "");
            }
        }
    }
}
