# renoise-xrns-manager

A Windows application that sorts [Renoise](https://www.renoise.com) songs. It lists every `.xrns` file of the folders you choose, with their sub folders, on a board with one column per status. You can tag songs, take notes, listen to the WAV next to each song, and have Renoise render the WAVs that are missing or outdated.

![Main window with six status columns outlined from red to green, the tree of two music folders on the left and the details of the selected song on the right](docs/screenshots/main-view.png)

*The board, with compact cards in the first two columns and one song selected. All songs in the screenshots are fictional.*

## What it does

- Finds the songs in one or more folders, and follows added, changed, moved and renamed files while it runs.
- Shows them on a board or in a list that can be sorted and grouped by tag.
- Sorts each column by name, date, BPM or size, or in the order you give it by dragging. Songs can be pinned to the top, and compact cards show more songs at once.
- Moves songs from one status to another with drag and drop or with one key. You can rename, recolor, move, add and delete statuses.
- Filters by folder, status, tag, WAV state, name and note.
- Plays the WAV with the same name as the song, with a waveform, seeking and looping, and shows its bit depth and sample rate.
- Renders WAVs through Renoise, one after the other, from a queue that you start.

Songs are never modified, moved, renamed or deleted. The only files the application writes in the music folders are the WAVs you ask for. It does not connect to the Internet.

![List view with songs grouped by tag, showing folder, status, BPM, date, size and WAV state](docs/screenshots/list-view.png)

*The list, grouped by tag.*

## Requirements

- Windows 11, 64 bits. It has not been tested on Windows 10.
- To generate WAVs: Renoise 3.5 or newer, registered, because the demo version cannot render to WAV. It was tested with Renoise 3.5.5. Everything else works without Renoise.

## Download

1. Open the [Releases page](../../releases) and download `renoise-xrns-manager-<version>-windows.exe`. It is a single file that needs no installation and includes .NET.
2. Optional: check the file. The result must be the value in the `.sha256` file of the same release.

   ```powershell
   Get-FileHash .\renoise-xrns-manager-<version>-windows.exe -Algorithm SHA256
   ```

3. Start it. The file is not signed, so Windows SmartScreen may show "Windows protected your PC". If you trust the file, choose **More info**, then **Run anyway**.

To update, start the new version. It replaces the one that is running and keeps your library. A library opened by a newer version may not open in an older one.

To remove the application, turn off **Start with Windows** in Settings, then delete the executable and the data folder described [below](#your-data).

## First steps

1. Choose your music folder. The application remembers it. To add others, choose **Add** above the folder tree.
2. New songs arrive in the first status, **To sort**. Drag them to another column, or select them and press a number key.
3. Press `T` to tag the selected songs. A tag disappears when no song uses it any more.

The button with two arrows, next to **List**, sets the order and the cards of the whole board. The **...** button of a column does the same for that column only. With the order **Manual**, drag songs up or down in their column; songs that arrive in another way are placed at the top. To keep a song above the others in any order, right-click it and choose **Pin to the top of the column**.

To hear songs without pressing `Space`, turn on **Play the WAV as soon as a song is selected** at the bottom right of the window.

The **Statuses** button opens the status editor. There can be up to ten statuses. The one that receives new songs can be renamed, but not deleted.

![Status editor with the list of statuses on the left, and the name, color, position and delete options on the right](docs/screenshots/status-editor.png)

*The status editor.*

## Settings

| Setting | Default | Purpose |
| --- | --- | --- |
| Music folders | none | The folders that are scanned, with their sub folders. Removing one only hides its songs |
| Excluded sub folders | `User Library` | Names, or paths relative to their music folder, one per line |
| Zoom | 125% | From 100% to 200% |
| When the window is closed | Quit | Quit, or keep running in the notification area |
| Start with Windows | on | Starts the application when you sign in, as an icon in the notification area without a window. Off by default with `--data-dir` |
| Renoise | program that opens `.xrns` files | The `Renoise.exe` that renders |
| Sample rate, bit depth, interpolation | 44100 Hz, 24 bits, precise | Format of the rendered WAVs |
| Wait for plugins | 5 seconds | Time between opening a song and rendering it |
| Warn when Renoise is silent | 120 seconds | Raise it if large songs take longer to load |

## Keyboard shortcuts

| Keys | Action |
| --- | --- |
| Arrow keys | Select another song |
| `Shift` or `Ctrl` + arrows, click | Select several songs |
| `Ctrl` + `A` | Select all songs of the column or list |
| `Space` | Play or pause |
| `1` to `9` | Set the status, in the order of the columns |
| `0` | Set the status of new songs, **To sort** by default |
| `T` | Add or remove tags |
| `Enter`, double-click | Open the song in Renoise |
| `Ctrl` + `Z` | Undo the last change of a status, an order, a pin or tags |
| `Ctrl` + `F` | Search |
| `Ctrl` + `Backspace` | Clear all filters |
| `Ctrl` + `1`, `Ctrl` + `2` | Board, list |
| `Ctrl` + plus, minus or wheel | Zoom |
| `Ctrl` + `0` | Zoom back to 125% |
| `F1` | Help |
| `Ctrl` + `Shift` + `D` | Screen and frame time diagnostics |
| `Esc` | Close a dialog, or leave a text field |

## Generating WAVs

Renoise does the rendering, through a small tool that is included in the application.

1. In **Settings**, choose **Install Renoise tool**. Renoise opens and installs it. Settings then shows the installed version.
2. Right-click the selected songs and choose **Generate WAV** or **Replace outdated WAV**. To do it for the whole library, open the **Queue** and choose **Generate all missing WAVs** or **Replace all outdated WAVs**.
3. Save your work in Renoise if it is open, confirm, and do not use Renoise until the queue is done.

A WAV is outdated when its song was changed more than two minutes after it. To replace one, the application first renders and checks the new WAV, then sends the old one to the Recycle Bin.

What to know:

- Only copies of the songs are opened and rendered. The song that was open in Renoise is opened again at the end.
- If the song open in Renoise has unsaved changes, Renoise asks what to do. The application never answers for you and never closes Renoise.
- Renders use the plugins and samples of this computer. Raise **Wait for plugins** if the start of a WAV is missing sounds.
- The queue is kept when the application closes, and waits until you press **Start** again.
- The tool only accepts a fixed set of requests, exchanged as text files on this computer. It does not run code that it receives.

## Your data

Everything is in `%LOCALAPPDATA%\renoise-xrns-manager`:

| File | Content |
| --- | --- |
| `library.db` | Statuses, order, tags, notes and the queue |
| `settings.json` | Settings |
| `backups` | One copy of the library per day of use, the ten most recent |
| `app.log` | Errors |

To restore a backup:

1. Quit the application. If it is in the notification area, right-click its icon and choose **Quit**.
2. Rename `library.db`, and delete `library.db-wal` and `library.db-shm` if they exist.
3. Copy the file you want from `backups` and name the copy `library.db`.

If a music folder is not available, for example on an unplugged drive, its songs are hidden until it returns. Their statuses, tags and notes are kept.

To keep the data somewhere else, start the application with `--data-dir`:

```powershell
.\renoise-xrns-manager-<version>-windows.exe --data-dir D:\my-data
```

## Building

You need the [.NET SDK](https://dotnet.microsoft.com/download) 10.0.401 or a later patch of it, on Windows.

```powershell
dotnet run --project src/renoise-xrns-manager
dotnet test --project tests/renoise-xrns-manager.Tests
./scripts/publish.ps1 -Tag v1.0.0
```

The last command writes the executable and its SHA-256 file in `publish`. When a GitHub release is published, `.github/workflows/release.yml` runs the tests, does the same build and adds both files to the release.

To try the application without your own songs, create a fictional library, then use it:

```powershell
dotnet run scripts/demo-library.cs -- artifacts/demo
dotnet run --project src/renoise-xrns-manager -- --data-dir artifacts/demo/Data
```

## Structure

| Path | Content |
| --- | --- |
| `src/renoise-xrns-manager/Library` | Scanning, following files, filters |
| `src/renoise-xrns-manager/Data` | SQLite library, settings, paths |
| `src/renoise-xrns-manager/Rendering` | Queue, exchange with Renoise, checking and placing WAVs |
| `src/renoise-xrns-manager/Audio` | Playback and waveform |
| `src/renoise-xrns-manager/Shell` | Single instance, notification area, start with Windows |
| `src/renoise-xrns-manager/Views`, `Themes` | WPF interface |
| `renoise-tool` | Renoise tool, in Lua |
| `tests` | Automated tests |
| `scripts` | Build and demo library |

## License

[MIT](LICENSE). Renoise is a separate product, and this project is not affiliated with it.
