# Shuffle Manager

A small Windows app to load music onto an Apple **iPod shuffle** (all four generations) and copy it back off, without iTunes.

- **Load** files or whole folders by drag and drop. MP3, AAC and WAV are copied as they are; FLAC, Opus, OGG, WMA, ALAC and friends are converted to AAC with ffmpeg, keeping tags and cover art.
- **YouTube**: paste a link, check the pre-filled tags (artist and title split from the video title, thumbnail as square cover), and it's saved to your PC as a tagged `.m4a` and loaded onto the iPod.
- **Find by artist**: type an artist, browse their albums and singles (track lists, years, genres and covers from MusicBrainz), tick songs or whole albums. Audio is matched on YouTube Music, saved to `Music\Shuffle Manager\{AlbumArtist}\{Album}\{##} {Title}.m4a`, then loaded onto the iPod.
- **Long audio** (talks, lectures, audiobooks): *🎧 Long audio…* takes a YouTube link to a long video, saves it as small mono `.m4b` files (whole, one per chapter, or 30-minute parts; about 29 MB per hour) in `Music\Shuffle Manager\Audiobooks\`, and adds them to the saved **Audiobooks** playlist. On the iPod they are audiobook tracks: they remember where you stopped and stay out of shuffle. Links to videos over 20 minutes pasted in the normal YouTube box are offered this mode.
- **Saved playlists**: *☰ Playlists* keeps any number of playlists on your PC (`.m3u8` files in `Music\Shuffle Manager\Playlists`). Add files or folders, then *Load onto iPod* copies whatever isn't on the iPod yet and creates the playlist on the device, where you switch to it with the VoiceOver button.
- **Spoken names** (4th gen VoiceOver): new songs and playlists get spoken clips made with the Windows built-in voice, so the iPod announces them. Can be turned off in Settings.
- **Offload**: drag songs, or a whole album/artist/genre from the left list, onto any Explorer folder. Files arrive named `Artist - Title.mp3`, tags intact. Or use *Copy to PC…*.
- Browse by **Album, Artist or Genre**, search, edit tags, remove songs, free-space bar, progress for every task.
- Detects the iPod when it's plugged in; **Eject** does a proper safe removal.
- Every change to the iPod's database is backed up first (`iTunesSD.bak` plus the last 10 timestamped copies in `iPod_Control\iTunes\ShuffleManagerBackups`). *Restore backup…* rolls back; *More ▸ Rebuild* re-creates the song list from the files on the device.

Only download music you have the rights to. YouTube's terms restrict downloading.

## Run

Download `ShuffleManager.exe` (about 0.4 MB) from the latest build and run it. No installer. It needs .NET Framework 4.8, which is part of Windows 10 (1903+) and Windows 11.

On first use of YouTube/artist search or a file that needs converting, the app downloads `yt-dlp.exe` and `ffmpeg.exe` into `%LOCALAPPDATA%\ShuffleManager\tools` (if they aren't already on your PATH). Settings live in `%APPDATA%\ShuffleManager\settings.ini`.

## Build

Requires the .NET 8 SDK (builds the .NET Framework 4.8 exe on Windows, Linux or macOS).

```
dotnet test tests/ShuffleManager.Tests
dotnet build src/ShuffleManager -c Release
# → src/ShuffleManager/bin/Release/net48/ShuffleManager.exe  (single file; dependencies embedded with Costura)
```

GitHub Actions (`.github/workflows/build.yml`) runs the tests and uploads the exe as a build artifact on every push.

## Command line (for scripted checks)

```
ShuffleManager.exe --cli inspect              # model, USB id, database format, tracks, space
ShuffleManager.exe --cli backup  D:\backup    # copy iPod_Control\iTunes off the device
ShuffleManager.exe --cli list
ShuffleManager.exe --cli add [--gen 12|34] [--playlist Name] [--audiobook] [--no-voice] D:\Music\Album
ShuffleManager.exe --cli playlists            # playlists on the iPod, their types, songs and spoken clips
ShuffleManager.exe --cli offload D:\FromIpod
ShuffleManager.exe --cli rebuild | restore <file> | eject
```

## How it works

| Piece | Where |
| --- | --- |
| iTunesSD, 1st/2nd gen (big-endian, 18-byte header, 558-byte entries, UTF-16 paths) | `src/ShuffleManager.Core/Database/Gen12Database.cs` |
| iTunesSD, 3rd/4th gen (`bdhs`/`hths`/`rths`/`hphs`/`lphs`, matches nims11/IPod-Shuffle-4g byte for byte) | `src/ShuffleManager.Core/Database/Gen34Database.cs` |
| Generation detection: USB product id (0x1300–0x1303), existing database header, SysInfo; asks if unknown | `Device/ShuffleModels.cs`, `UI/MainForm.cs` |
| Safe writes: backup, temp file + atomic replace, delete `iTunesPState` / `iTunesStats` | `Device/IpodDevice.cs` |
| Files on the device: `iPod_Control\Music\F00..F49\SM00001.mp3` (short ASCII names; full metadata in tags) | `Device/IpodDevice.cs` |
| Tags (TagLib#), conversion (ffmpeg), YouTube (yt-dlp), MusicBrainz | `Library/`, `Media/` |
| Playlists (normal type 2, audiobook type 4), audiobook tracks (bookmarkable, not in shuffle, `.m4b`), firmware order: music, audiobooks, podcasts | `Database/Gen34Database.cs`, `Library/DeviceLibrary.cs` |
| VoiceOver clips: `iPod_Control\Speakable\Tracks|Playlists\<dbid>.wav`, 22,050 Hz 16-bit mono, Windows SAPI voice | `Library/VoiceOver.cs`, `src/ShuffleManager/Native/SapiSynth.cs` |
| Saved playlists (`.m3u8`, relative paths) and long audio (chapters or fixed parts, mono AAC) | `Library/PlaylistStore.cs`, `Library/LongAudio.cs` |
| Drag out to Explorer as virtual files (FileGroupDescriptorW/FileContents), safe eject (CM_Request_Device_Eject) | `src/ShuffleManager/Native/` |

Playlists already on 3rd/4th gen devices are kept. Playlists and spoken names need a 3rd or 4th gen shuffle; on 1st/2nd gen everything goes into the one song list.
