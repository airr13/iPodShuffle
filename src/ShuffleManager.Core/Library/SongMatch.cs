using System;
using ShuffleManager.Core.Media;

namespace ShuffleManager.Core.Library
{
    /// <summary>"Same song" test used to skip duplicates: artist, title and length to within ~3 s.</summary>
    public static class SongMatch
    {
        public static string Key(TrackInfo info, string fallbackPath = null) =>
            Key(info?.DisplayArtist, info?.DisplayTitle(fallbackPath), info?.Duration ?? TimeSpan.Zero);

        public static string Key(string artist, string title, TimeSpan duration) =>
            AudioMatcher.Normalize(artist) + "|" + AudioMatcher.Normalize(title) + "|" + (int)Math.Round(duration.TotalSeconds / 3.0);
    }
}
