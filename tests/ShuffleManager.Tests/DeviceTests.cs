using System.IO;
using System.Linq;
using System.Threading;
using ShuffleManager.Core.Database;
using ShuffleManager.Core.Device;
using ShuffleManager.Core.Library;
using Xunit;

namespace ShuffleManager.Tests
{
    public class DeviceTests
    {
        [Fact]
        public void Save_backs_up_and_removes_play_state()
        {
            using (var t = Fx.FakeIpod())
            {
                var dev = new IpodDevice(t.Path);
                Assert.True(IpodDevice.LooksLikeIpod(t.Path));
                Assert.Equal(DbFormat.Unknown, dev.DetectFormat());

                var db = new ShuffleDatabase { Format = DbFormat.Gen34 };
                db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/a.mp3" });
                dev.SaveDatabase(db);
                Assert.False(File.Exists(dev.BackupPath)); // nothing to back up the first time
                var first = File.ReadAllBytes(dev.DatabasePath);

                File.WriteAllText(Path.Combine(dev.ITunesPath, "iTunesPState"), "x");
                File.WriteAllText(Path.Combine(dev.ITunesPath, "iTunesStats"), "x");
                db.Tracks.Add(new ShuffleTrack { IpodPath = "/iPod_Control/Music/F00/b.mp3" });
                dev.SaveDatabase(db);

                Assert.Equal(first, File.ReadAllBytes(dev.BackupPath));
                Assert.Single(Directory.GetFiles(dev.BackupFolder));
                Assert.False(File.Exists(Path.Combine(dev.ITunesPath, "iTunesPState")));
                Assert.False(File.Exists(Path.Combine(dev.ITunesPath, "iTunesStats")));
                Assert.False(File.Exists(dev.DatabasePath + ".tmp"));
                Assert.Equal(DbFormat.Gen34, dev.DetectFormat());
                Assert.Equal(2, dev.LoadDatabase(DbFormat.Unknown).Tracks.Count);

                dev.RestoreBackup(dev.BackupPath);
                Assert.Single(dev.LoadDatabase(DbFormat.Unknown).Tracks);
            }
        }

        [Fact]
        public void Restore_rejects_garbage()
        {
            using (var t = Fx.FakeIpod())
            {
                var dev = new IpodDevice(t.Path);
                var junk = t.Sub("junk.bak");
                File.WriteAllBytes(junk, new byte[100]);
                Assert.Throws<InvalidDataException>(() => dev.RestoreBackup(junk));
            }
        }

        [Fact]
        public void Allocates_short_unique_names_spread_over_folders()
        {
            using (var t = Fx.FakeIpod())
            {
                var dev = new IpodDevice(t.Path);
                var a = dev.AllocateMusicFile(".MP3");
                File.WriteAllText(a, "");
                var b = dev.AllocateMusicFile(".m4a");
                File.WriteAllText(b, "");
                Assert.EndsWith(Path.Combine("F00", "SM00001.mp3"), a);
                Assert.EndsWith(Path.Combine("F01", "SM00002.m4a"), b);
                Assert.Equal("/iPod_Control/Music/F01/SM00002.m4a", dev.ToIpodPath(b));
            }
        }

        [Fact]
        public void SysInfo_model_maps_to_format()
        {
            using (var t = Fx.FakeIpod())
            {
                Directory.CreateDirectory(t.Sub("iPod_Control", "Device"));
                File.WriteAllText(t.Sub("iPod_Control", "Device", "SysInfo"), "BoardHwName: x\nModelNumStr: xA564\n");
                var dev = new IpodDevice(t.Path);
                Assert.Equal("xA564", dev.ModelNumber);
                Assert.Equal(DbFormat.Gen12, dev.GuessFormat());
            }
            Assert.Equal(DbFormat.Gen34, ShuffleModels.FormatFromModelNumber("MC584"));
            Assert.Equal(4, ShuffleModels.GenerationFromUsbPid(0x1303));
            Assert.Equal(DbFormat.Gen12, ShuffleModels.FormatFromGeneration(ShuffleModels.GenerationFromUsbPid(0x1301)));
        }

        [Theory]
        [InlineData("tone.wav")]
        [InlineData("tone.mp3")]
        public void Untagged_file_gets_title_from_its_original_name(string fixture)
        {
            using (var t = Fx.FakeIpod())
            {
                var src = t.Sub("07 - Mira Sen - Rain on Tin Roofs" + Path.GetExtension(fixture));
                File.Copy(Fx.Audio(fixture), src);
                var lib = DeviceLibrary.Open(new IpodDevice(t.Path), DbFormat.Gen34);
                var song = lib.AddFile(src, TagService.Read(src), null, CancellationToken.None, src);
                Assert.Equal("Rain on Tin Roofs", song.Info.Title);
                Assert.Equal("Mira Sen", song.Info.Artist);
                lib.Save();
                File.Delete(Path.Combine(t.Path, "iPod_Control", "iTunes", "ShuffleManager.cache")); // force reading tags from the device file
                var again = DeviceLibrary.Open(new IpodDevice(t.Path), DbFormat.Unknown);
                Assert.Equal("Rain on Tin Roofs", again.Songs[0].Info.Title);
                Assert.Equal("Mira Sen", again.Songs[0].Info.Artist);
                Assert.Equal(7u, again.Songs[0].Info.TrackNumber);
                Assert.Equal("Mira Sen - Rain on Tin Roofs.mp3", FileNaming.ArtistTitle(again.Songs[0].Info, ".mp3"));
            }
        }

        [Theory]
        [InlineData(DbFormat.Gen12)]
        [InlineData(DbFormat.Gen34)]
        public void Library_add_save_reopen_remove_rebuild(DbFormat fmt)
        {
            using (var t = Fx.FakeIpod())
            {
                var dev = new IpodDevice(t.Path);
                var lib = DeviceLibrary.Open(dev, fmt);
                Assert.Empty(lib.Songs);

                var src = t.Sub("tagged.mp3");
                File.Copy(Fx.Audio("tone.mp3"), src);
                TagService.Write(src, new TrackInfo { Title = "Salt in the Air", Artist = "The Harbour Lights", Album = "Coastline Hours", Genre = "Indie", Year = 2019, TrackNumber = 3 });
                var song = lib.AddFile(src, TagService.Read(src), null, CancellationToken.None);
                lib.AddFile(Fx.Audio("tone.m4a"), TagService.Read(Fx.Audio("tone.m4a")), null, CancellationToken.None);
                lib.Save();

                var again = DeviceLibrary.Open(new IpodDevice(t.Path), DbFormat.Unknown);
                Assert.Equal(fmt, again.Database.Format);
                Assert.Equal(2, again.Songs.Count);
                var s0 = again.Songs[0];
                Assert.Equal("Salt in the Air", s0.Info.Title);
                Assert.Equal("The Harbour Lights", s0.Info.Artist);
                Assert.Equal(2019u, s0.Info.Year);
                Assert.Equal(ShuffleFileType.Aac, again.Songs[1].Track.FileType);
                Assert.True(File.Exists(Path.Combine(dev.ITunesPath, "ShuffleManager.cache")));

                // Second open uses the cache: same results.
                var cached = DeviceLibrary.Open(new IpodDevice(t.Path), DbFormat.Unknown);
                Assert.Equal("Coastline Hours", cached.Songs[0].Info.Album);

                // A file copied manually onto the device is picked up by Rebuild; a deleted one is dropped.
                File.Copy(Fx.Audio("tone.mp3"), Path.Combine(dev.MusicPath, "F05", "manual.mp3").EnsureDir());
                File.Delete(cached.Songs[1].LocalPath);
                var (added, removed) = cached.RebuildFromDevice();
                Assert.Equal(1, added);
                Assert.Equal(1, removed);
                cached.Remove(new[] { cached.Songs[0] });
                cached.Save();
                var final = DeviceLibrary.Open(new IpodDevice(t.Path), DbFormat.Unknown);
                Assert.Single(final.Songs);
                Assert.EndsWith("manual.mp3", final.Songs[0].Track.IpodPath);
                Assert.False(File.Exists(song.LocalPath));
            }
        }
    }

    internal static class PathExt
    {
        public static string EnsureDir(this string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            return file;
        }
    }
}
