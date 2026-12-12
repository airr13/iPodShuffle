using System;
using System.IO;
using System.Linq;
using System.Text;
using ShuffleManager.Core.Database;
using Xunit;

namespace ShuffleManager.Tests
{
    public class Gen34DatabaseTests
    {
        [Fact]
        public void Matches_reference_script_byte_for_byte()
        {
            // Fixture produced by nims11/IPod-Shuffle-4g (without mutagen) for these four files.
            var expected = File.ReadAllBytes(Path.Combine(Fx.Dir, "ref4g", "iTunesSD"));
            var paths = File.ReadAllLines(Path.Combine(Fx.Dir, "ref4g", "paths.txt")).Where(l => l.Length > 0).ToList();
            var db = new ShuffleDatabase { Format = DbFormat.Gen34 };
            foreach (var p in paths)
            {
                var stem = Path.GetFileNameWithoutExtension(p);
                db.Tracks.Add(new ShuffleTrack
                {
                    IpodPath = p,
                    FileType = ShuffleTrack.FileTypeFromExtension(p),
                    TrackNumber = 1,
                    Dbid = Gen34Database.Md5Prefix(stem),
                });
            }
            var actual = db.Serialize();
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
                Assert.True(expected[i] == actual[i], "Byte " + i + " differs: expected " + expected[i] + ", got " + actual[i]);
        }

        [Fact]
        public void Reference_database_parses()
        {
            var db = ShuffleDatabase.Parse(File.ReadAllBytes(Path.Combine(Fx.Dir, "ref4g", "iTunesSD")));
            Assert.Equal(DbFormat.Gen34, db.Format);
            Assert.Equal(4, db.Tracks.Count);
            Assert.Equal("/iPod_Control/Music/F01/SM00002.m4a", db.Tracks[2].IpodPath);
            Assert.Equal(ShuffleFileType.Aac, db.Tracks[2].FileType);
            Assert.Equal("/iPod_Control/Music/F01/Zed Song.mp3", db.Tracks[3].IpodPath);
            Assert.Empty(db.Playlists); // master list isn't exposed as an extra playlist
        }

        [Fact]
        public void Round_trip_keeps_fields_and_playlists()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen34, MaxVolume = 7 };
            for (int i = 0; i < 5; i++)
                db.Tracks.Add(new ShuffleTrack
                {
                    IpodPath = "/iPod_Control/Music/F0" + i + "/SM0000" + i + (i == 4 ? ".m4b" : ".mp3"),
                    FileType = i == 4 ? ShuffleFileType.Aac : ShuffleFileType.Mp3,
                    TrackNumber = i + 1, DiscNumber = 1, AlbumId = i / 2, ArtistId = 3, StartMs = 10 * i, StopMs = 1000 * i,
                    Bookmarkable = i == 4, IncludeInShuffle = i != 4,
                });
            var pl = new ShufflePlaylist { Name = "Gym", ListType = 2 };
            pl.TrackPaths.Add(db.Tracks[3].IpodPath);
            pl.TrackPaths.Add(db.Tracks[1].IpodPath);
            pl.TrackPaths.Add("/iPod_Control/Music/F09/gone.mp3"); // dropped silently
            db.Playlists.Add(pl);
            db.Playlists.Add(new ShufflePlaylist { Name = "Empty" }); // skipped: no tracks

            var bytes = db.Serialize();
            var back = ShuffleDatabase.Parse(bytes);
            Assert.Equal(5, back.Tracks.Count);
            Assert.Equal(7, back.MaxVolume);
            for (int i = 0; i < 5; i++)
            {
                Assert.Equal(db.Tracks[i].IpodPath, back.Tracks[i].IpodPath);
                Assert.Equal(i + 1, back.Tracks[i].TrackNumber);
                Assert.Equal(i / 2, back.Tracks[i].AlbumId);
                Assert.Equal(1000 * i, back.Tracks[i].StopMs);
                Assert.NotEqual(new byte[8], back.Tracks[i].Dbid);
            }
            Assert.True(back.Tracks[4].Bookmarkable);
            Assert.False(back.Tracks[4].IncludeInShuffle);
            Assert.Single(back.Playlists);
            Assert.Equal(new[] { db.Tracks[3].IpodPath, db.Tracks[1].IpodPath }, back.Playlists[0].TrackPaths);
            Assert.Equal(2, Gen34Database.I32(bytes, 16)); // master + Gym
            // Re-serialising what we read yields identical bytes (raw records preserved).
            Assert.Equal(bytes, back.Serialize());
        }

        [Fact]
        public void Unicode_paths_are_utf8()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen34 };
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/Café ünïcode.mp3" });
            var back = ShuffleDatabase.Parse(db.Serialize());
            Assert.Equal("/iPod_Control/Music/F00/Café ünïcode.mp3", back.Tracks[0].IpodPath);
        }

        [Fact]
        public void Empty_database_is_valid()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen34 };
            var bytes = db.Serialize();
            Assert.Equal(64 + 20 + 24 + 44, bytes.Length); // headers + master playlist offset + empty master list
            Assert.Empty(ShuffleDatabase.Parse(bytes).Tracks);
        }
    }

    public class Gen12DatabaseTests
    {
        [Fact]
        public void Layout_matches_spec()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen12 };
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/SM00001.mp3", FileType = ShuffleFileType.Mp3 });
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F01/SM00002.m4b", FileType = ShuffleFileType.Aac, Bookmarkable = true, IncludeInShuffle = false, Volume = -20, StartMs = 512 });
            var b = db.Serialize();

            Assert.Equal(18 + 2 * 558, b.Length);
            Assert.Equal(new byte[] { 0, 0, 2, 0x01, 0x08, 0x00, 0, 0, 0x12 }, b.Take(9).ToArray());
            Assert.All(b.Skip(9).Take(9), x => Assert.Equal(0, x));

            int o = 18;
            Assert.Equal(new byte[] { 0x00, 0x02, 0x2E, 0x5A, 0xA5, 0x01 }, b.Skip(o).Take(6).ToArray());
            Assert.Equal(100, Gen12Database.Get24(b, o + 24)); // volume 0 -> 0x64
            Assert.Equal(1, Gen12Database.Get24(b, o + 27));   // MP3
            Assert.Equal(0x200, Gen12Database.Get24(b, o + 30));
            var name = Encoding.Unicode.GetString(b, o + 33, 522).TrimEnd('\0');
            Assert.Equal("/iPod_Control/Music/F00/SM00001.mp3", name);
            Assert.Equal(1, b[o + 555]);
            Assert.Equal(0, b[o + 556]);

            o += 558;
            Assert.Equal(2, Gen12Database.Get24(b, o + 6));   // 512 ms in 256 ms units
            Assert.Equal(80, Gen12Database.Get24(b, o + 24)); // -20 -> 80
            Assert.Equal(2, Gen12Database.Get24(b, o + 27));  // AAC
            Assert.Equal(0, b[o + 555]);
            Assert.Equal(1, b[o + 556]);
        }

        [Fact]
        public void Round_trip()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen12 };
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/A.mp3" });
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F02/Ü B.wav", FileType = ShuffleFileType.Wav, Volume = 30 });
            var back = ShuffleDatabase.Parse(db.Serialize());
            Assert.Equal(DbFormat.Gen12, back.Format);
            Assert.Equal(2, back.Tracks.Count);
            Assert.Equal("/iPod_Control/Music/F02/Ü B.wav", back.Tracks[1].IpodPath);
            Assert.Equal(ShuffleFileType.Wav, back.Tracks[1].FileType);
            Assert.Equal(30, back.Tracks[1].Volume);
        }

        [Fact]
        public void Detects_formats()
        {
            Assert.Equal(DbFormat.Gen12, ShuffleDatabase.DetectFormat(new ShuffleDatabase { Format = DbFormat.Gen12 }.Serialize()));
            Assert.Equal(DbFormat.Gen34, ShuffleDatabase.DetectFormat(new ShuffleDatabase { Format = DbFormat.Gen34 }.Serialize()));
            Assert.Equal(DbFormat.Unknown, ShuffleDatabase.DetectFormat(new byte[40]));
            Assert.Equal(DbFormat.Unknown, ShuffleDatabase.DetectFormat(null));
        }

        [Fact]
        public void Too_long_path_is_rejected()
        {
            var db = new ShuffleDatabase { Format = DbFormat.Gen12 };
            db.Tracks.Add(new ShuffleTrack { IpodPath = "/" + new string('a', 300) });
            Assert.Throws<InvalidOperationException>(() => db.Serialize());
        }
    }
}
