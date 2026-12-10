using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace CuckDJ;

internal static class RekordboxUsbImporter
{
    private const int PageHeaderSize = 40;
    private const int PageDirectoryGroupSize = 36;
    private const int RowsPerGroup = 16;
    private const string DeviceLibraryFile = "export.pdb";

    // DeviceSQL layout documented at https://djl-analysis.deepsymmetry.org/rekordbox-export-analysis/exports.html
    private enum Table : uint { Tracks = 0, Genres = 1, Artists = 2, Keys = 5, Playlists = 7, PlaylistEntries = 8 }
    private sealed record PlaylistNode(uint Id, uint ParentId, uint Position, bool IsFolder, string Name);

    internal static ImportedLibrary Parse(string folder)
    {
        var (database, root) = FindExport(folder);
        using var stream = File.OpenRead(database);
        var tables = ReadDirectory(stream, out var pageSize);
        var artists = new Dictionary<uint, string>();
        var genres = new Dictionary<uint, string>();
        var keys = new Dictionary<uint, string>();
        var nodes = new Dictionary<uint, PlaylistNode>();
        var entries = new List<(uint Position, uint Track, uint Playlist)>();
        var result = new ImportedLibrary();
        var trackIds = new HashSet<uint>();

        foreach (var row in ReadTable(stream, pageSize, tables, Table.Artists))
        {
            var data = row.Span;
            var nameOffset = (U16(data) & 4) == 0 ? Bytes(data, 9, 1)[0] : U16(data, 10);
            artists.TryAdd(U32(data, 4), ReadString(data, nameOffset));
        }
        foreach (var row in ReadTable(stream, pageSize, tables, Table.Genres))
            genres.TryAdd(U32(row.Span), ReadString(row.Span, 4));
        foreach (var row in ReadTable(stream, pageSize, tables, Table.Keys))
            keys.TryAdd(U32(row.Span), ReadString(row.Span, 8));

        foreach (var row in ReadTable(stream, pageSize, tables, Table.Tracks))
        {
            var data = row.Span;
            var id = U32(data, 72);
            if (id == 0 || !trackIds.Add(id)) continue;
            var path = ReadTrackString(data, 20);
            var title = ReadTrackString(data, 17);
            if (string.IsNullOrWhiteSpace(title)) title = ReadTrackString(data, 19);
            var tonality = keys.GetValueOrDefault(U32(data, 32), "");
            var grid = ReadBeatGrid(DevicePath(root, ReadTrackString(data, 14)));
            result.Tracks.Add(new TrackRecord
            {
                SourceKey = TrackKey(id),
                Title = string.IsNullOrWhiteSpace(title) ? "Unknown track" : title.Trim(),
                Artist = artists.GetValueOrDefault(U32(data, 68), "").Trim(),
                Genre = genres.GetValueOrDefault(U32(data, 60), ""),
                Bpm = U32(data, 56) / 100.0,
                Tonality = tonality,
                Camelot = HarmonicRules.ToCamelot(tonality),
                DurationSeconds = U16(data, 84),
                BeatGridStart = grid?.Start,
                BeatGridBpm = grid?.Bpm,
                FilePath = DevicePath(root, path)
            });
        }
        if (result.Tracks.Count == 0)
            throw new InvalidDataException("The rekordbox Device Library contains no tracks.");

        foreach (var row in ReadTable(stream, pageSize, tables, Table.Playlists))
        {
            var data = row.Span;
            var id = U32(data, 12);
            var name = ReadString(data, 20).Trim();
            nodes.TryAdd(id, new PlaylistNode(id, U32(data), U32(data, 8), U32(data, 16) != 0,
                string.IsNullOrWhiteSpace(name) ? "Playlist" : name));
        }
        foreach (var row in ReadTable(stream, pageSize, tables, Table.PlaylistEntries))
            entries.Add((U32(row.Span), U32(row.Span, 4), U32(row.Span, 8)));

        var playlistTracks = entries.Where(entry => trackIds.Contains(entry.Track))
            .OrderBy(entry => entry.Position).ToLookup(entry => entry.Playlist, entry => TrackKey(entry.Track));
        foreach (var node in nodes.Values.Where(node => !node.IsFolder).OrderBy(node => node.Position))
        {
            result.Playlists.Add(new ImportedPlaylist
            {
                SourceKey = "usb:" + node.Id.ToString(CultureInfo.InvariantCulture),
                Name = PlaylistPath(node, nodes),
                TrackKeys = playlistTracks[node.Id].ToList()
            });
        }
        if (result.Playlists.Count == 0)
        {
            result.Playlists.Add(new ImportedPlaylist
            {
                SourceKey = "usb:library",
                Name = "Entire Library",
                TrackKeys = result.Tracks.Select(track => track.SourceKey).ToList()
            });
        }
        return result;
    }

    private static (string Database, string Root) FindExport(string folder)
    {
        var selected = new DirectoryInfo(folder);
        var root = selected;
        if (string.Equals(selected.Name, "PIONEER", StringComparison.OrdinalIgnoreCase) && selected.Parent != null)
            root = selected.Parent;
        if (string.Equals(selected.Name, "rekordbox", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(selected.Parent?.Name, "PIONEER", StringComparison.OrdinalIgnoreCase) &&
            selected.Parent.Parent != null)
            root = selected.Parent.Parent;

        var standard = Path.Combine(root.FullName, "PIONEER", "rekordbox");
        foreach (var directory in new[] { standard, selected.FullName })
        {
            var candidate = Path.Combine(directory, DeviceLibraryFile);
            if (File.Exists(candidate)) return (candidate, root.FullName);
        }

        if (File.Exists(Path.Combine(standard, "exportLibrary.db")) ||
            File.Exists(Path.Combine(selected.FullName, "exportLibrary.db")))
            throw new InvalidDataException("This folder contains OneLibrary only. Sync the USB in rekordbox to create a Device Library (export.pdb), then try again.");
        throw new InvalidDataException("No rekordbox Device Library (PIONEER/rekordbox/export.pdb) was found. Select the USB drive or the folder containing the copied export.");
    }

    private static string DevicePath(string root, string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath) || devicePath.StartsWith("//", StringComparison.Ordinal) ||
            devicePath.StartsWith(@"\\", StringComparison.Ordinal) || devicePath.Contains(':')) return "";
        var relative = devicePath.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        if (relative.Length == 0 || relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "";
        var path = Path.GetFullPath(relative, root);
        var prefix = Path.TrimEndingDirectorySeparator(root);
        if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase :
            StringComparison.Ordinal) ? path : "";
    }

    private static string PlaylistPath(PlaylistNode node, Dictionary<uint, PlaylistNode> nodes)
    {
        var names = new Stack<string>();
        var seen = new HashSet<uint> { node.Id };
        names.Push(node.Name);
        while (node.ParentId != 0 && seen.Add(node.ParentId) &&
            nodes.TryGetValue(node.ParentId, out node) && node.IsFolder)
            names.Push(node.Name);
        return string.Join(" / ", names);
    }

    private static string TrackKey(uint id) => "usb:" + id.ToString(CultureInfo.InvariantCulture);

    private static Dictionary<Table, (uint First, uint Last)> ReadDirectory(Stream stream, out int pageSize)
    {
        Span<byte> header = stackalloc byte[28];
        if (stream.Length < header.Length) throw InvalidDatabase();
        stream.ReadExactly(header);
        var size = U32(header, 4);
        var count = U32(header, 8);
        if (U32(header) != 0 || size is < 512 or > 65536 || size > stream.Length ||
            count == 0 || count > (size - header.Length) / 16)
            throw InvalidDatabase();
        pageSize = (int)size;
        var tables = new Dictionary<Table, (uint First, uint Last)>();
        Span<byte> entry = stackalloc byte[16];
        for (var index = 0; index < count; index++)
        {
            stream.ReadExactly(entry);
            tables.TryAdd((Table)U32(entry), (U32(entry, 8), U32(entry, 12)));
        }
        if (!tables.ContainsKey(Table.Tracks)) throw InvalidDatabase();
        return tables;
    }

    private static IEnumerable<ReadOnlyMemory<byte>> ReadTable(Stream stream, int pageSize,
        Dictionary<Table, (uint First, uint Last)> tables, Table table)
    {
        if (!tables.TryGetValue(table, out var pages) || pages.First == 0) yield break;
        var visited = new HashSet<uint>();
        var page = new byte[pageSize];
        var index = pages.First;
        while (true)
        {
            var offset = (long)index * pageSize;
            if (index == 0 || offset > stream.Length - pageSize || !visited.Add(index)) throw InvalidDatabase();
            stream.Position = offset;
            stream.ReadExactly(page);
            if (U32(page, 4) != index || U32(page, 8) != (uint)table) throw InvalidDatabase();
            if ((page[27] & 0x40) == 0)
            {
                foreach (var row in ReadPageRows(page)) yield return row;
            }
            if (index == pages.Last) yield break;
            index = U32(page, 12);
        }
    }

    private static IEnumerable<ReadOnlyMemory<byte>> ReadPageRows(byte[] page)
    {
        var slots = U16(page, 24) & 0x1fff;
        if (slots == 0) yield break;
        var groups = (slots + RowsPerGroup - 1) / RowsPerGroup;
        var lastGroupSlots = slots - (groups - 1) * RowsPerGroup;
        var heapEnd = page.Length - (groups - 1) * PageDirectoryGroupSize - 4 - 2 * lastGroupSlots;
        if (heapEnd < PageHeaderSize) throw InvalidDatabase();
        for (var group = 0; group < groups; group++)
        {
            var end = page.Length - group * PageDirectoryGroupSize;
            var present = U16(page, end - 4);
            var groupSlots = group == groups - 1 ? lastGroupSlots : RowsPerGroup;
            for (var slot = 0; slot < groupSlots; slot++)
            {
                if ((present & (1 << slot)) == 0) continue;
                var row = PageHeaderSize + U16(page, end - 6 - 2 * slot);
                if (row >= heapEnd) throw InvalidDatabase();
                yield return page.AsMemory(row, heapEnd - row);
            }
        }
    }

    private static string ReadTrackString(ReadOnlySpan<byte> row, int field)
    {
        var offset = U16(row, 94 + field * 2);
        return offset == 0 ? "" : ReadString(row, offset);
    }

    private static string ReadString(ReadOnlySpan<byte> row, int offset)
    {
        var kind = Bytes(row, offset, 1)[0];
        if ((kind & 1) != 0)
            return Encoding.ASCII.GetString(Bytes(row, offset + 1, (kind >> 1) - 1));
        if (kind == 0) return "";
        var length = U16(row, offset + 1) - 4;
        var encoding = kind switch
        {
            0x40 => Encoding.ASCII,
            0x20 => Encoding.UTF8,
            0x10 => Encoding.BigEndianUnicode,
            0x90 => Encoding.Unicode,
            _ => throw InvalidDatabase()
        };
        return encoding.GetString(Bytes(row, offset + 4, length));
    }

    private static (double Start, double Bpm)? ReadBeatGrid(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            stream.ReadExactly(header);
            if (!header[..4].SequenceEqual("PMAI"u8)) return null;
            var start = BigEndian32(header[4..]);
            var length = BigEndian32(header[8..]);
            if (start < header.Length || length > stream.Length) return null;
            stream.Position = start;

            Span<byte> grid = stackalloc byte[20];
            while (stream.Position <= (long)length - header.Length)
            {
                var position = stream.Position;
                stream.ReadExactly(header);
                var tagLength = BigEndian32(header[8..]);
                if (tagLength < header.Length || position + tagLength > length) return null;
                // PQTZ stores the count followed by 8-byte beats. CuckDJ uses the first beat and its tempo.
                if (header[..4].SequenceEqual("PQTZ"u8) && tagLength >= header.Length + grid.Length)
                {
                    stream.ReadExactly(grid);
                    var bpm = BinaryPrimitives.ReadUInt16BigEndian(grid[14..]) / 100.0;
                    if (BigEndian32(grid[8..]) > 0 && bpm > 0)
                        return (BigEndian32(grid[16..]) / 1000.0, bpm);
                }
                stream.Position = position + tagLength;
            }
        }
        catch (IOException) { /* Optional analysis files may be missing, incomplete, or unavailable. */ }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static uint BigEndian32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
    private static uint U32(ReadOnlySpan<byte> data, int offset = 0) =>
        BinaryPrimitives.ReadUInt32LittleEndian(Bytes(data, offset, 4));
    private static ushort U16(ReadOnlySpan<byte> data, int offset = 0) =>
        BinaryPrimitives.ReadUInt16LittleEndian(Bytes(data, offset, 2));
    private static ReadOnlySpan<byte> Bytes(ReadOnlySpan<byte> data, int offset, int count) =>
        offset < 0 || count < 0 || offset > data.Length - count ? throw InvalidDatabase() : data.Slice(offset, count);
    private static InvalidDataException InvalidDatabase() => new("The rekordbox Device Library is incomplete or invalid.");
}
