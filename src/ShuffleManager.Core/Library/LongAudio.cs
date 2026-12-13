using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShuffleManager.Core.Media;

namespace ShuffleManager.Core.Library
{
    public enum LongAudioSplit
    {
        /// <summary>One file for the whole video.</summary>
        Whole,
        /// <summary>One file per chapter (falls back to fixed parts when the video has no chapters).</summary>
        Chapters,
        /// <summary>Fixed-length parts, so the skip button jumps ahead.</summary>
        Parts,
    }

    public sealed class LongAudioOptions
    {
        public LongAudioSplit Split { get; set; } = LongAudioSplit.Chapters;
        public TimeSpan PartLength { get; set; } = TimeSpan.FromMinutes(30);
        /// <summary>Mono AAC bitrate. 64 kbps is clear for speech and about 28 MB an hour.</summary>
        public int Kbps { get; set; } = 64;
    }

    /// <summary>One output file of a long-audio download.</summary>
    public sealed class LongAudioPart
    {
        public int Number { get; set; }
        public string Title { get; set; }
        public TimeSpan Start { get; set; }
        public TimeSpan End { get; set; }
        public TimeSpan Length => End - Start;
    }

    /// <summary>Long YouTube audio (talks, lectures, audiobooks): planning parts, naming and tagging.</summary>
    public static class LongAudio
    {
        /// <summary>Videos at least this long are offered as long audio by default.</summary>
        public static readonly TimeSpan Threshold = TimeSpan.FromMinutes(20);

        /// <summary>Approximate file size in bytes.</summary>
        public static long EstimateBytes(TimeSpan length, int kbps) => (long)(length.TotalSeconds * kbps * 1000 / 8 * 1.02);

        public static List<LongAudioPart> PlanParts(TimeSpan duration, IList<YouTubeChapter> chapters, LongAudioOptions o)
        {
            var parts = new List<LongAudioPart>();
            if (duration <= TimeSpan.Zero && chapters != null && chapters.Count > 0) duration = chapters.Max(c => c.End);
            if (o.Split == LongAudioSplit.Whole || duration <= TimeSpan.Zero)
            {
                parts.Add(new LongAudioPart { Number = 1, Start = TimeSpan.Zero, End = duration });
                return parts;
            }
            if (o.Split == LongAudioSplit.Chapters && chapters != null && chapters.Count > 1)
            {
                // Very short chapters (intros, sponsor bits) are merged into the next one.
                var merged = new List<YouTubeChapter>();
                YouTubeChapter pending = null;
                foreach (var c in chapters.OrderBy(c => c.Start))
                {
                    if (pending != null) { c.Start = pending.Start; if (string.IsNullOrWhiteSpace(c.Title)) c.Title = pending.Title; pending = null; }
                    if (c.End - c.Start < TimeSpan.FromSeconds(60) && c != chapters.Last()) { pending = c; continue; }
                    merged.Add(c);
                }
                if (pending != null && merged.Count > 0) merged[merged.Count - 1].End = pending.End;
                int n = 1;
                foreach (var c in merged)
                    parts.Add(new LongAudioPart { Number = n++, Title = string.IsNullOrWhiteSpace(c.Title) ? null : c.Title, Start = c.Start, End = c.End });
                if (parts.Count > 1) return parts;
                parts.Clear();
            }
            // Fixed parts; a short remainder (under a third of a part) joins the last one.
            var len = o.PartLength <= TimeSpan.Zero ? TimeSpan.FromMinutes(30) : o.PartLength;
            int count = Math.Max(1, (int)Math.Floor(duration.TotalSeconds / len.TotalSeconds));
            if (duration.TotalSeconds - count * len.TotalSeconds > len.TotalSeconds / 3) count++;
            for (int i = 0; i < count; i++)
            {
                var start = TimeSpan.FromTicks(len.Ticks * i);
                var end = i == count - 1 ? duration : TimeSpan.FromTicks(len.Ticks * (i + 1));
                parts.Add(new LongAudioPart { Number = i + 1, Start = start, End = end });
            }
            return parts;
        }

        /// <summary>Tags for the whole recording: the video title as title and album, the channel as artist, genre Audiobook.</summary>
        public static TrackInfo SuggestTags(YouTubeInfo info)
        {
            var title = YouTubeTitleParser.CleanTitle(info.VideoTitle ?? "Untitled");
            var channel = YouTubeTitleParser.CleanChannel(info.Channel);
            return new TrackInfo
            {
                Title = title,
                Album = title,
                Artist = channel,
                AlbumArtist = channel,
                Genre = "Audiobook",
                Year = info.UploadDate.HasValue ? (uint)info.UploadDate.Value.Year : info.Year,
                Duration = info.Duration,
            };
        }

        /// <summary>Tags for one part: "Title (2 of 5)" or "Title - Chapter name", numbered as tracks of the album.</summary>
        public static TrackInfo PartTags(TrackInfo whole, LongAudioPart part, int partCount)
        {
            var t = whole.Clone();
            t.Album = whole.Album ?? whole.Title;
            if (partCount > 1)
            {
                t.Title = part.Title != null ? (whole.Title + " - " + part.Title) : (whole.Title + " (" + part.Number + " of " + partCount + ")");
                t.TrackNumber = (uint)part.Number;
                t.TrackCount = (uint)partCount;
            }
            t.Duration = part.Length;
            return t;
        }

        /// <summary>Folder for one recording: {music}\Audiobooks\{Artist} - {Title}.</summary>
        public static string FolderFor(string musicFolder, TrackInfo whole) =>
            Path.Combine(musicFolder, "Audiobooks", FileNaming.Sanitize(whole.DisplayArtist + " - " + (whole.Album ?? whole.DisplayTitle())));

        public static string FileNameFor(TrackInfo whole, LongAudioPart part, int partCount) =>
            partCount > 1
                ? part.Number.ToString("00") + " " + FileNaming.Sanitize(part.Title ?? ("Part " + part.Number)) + ".m4b"
                : FileNaming.Sanitize(whole.DisplayTitle()) + ".m4b";
    }

}
