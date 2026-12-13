using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShuffleManager.Core.Database;
using ShuffleManager.Core.Device;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;
using ShuffleManager.Core.Util;
using Xunit;

namespace ShuffleManager.Tests
{
    public class PlaylistTests
    {
        private sealed class FakeSynth : ISpeechSynth
        {
            public List<string> Spoken = new List<string>();
            public bool Available => true;
            public byte[] SpeakPcm(string text) { Spoken.Add(text); return new byte[2205 * 2]; } // 0.1 s of silence
        }

        [Fact]
        public void Audiobooks_go_last_with_counts_and_list_types()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen34 };
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/BOOK.m4b", FileType = ShuffleFileType.Aac });
            db.Tracks[0].SetAudiobook(true);
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/A.mp3" });
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/B.mp3" });
            var gym = new ShufflePlaylist { Name = "Gym", ListType = 2 };
            gym.TrackPaths.AddRange(new[] { "/iPod_Control/Music/F00/B.mp3", "/iPod_Control/Music/F00/A.mp3" });
            var books = new ShufflePlaylist { Name = "Audiobooks", ListType = 4 };
            books.TrackPaths.Add("/iPod_Control/Music/F00/BOOK.m4b");
            db.Playlists.Add(books); // added first on purpose: the writer puts audiobook lists after normal ones
            db.Playlists.Add(gym);

            var d = db.Serialize();
            Assert.Equal(3, Gen34Database.I32(d, 12));   // tracks
            Assert.Equal(3, Gen34Database.I32(d, 16));   // playlists: master, Gym, Audiobooks
            Assert.Equal(2, Gen34Database.I32(d, 32));   // tracks that aren't audiobooks

            var back = ShuffleDatabase.Parse(d);
            Assert.Equal("/iPod_Control/Music/F00/BOOK.m4b", back.Tracks[2].IpodPath); // music first, then audiobooks
            Assert.True(back.Tracks[2].Bookmarkable);
            Assert.False(back.Tracks[2].IncludeInShuffle);
            Assert.True(back.Tracks[0].IncludeInShuffle);
            Assert.Equal(new[] { 2, 4 }, back.Playlists.Select(p => p.ListType).ToArray());
            Assert.Equal(new[] { "/iPod_Control/Music/F00/B.mp3", "/iPod_Control/Music/F00/A.mp3" }, back.Playlists[0].TrackPaths);
            Assert.Equal(books.Dbid, back.Playlists[1].Dbid);

            // hphs counts: 3 lists, none are podcasts (0xFFFF), 1 master, 2 non-audiobook lists.
            int ph = Gen34Database.I32(d, 40);
            Assert.Equal(0xFFFF, Gen34Database.U16(d, ph + 12));
            Assert.Equal(1, Gen34Database.U16(d, ph + 14));
            Assert.Equal(2, Gen34Database.U16(d, ph + 16));
            // Master list: 3 songs, 2 of them music.
            int master = Gen34Database.I32(d, ph + 0x14);
            Assert.Equal(3, Gen34Database.I32(d, master + 8));
            Assert.Equal(2, Gen34Database.I32(d, master + 12));
            // Audiobook list: 1 song, 0 music.
            int bookList = Gen34Database.I32(d, ph + 0x14 + 8);
            Assert.Equal(4, Gen34Database.I32(d, bookList + 24));
            Assert.Equal(0, Gen34Database.I32(d, bookList + 12));
        }

        [Fact]
        public void Clip_names_and_wav_layout_match_itunes()
        {
            // From the real device: dbid bytes 52 AD 46 2B D2 E0 19 DB -> DB19E0D22B46AD52.wav
            Assert.Equal("DB19E0D22B46AD52", VoiceOver.ClipName(new byte[] { 0x52, 0xAD, 0x46, 0x2B, 0xD2, 0xE0, 0x19, 0xDB }));
            var pcm = new byte[1000];
            var wav = VoiceOver.Wav(pcm);
            Assert.Equal(4096 + 1000, wav.Length);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
            Assert.Equal(1, BitConverter.ToInt16(wav, 22));       // mono
            Assert.Equal(22050, BitConverter.ToInt32(wav, 24));
            Assert.Equal(16, BitConverter.ToInt16(wav, 34));
            Assert.Equal("FLLR", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
            Assert.Equal(4044, BitConverter.ToInt32(wav, 40));
            Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 4088, 4));
            Assert.Equal(1000, BitConverter.ToInt32(wav, 4092));
            Assert.Equal("Song, Artist", VoiceOver.TrackText(new TrackInfo { Title = "Song", Artist = "Artist" }));
            Assert.Equal("Song", VoiceOver.TrackText(new TrackInfo { Title = "Song" }));
        }

        [Fact]
        public void Library_playlists_audiobooks_names_and_voice_clips()
        {
            using (var t = Fx.FakeIpod())
            {
                var dev = new IpodDevice(t.Path);
                var synth = new FakeSynth();
                var lib = DeviceLibrary.Open(dev, DbFormat.Gen34);
                lib.Voice = synth;
                var song = lib.AddFile(Fx.Audio("tone.mp3"), TagService.Read(Fx.Audio("tone.mp3")), null, CancellationToken.None);
                var book = lib.AddFile(Fx.Audio("tone.m4a"), new TrackInfo { Title = "Long talk", Artist = "Speaker" }, null, CancellationToken.None, null, audiobook: true);
                Assert.EndsWith(".m4b", book.LocalPath);
                Assert.True(book.Track.IsAudiobook);
                lib.SetPlaylist("Gym", new[] { song });
                lib.AddToPlaylist(DeviceLibrary.AudiobooksPlaylist, new[] { book }, 4);
                lib.Save();

                Assert.Equal(4, lib.LastClipsWritten); // 2 songs + 2 playlists
                Assert.Contains("Long talk, Speaker", synth.Spoken);
                Assert.Contains("Gym", synth.Spoken);
                Assert.True(File.Exists(Path.Combine(VoiceOver.TracksFolder(dev), VoiceOver.ClipName(book.Track.Dbid) + ".wav")));
                Assert.True(File.Exists(Path.Combine(VoiceOver.PlaylistsFolder(dev), VoiceOver.ClipName(lib.FindPlaylist("Gym").Dbid) + ".wav")));

                // Reopen: names come back from the sidecar, types from the database; no new clips needed.
                var again = DeviceLibrary.Open(dev, DbFormat.Unknown);
                again.Voice = synth;
                Assert.Equal(2, again.Database.Playlists.Count);
                Assert.Equal(new[] { "Gym", "Audiobooks" }, again.Database.Playlists.Select(p => p.Name).ToArray());
                Assert.Equal(4, again.FindPlaylist("audiobooks").ListType);
                Assert.Single(again.SongsIn(again.FindPlaylist("Gym")));
                Assert.NotNull(again.FindSame(TagService.Read(Fx.Audio("tone.mp3")), Fx.Audio("tone.mp3")));
                again.Save();
                Assert.Equal(0, again.LastClipsWritten);

                again.DeletePlaylist("Gym");
                again.Save();
                Assert.Single(DeviceLibrary.Open(dev, DbFormat.Unknown).Database.Playlists);
                Assert.DoesNotContain(Directory.GetFiles(VoiceOver.PlaylistsFolder(dev)), f => f.Contains(VoiceOver.ClipName(Gen34Database.Md5Prefix("playlist:gym"))));
            }
        }

        [Fact]
        public void Saved_playlists_round_trip_as_m3u8()
        {
            using (var t = new TempDir())
            {
                var music = t.Sub("Music");
                Directory.CreateDirectory(Path.Combine(music, "Artist", "Album"));
                var a = Path.Combine(music, "Artist", "Album", "01 Song.mp3");
                File.Copy(Fx.Audio("tone.mp3"), a);
                var outside = t.Sub("elsewhere.m4a");
                File.Copy(Fx.Audio("tone.m4a"), outside);

                var store = new PlaylistStore(Path.Combine(music, "Playlists"));
                var pl = store.Create("Road trip");
                Assert.Equal(2, store.AddFiles(pl, new[] { a, outside }));
                Assert.Equal(0, store.AddFiles(pl, new[] { a })); // no duplicates
                var text = File.ReadAllText(pl.Path);
                Assert.Contains("#EXTM3U", text);
                Assert.Contains(".." + Path.DirectorySeparatorChar + Path.Combine("Artist", "Album", "01 Song.mp3"), text);

                var books = store.Audiobooks();
                Assert.True(books.IsAudiobooks);
                var all = store.LoadAll();
                Assert.Equal(new[] { "Road trip", "Audiobooks" }, all.Select(p => p.Name).ToArray());
                Assert.Equal(new[] { a, outside }, all[0].Files);

                store.Rename(all[0], "Drive");
                Assert.NotNull(store.Find("Drive"));
                Assert.Null(store.Find("Road trip"));
                Assert.Throws<InvalidOperationException>(() => store.Create("drive"));
            }
        }

        [Fact]
        public void Long_audio_parts_from_chapters_or_fixed_lengths()
        {
            var o = new LongAudioOptions { Split = LongAudioSplit.Chapters, PartLength = TimeSpan.FromMinutes(30) };
            var chapters = new List<YouTubeChapter>
            {
                new YouTubeChapter { Title = "Intro", Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(40) },
                new YouTubeChapter { Title = "Part one", Start = TimeSpan.FromSeconds(40), End = TimeSpan.FromMinutes(20) },
                new YouTubeChapter { Title = "Part two", Start = TimeSpan.FromMinutes(20), End = TimeSpan.FromMinutes(45) },
            };
            var p = LongAudio.PlanParts(TimeSpan.FromMinutes(45), chapters, o);
            Assert.Equal(2, p.Count);                       // the 40-second intro joins the next chapter
            Assert.Equal(TimeSpan.Zero, p[0].Start);
            Assert.Equal("Part one", p[0].Title);

            var fixedParts = LongAudio.PlanParts(TimeSpan.FromMinutes(95), null, o); // no chapters: 30-min parts
            Assert.Equal(3, fixedParts.Count);              // 95 min = 30 + 30 + 35 (5-min remainder joins the last)
            Assert.Equal(TimeSpan.FromMinutes(95), fixedParts[2].End);
            Assert.Equal(4, LongAudio.PlanParts(TimeSpan.FromMinutes(105), null, o).Count); // 15-min remainder gets its own part

            Assert.Single(LongAudio.PlanParts(TimeSpan.FromMinutes(95), chapters, new LongAudioOptions { Split = LongAudioSplit.Whole }));

            var whole = new TrackInfo { Title = "Talk", Album = "Talk", Artist = "Speaker" };
            var t2 = LongAudio.PartTags(whole, fixedParts[1], 3);
            Assert.Equal("Talk (2 of 3)", t2.Title);
            Assert.Equal(2u, t2.TrackNumber);
            Assert.Equal("02 Part 2.m4b", LongAudio.FileNameFor(whole, fixedParts[1], 3));
            Assert.Equal("Talk.m4b", LongAudio.FileNameFor(whole, fixedParts[0], 1));
            Assert.InRange(LongAudio.EstimateBytes(TimeSpan.FromHours(1), 64), 28_000_000, 30_000_000);
        }

        [Fact]
        public void Parses_chapters_from_yt_dlp_json()
        {
            var json = "{\"id\":\"x\",\"title\":\"A Lecture (Full Audio)\",\"channel\":\"Uni\",\"duration\":3600," +
                       "\"chapters\":[{\"start_time\":0,\"end_time\":1800,\"title\":\"First\"},{\"start_time\":1800,\"end_time\":3600,\"title\":\"Second\"}]}";
            var info = YouTubeClient.ParseInfo(Json.Parse(json));
            Assert.Equal(2, info.Chapters.Count);
            Assert.Equal("Second", info.Chapters[1].Title);
            Assert.Equal(TimeSpan.FromMinutes(30), info.Chapters[1].Start);
            var tags = LongAudio.SuggestTags(info);
            Assert.Equal("A Lecture", tags.Title);
            Assert.Equal("Uni", tags.Artist);
            Assert.Equal("Audiobook", tags.Genre);
        }
    }
}
