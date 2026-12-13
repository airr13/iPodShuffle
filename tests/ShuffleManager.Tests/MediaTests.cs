using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;
using ShuffleManager.Core.Util;
using Xunit;

namespace ShuffleManager.Tests
{
    public class NamingTests
    {
        [Fact]
        public void Artist_title_is_windows_safe()
        {
            var info = new TrackInfo { Artist = "AC/DC", Title = "What?: \"Live\" <2009>*" };
            Assert.Equal("AC-DC - What_- _Live_ _2009__.mp3", FileNaming.ArtistTitle(info, ".MP3"));
            Assert.Equal("Unknown artist - track.m4a", FileNaming.ArtistTitle(new TrackInfo(), ".m4a", Path.Combine("x", "track.m4a")));
            Assert.Equal("_CON", FileNaming.Sanitize("CON"));
            Assert.Equal("a", FileNaming.Sanitize("a... "));
        }

        [Fact]
        public void Pattern_expansion()
        {
            var info = new TrackInfo { Artist = "Mira Sen", Album = "Monsoon: Tapes", Title = "Rain", TrackNumber = 4, Year = 2021 };
            var p = FileNaming.Expand(@"{Artist}\{Album} ({Year})\{##} {Title}", info);
            Assert.Equal(Path.Combine("Mira Sen", "Monsoon- Tapes (2021)", "04 Rain"), p);
            Assert.Equal("Rain", FileNaming.Expand("{##} {Title}", new TrackInfo { Title = "Rain" }));
        }

        [Theory]
        [InlineData("tone440.wav", null, "tone440", 0u)]
        [InlineData("01 - Artist - Song Name.flac", "Artist", "Song Name", 1u)]
        [InlineData("03. Song.mp3", null, "Song", 3u)]
        [InlineData("Artist – A - B.mp3", "Artist", "A - B", 0u)]
        [InlineData("2001 A Space Odyssey.mp3", null, "2001 A Space Odyssey", 0u)]
        public void Guesses_tags_from_file_name(string file, string artist, string title, uint track)
        {
            var g = FileNaming.GuessFromFileName(file);
            Assert.Equal(artist, g.artist);
            Assert.Equal(title, g.title);
            Assert.Equal(track, g.track);
        }

        [Fact]
        public void Unique_appends_counter()
        {
            var taken = new[] { "x/a.mp3", "x" + Path.DirectorySeparatorChar + "a (2).mp3" };
            var r = FileNaming.Unique("x/a.mp3", p => taken.Contains(p) || p == Path.Combine("x", "a (2).mp3"));
            Assert.Equal(Path.Combine("x", "a (3).mp3"), r);
        }
    }

    public class YouTubeParsingTests
    {
        [Theory]
        [InlineData("Kavi & The Lanes - City After Midnight (Official Audio)", "Kavi & The Lanes", "City After Midnight")]
        [InlineData("Mira Sen – Rain on Tin Roofs [Official Music Video] [4K]", "Mira Sen", "Rain on Tin Roofs")]
        [InlineData("The Band - Song (Live at Pier 9)", "The Band", "Song (Live at Pier 9)")]
        [InlineData("Artist - Song | Official Lyric Video", "Artist", "Song")]
        [InlineData("Song Without Artist (Lyrics)", "Some Channel", "Song Without Artist")]
        public void Splits_artist_and_title(string video, string artist, string title)
        {
            var r = YouTubeTitleParser.Parse(video, "Some Channel VEVO");
            Assert.Equal(artist, r.Artist);
            Assert.Equal(title, r.Title);
        }

        [Fact]
        public void Prefers_music_metadata()
        {
            var r = YouTubeTitleParser.Parse("whatever - x", "Chan", "Real Artist", "Real Track");
            Assert.Equal("Real Artist", r.Artist);
            Assert.Equal("Real Track", r.Title);
            Assert.Equal("Mira Sen", YouTubeTitleParser.CleanChannel("Mira Sen - Topic"));
        }

        [Fact]
        public void Parses_ytdlp_json()
        {
            var json = "{\"id\":\"abc\",\"title\":\"Kavi & The Lanes - City After Midnight (Official Audio)\",\"channel\":\"KaviLanesMusic\",\"upload_date\":\"20240314\",\"duration\":216.0,\"thumbnail\":\"https://i.ytimg.com/x.webp\",\"formats\":[{\"ext\":\"webm\",\"vcodec\":\"none\"},{\"ext\":\"m4a\",\"vcodec\":\"none\"}],\"webpage_url\":\"https://www.youtube.com/watch?v=abc\"}";
            var info = YouTubeClient.ParseInfo(Json.Parse(json));
            Assert.True(info.HasM4aAudio);
            var tags = info.SuggestTags();
            Assert.Equal("City After Midnight", tags.Title);
            Assert.Equal("Kavi & The Lanes", tags.Artist);
            Assert.Equal(2024u, tags.Year);
            Assert.Equal("City After Midnight - Single", tags.Album);
            Assert.Equal(TimeSpan.FromSeconds(216), tags.Duration);
        }

        [Fact]
        public void Matcher_prefers_official_audio_with_right_length()
        {
            var results = new[]
            {
                new SearchEntry { Id = "1", Title = "Northbound Ferry (Official Music Video)", Channel = "HarbourLightsVEVO", Duration = TimeSpan.FromSeconds(271) },
                new SearchEntry { Id = "2", Title = "Northbound Ferry", Channel = "The Harbour Lights - Topic", Duration = TimeSpan.FromSeconds(231) },
                new SearchEntry { Id = "3", Title = "Northbound Ferry (Live)", Channel = "Fan", Duration = TimeSpan.FromSeconds(230) },
            };
            var (best, q) = AudioMatcher.Best(results, "The Harbour Lights", "Northbound Ferry", TimeSpan.FromSeconds(230));
            Assert.Equal("2", best.Id);
            Assert.Equal(MatchQuality.Good, q);
            var (b2, q2) = AudioMatcher.Best(results.Take(1), "The Harbour Lights", "Northbound Ferry", TimeSpan.FromSeconds(230));
            Assert.Equal(MatchQuality.Check, q2);
        }
    }

    public class JsonAndMusicBrainzTests
    {
        [Fact]
        public void Json_parses_nested_and_escapes()
        {
            var j = Json.Parse("{\"a\":[1,2.5,{\"b\":\"x\\u00e9\\n\"}],\"t\":true,\"n\":null}");
            Assert.Equal(2.5, Json.Num(j, "a.1"));
            Assert.Equal("xé\n", Json.Str(j, "a.2.b"));
            Assert.Equal("true", Json.Str(j, "t"));
            Assert.Null(Json.Get(j, "n"));
            Assert.Null(Json.Get(j, "a.9"));
        }

        [Fact]
        public void Parses_release_groups_and_picks_digital_release()
        {
            var rg = MusicBrainzClient.ParseReleaseGroups(Json.Parse(File.ReadAllText(Path.Combine(Fx.Dir, "mb", "release-groups.json"))), "The Harbour Lights");
            Assert.Equal(3, rg.Count);
            Assert.Equal("Coastline Hours", rg[0].Title);
            Assert.Equal(2019u, rg[0].Year);
            Assert.Contains("Live", rg[2].SecondaryTypes);
            Assert.True(rg[1].IsSingleOrEp);

            var album = MusicBrainzClient.ParseAlbum(Json.Parse(File.ReadAllText(Path.Combine(Fx.Dir, "mb", "releases.json"))), "The Harbour Lights");
            Assert.Equal("digital-1", album.ReleaseId);
            Assert.Equal(2, album.Tracks.Count);
            Assert.Equal("Salt in the Air", album.Tracks[0].Title);
            Assert.Equal(TimeSpan.FromMilliseconds(222000), album.Tracks[0].Length);
            Assert.Equal("The Harbour Lights feat. Mira Sen", album.Tracks[1].Artist);
            Assert.Equal(2, album.Tracks[1].TrackCount);
        }

        [Fact]
        public void Quotes_windows_arguments()
        {
            Assert.Equal("plain", ProcessRunner.Quote("plain"));
            Assert.Equal("\"a b\"", ProcessRunner.Quote("a b"));
            Assert.Equal("\"C:\\dir with space\\\\\"", ProcessRunner.Quote("C:\\dir with space\\"));
            Assert.Equal("\"say \\\"hi\\\"\"", ProcessRunner.Quote("say \"hi\""));
            Assert.Equal("\"\"", ProcessRunner.Quote(""));
        }
    }

    public class TagAndConversionTests
    {
        [Theory]
        [InlineData("tone.mp3")]
        [InlineData("tone.m4a")]
        public void Tags_and_cover_round_trip(string file)
        {
            using (var t = new TempDir())
            {
                var p = t.Sub(file);
                File.Copy(Fx.Audio(file), p);
                var cover = File.ReadAllBytes(Fx.Audio("cover.png"));
                TagService.Write(p, new TrackInfo { Title = "Tïtle", Artist = "Ärtist", AlbumArtist = "AA", Album = "Al", Genre = "Pop", Year = 2001, TrackNumber = 2, TrackCount = 9, DiscNumber = 1, Cover = cover });
                var r = TagService.Read(p, includeCover: true);
                Assert.Equal("Tïtle", r.Title);
                Assert.Equal("Ärtist", r.Artist);
                Assert.Equal("AA", r.AlbumArtist);
                Assert.Equal("Pop", r.Genre);
                Assert.Equal(2001u, r.Year);
                Assert.Equal(2u, r.TrackNumber);
                Assert.Equal(9u, r.TrackCount);
                Assert.Equal(cover, r.Cover);
                Assert.True(r.Duration.TotalSeconds > 0.5);
                Assert.False(MusicPipeline.NeedsConversion(p, r));
            }
        }

        [Fact]
        public void Flac_needs_conversion_and_expand_skips_junk()
        {
            Assert.True(MusicPipeline.NeedsConversion(Fx.Audio("tone.flac"), TagService.Read(Fx.Audio("tone.flac"))));
            using (var t = new TempDir())
            {
                Directory.CreateDirectory(t.Sub("Album", "CD2"));
                File.Copy(Fx.Audio("tone.mp3"), t.Sub("Album", "01.mp3"));
                File.Copy(Fx.Audio("tone.flac"), t.Sub("Album", "CD2", "02.flac"));
                File.WriteAllText(t.Sub("Album", "folder.jpg"), "");
                File.WriteAllText(t.Sub("Album", "notes.docx"), "");
                var skipped = new System.Collections.Generic.List<string>();
                var files = MusicPipeline.ExpandSources(new[] { t.Sub("Album") }, skipped);
                Assert.Equal(2, files.Count);
                Assert.Single(skipped);
                Assert.EndsWith("notes.docx", skipped[0]);
            }
        }

        [SkippableFact]
        public async Task Converts_flac_to_aac_keeping_tags()
        {
            var tools = new ToolManager(Path.Combine(Path.GetTempPath(), "sm-no-tools"));
            Skip.If(tools.FindFfmpeg() == null, "ffmpeg not on PATH");
            using (var t = new TempDir())
            {
                var src = t.Sub("song.flac");
                File.Copy(Fx.Audio("tone.flac"), src);
                TagService.Write(src, new TrackInfo { Title = "Rain", Artist = "Mira Sen", Album = "Monsoon Tapes", TrackNumber = 4, Cover = File.ReadAllBytes(Fx.Audio("cover.png")) });
                var pipe = new MusicPipeline(tools, t.Sub("work"));
                using (var prepared = await pipe.PrepareForDeviceAsync(src, null, CancellationToken.None))
                {
                    Assert.True(prepared.Converted);
                    Assert.EndsWith(".m4a", prepared.Path);
                    var r = TagService.Read(prepared.Path, includeCover: true);
                    Assert.Equal("Rain", r.Title);
                    Assert.Equal("Mira Sen", r.Artist);
                    Assert.Equal(4u, r.TrackNumber);
                    Assert.NotNull(r.Cover);
                    Assert.Contains("mp4a", r.Codec.ToLowerInvariant());
                }
            }
        }

        [SkippableFact]
        public async Task Squares_cover_art()
        {
            var tools = new ToolManager(Path.Combine(Path.GetTempPath(), "sm-no-tools"));
            Skip.If(tools.FindFfmpeg() == null, "ffmpeg not on PATH");
            using (var t = new TempDir())
            {
                var ff = new Ffmpeg(tools.FindFfmpeg());
                await ff.SquareCoverAsync(Fx.Audio("cover.png"), t.Sub("c.jpg"), 100, CancellationToken.None);
                var b = File.ReadAllBytes(t.Sub("c.jpg"));
                Assert.Equal(0xFF, b[0]);
                Assert.Equal(0xD8, b[1]);
            }
        }

        [SkippableFact]
        public async Task Speech_aac_m4b_part_is_mono_tagged_and_cut()
        {
            var tools = new ToolManager(Path.Combine(Path.GetTempPath(), "sm-no-tools"));
            Skip.If(tools.FindFfmpeg() == null, "ffmpeg not on PATH");
            using (var t = new TempDir())
            {
                var ff = new Ffmpeg(tools.FindFfmpeg());
                var src = TagService.Read(Fx.Audio("tone.wav"));
                var outFile = t.Sub("part.m4b");
                var half = TimeSpan.FromTicks(src.Duration.Ticks / 2);
                await ff.ToSpeechAacAsync(Fx.Audio("tone.wav"), outFile, 64, TimeSpan.Zero, half, src.Duration, null, CancellationToken.None);
                TagService.Write(outFile, new TrackInfo { Title = "Talk (1 of 2)", Artist = "Speaker", Album = "Talk", Genre = "Audiobook", TrackNumber = 1, TrackCount = 2 });
                var r = TagService.Read(outFile);
                Assert.Equal("Talk (1 of 2)", r.Title);
                Assert.Equal("Audiobook", r.Genre);
                Assert.Contains("mp4a", r.Codec.ToLowerInvariant());
                Assert.InRange(r.Duration.TotalSeconds, half.TotalSeconds - 0.3, half.TotalSeconds + 0.3);
                Assert.True(ShuffleManager.Core.AudioFormats.IsDevicePlayableExtension(outFile));
            }
        }
    }
}
