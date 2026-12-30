# CuckDJ

CuckDJ is a local desktop application built with Avalonia and .NET for building DJ sets from your rekordbox library. Import playlists, browse and preview next track suggestions, and export the finished setlist as an M3U8 file.

## Features

- Import your rekordbox library from an XML file or a USB drive in Device Library format.
- Track suggestions scored by tempo (BPM), Camelot key, and genre.
- Separate sets with independent playlist selections and scoring settings.
- Track reordering, audio preview on Windows, and setlist export to M3U8.

## Running

Install .NET SDK 10 or newer and run the following commands from the repository root:

```sh
dotnet build CuckDJ.slnx
dotnet run --project CuckDJ
```

In Rider, open `CuckDJ.slnx` and run the `CuckDJ` project as a .NET application.

## Building a Set

1. Use **Import USB** to select a USB drive or a folder containing a copied rekordbox export. Alternatively, export your library as XML and use **Import XML**. In the **⋯** menu next to the set list, choose **New set** to create an empty setlist. In the **Playlists** section, select playlists for the current set or use **Select all** in that section's menu to browse the entire library.
2. In the **⋯** menu next to the set list, choose **Rename set** to rename a project or **Delete set** to delete a saved project after confirmation. In the **Scoring** section, choose **Growing** or **Decreasing**. The default **Growing** option favors increasing tempo. This preference is saved per set. Your library remains available even after deleting the last set.
3. Add the first track using the **+** button or by dragging it by its handle. From that point on, the library view is replaced by the **Track Suggestions** panel. Choose to add to the end of the set, insert next to the selected track, or replace it. Reorder tracks by dragging the handle or using **Alt+↑** and **Alt+↓**. On Windows, **Space** plays, pauses, or resumes the currently selected track. Use the **‹** and **›** buttons below the preview bar to move to adjacent tracks in the same list. In **Audio**, choose a WASAPI or ASIO output device. Use **Undo** or **Ctrl+Z** to undo the last set edit in the current session. **Clear Set** empties the setlist after confirmation.
4. Click **Export M3U8** to save the setlist in UTF-8 in the order shown in the app. Before saving, the app reports any path issues. In the **⋯** menu next to a track with a missing file, use **Relink audio** to point to a replacement file or folder. If you choose to export despite a warning, the M3U8 file keeps known paths to unavailable files and omits entries without a valid path.

Hovering over a suggestion displays its total score along with points for tempo, Camelot key, and genre. The highest tempo score goes to tracks matching the BPM of the reference track shown above the suggestions list. Among similar tempo changes, **Growing** favors higher BPM and **Decreasing** favors lower BPM. Tempo distance accounts for half-time and double-time matches. When inserting or replacing in the middle of a set, the app evaluates key, genre, and artist on both sides. Set duration is the sum of all track lengths.

**Import USB** reads the rekordbox Device Library from `PIONEER/rekordbox/export.pdb` and preserves playlist folders. Audio preview uses the audio files from the USB drive or copied export, so keep the folder structure intact. If the drive only contains OneLibrary (`exportLibrary.db`), sync your libraries in rekordbox first. [rekordbox sync guide](https://rekordbox.com/en/support/faq/onelibrary-7/)

Suggestions include all tracks from the selected playlists that are not yet in the set. The search bar filters this list. Tempo or key mismatches lower the score, and sharing an artist subtracts 10 points per transition. When there are two adjacent tracks, the penalty is averaged.

In the **Scoring** section, you can configure weights per set. The default values are 32 for tempo, 32 for Camelot key, and 8 for genre. In the **⋯** menu, choose **Apply** to save weights and recalculate suggestions, or **Reset** to restore the defaults. Setting a weight to 0 disables scoring for that criterion.

## Local Data

The shared library, sets, and settings are stored in a SQLite database in the user's local application data directory at `CuckDJ/vibesetlist.sqlite3`. On Windows, this is `%LOCALAPPDATA%\CuckDJ\vibesetlist.sqlite3`. If no database exists at the new path, CuckDJ opens any existing Avalonia database from the `VibeSetlistCreator` directory.

The database is compatible with data from the previous version. To migrate existing projects on Windows, close both apps, make a backup, and copy `vibesetlist.sqlite3` from the old UWP package's `LocalState` directory to the new data directory. Do this before adding projects in the Avalonia version, as the database file contains all projects.

On first launch, the app merges legacy library copies across all saved sets while preserving track order in setlists. Both **Import USB** and **Import XML** refresh the same shared library. Tracks used in saved sets remain in those sets even if they are missing from a new export.

Export uses the paths stored in the XML or updated via **Relink audio**.
