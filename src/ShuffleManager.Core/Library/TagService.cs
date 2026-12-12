using System;
using System.IO;
using System.Linq;

namespace ShuffleManager.Core.Library
{
    /// <summary>Reads and writes tags with TagLib#. All errors are turned into plain-language exceptions.</summary>
    public static class TagService
    {
        public static TrackInfo Read(string path, bool includeCover = false)
        {
            var info = new TrackInfo();
            try
            {
                using (var f = TagLib.File.Create(path))
                {
                    var t = f.Tag;
                    info.Title = t.Title;
                    info.Artist = t.Performers?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? t.AlbumArtists?.FirstOrDefault();
                    info.AlbumArtist = t.AlbumArtists?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                    info.Album = t.Album;
                    info.Genre = t.Genres?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                    info.Year = t.Year;
                    info.TrackNumber = t.Track;
                    info.TrackCount = t.TrackCount;
                    info.DiscNumber = t.Disc;
                    if (f.Properties != null)
                    {
                        info.Duration = f.Properties.Duration;
                        info.Codec = string.Join(", ", f.Properties.Codecs.Where(c => c != null).Select(c => c.Description));
                    }
                    if (includeCover && t.Pictures != null && t.Pictures.Length > 0)
                    {
                        var pic = t.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? t.Pictures[0];
                        info.Cover = pic.Data?.Data;
                        info.CoverMime = pic.MimeType;
                    }
                }
            }
            catch (Exception)
            {
                // Unreadable tags are not fatal: fall back to the file name.
                if (string.IsNullOrEmpty(info.Title)) info.Title = Path.GetFileNameWithoutExtension(path);
            }
            return info;
        }

        /// <summary>Writes every field of <paramref name="info"/> into the file. Null/empty fields clear the tag.</summary>
        public static void Write(string path, TrackInfo info, bool writeCover = true)
        {
            try
            {
                using (var f = TagLib.File.Create(path))
                {
                    var t = f.Tag;
                    t.Title = NullIfEmpty(info.Title);
                    t.Performers = Arr(info.Artist);
                    t.AlbumArtists = Arr(info.AlbumArtist);
                    t.Album = NullIfEmpty(info.Album);
                    t.Genres = Arr(info.Genre);
                    t.Year = info.Year;
                    t.Track = info.TrackNumber;
                    t.TrackCount = info.TrackCount;
                    t.Disc = info.DiscNumber;
                    if (writeCover)
                    {
                        if (info.Cover != null && info.Cover.Length > 0)
                        {
                            var pic = new TagLib.Picture(new TagLib.ByteVector(info.Cover))
                            {
                                Type = TagLib.PictureType.FrontCover,
                                MimeType = info.CoverMime ?? GuessMime(info.Cover),
                                Description = "Cover",
                            };
                            t.Pictures = new TagLib.IPicture[] { pic };
                        }
                        else t.Pictures = new TagLib.IPicture[0];
                    }
                    f.Save();
                }
            }
            catch (Exception ex)
            {
                throw new IOException("Couldn't write the song details into \"" + Path.GetFileName(path) + "\": " + ex.Message, ex);
            }
        }

        /// <summary>Copies all tags and cover art from one file to another (used after conversion).</summary>
        public static void Copy(string from, string to, TrackInfo overrides = null)
        {
            var info = overrides ?? Read(from, includeCover: true);
            if (overrides != null && overrides.Cover == null)
            {
                var src = Read(from, includeCover: true);
                info = overrides.Clone();
                info.Cover = src.Cover;
                info.CoverMime = src.CoverMime;
            }
            Write(to, info);
        }

        public static string GuessMime(byte[] data)
        {
            if (data != null && data.Length > 4 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G') return "image/png";
            return "image/jpeg";
        }

        private static string NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string[] Arr(string s) => string.IsNullOrWhiteSpace(s) ? new string[0] : new[] { s.Trim() };
    }
}
