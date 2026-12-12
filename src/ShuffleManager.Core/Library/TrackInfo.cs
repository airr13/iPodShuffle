using System;
using System.IO;

namespace ShuffleManager.Core.Library
{
    /// <summary>Song metadata as shown in the app and written to tags.</summary>
    public sealed class TrackInfo
    {
        public string Title { get; set; }
        public string Artist { get; set; }
        public string AlbumArtist { get; set; }
        public string Album { get; set; }
        public string Genre { get; set; }
        public uint Year { get; set; }
        public uint TrackNumber { get; set; }
        public uint TrackCount { get; set; }
        public uint DiscNumber { get; set; }
        public TimeSpan Duration { get; set; }
        /// <summary>Cover art (JPEG/PNG bytes), or null.</summary>
        public byte[] Cover { get; set; }
        public string CoverMime { get; set; }

        /// <summary>Codec description from the file header, e.g. "MPEG-4 Audio (alac)".</summary>
        public string Codec { get; set; }

        public string DisplayTitle(string fallbackPath = null) =>
            !string.IsNullOrWhiteSpace(Title) ? Title.Trim() :
            fallbackPath != null ? Path.GetFileNameWithoutExtension(fallbackPath) : "Unknown title";

        public string DisplayArtist => !string.IsNullOrWhiteSpace(Artist) ? Artist.Trim() : !string.IsNullOrWhiteSpace(AlbumArtist) ? AlbumArtist.Trim() : "Unknown artist";
        public string DisplayAlbum => !string.IsNullOrWhiteSpace(Album) ? Album.Trim() : "Unknown album";
        public string DisplayGenre => !string.IsNullOrWhiteSpace(Genre) ? Genre.Trim() : "Unknown genre";

        public TrackInfo Clone() => (TrackInfo)MemberwiseClone();
    }
}
