using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ShuffleManager.Core.Device;

namespace ShuffleManager.Core.Library
{
    /// <summary>Text to speech, as 16-bit mono PCM at <see cref="VoiceOver.SampleRate"/> Hz.</summary>
    public interface ISpeechSynth
    {
        bool Available { get; }
        byte[] SpeakPcm(string text);
    }

    /// <summary>
    /// The 4th-gen shuffle's spoken names. A clip is a WAV in iPod_Control\Speakable\Tracks (or
    /// \Playlists) named by the item's 8-byte dbid read as a little-endian number in upper-case hex.
    /// iTunes writes them as 22,050 Hz 16-bit mono PCM with a "FLLR" chunk so the audio starts at
    /// byte 4096; new clips follow the same layout.
    /// </summary>
    public static class VoiceOver
    {
        public const int SampleRate = 22050;

        public static string ClipName(byte[] dbid)
        {
            if (dbid == null || dbid.Length != 8) throw new ArgumentException("A dbid is 8 bytes.", nameof(dbid));
            var sb = new StringBuilder(16);
            for (int i = 7; i >= 0; i--) sb.Append(dbid[i].ToString("X2"));
            return sb.ToString();
        }

        public static string TracksFolder(IpodDevice d) => Path.Combine(d.ControlPath, "Speakable", "Tracks");
        public static string PlaylistsFolder(IpodDevice d) => Path.Combine(d.ControlPath, "Speakable", "Playlists");

        /// <summary>Wraps PCM samples in a WAV laid out like iTunes' clips (fmt, FLLR padding, data at 4096).</summary>
        public static byte[] Wav(byte[] pcm)
        {
            const int headerTarget = 4096;
            int fmtChunk = 8 + 16, riffHead = 12, dataHead = 8;
            int fillerBody = headerTarget - riffHead - fmtChunk - 8 - dataHead; // 4044, like iTunes
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(4 + fmtChunk + 8 + fillerBody + dataHead + pcm.Length);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1);              // PCM
                w.Write((short)1);              // mono
                w.Write(SampleRate);
                w.Write(SampleRate * 2);        // byte rate
                w.Write((short)2);              // block align
                w.Write((short)16);             // bits
                w.Write(Encoding.ASCII.GetBytes("FLLR"));
                w.Write(fillerBody);
                w.Write(new byte[fillerBody]);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(pcm.Length);
                w.Write(pcm);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>The words a track is announced with: "Title, Artist" (as iTunes does), or just the title.</summary>
        public static string TrackText(TrackInfo info, string fallbackPath = null)
        {
            var title = info?.DisplayTitle(fallbackPath) ?? "Unknown title";
            var artist = info != null && (!string.IsNullOrWhiteSpace(info.Artist) || !string.IsNullOrWhiteSpace(info.AlbumArtist)) ? info.DisplayArtist : null;
            return artist != null ? title + ", " + artist : title;
        }

        /// <summary>
        /// Writes a clip for every item that doesn't have one yet. Existing clips (including the
        /// ones iTunes made) are never touched. Returns how many clips were written.
        /// </summary>
        public static int WriteMissing(IpodDevice device, IEnumerable<(byte[] dbid, string text)> tracks, IEnumerable<(byte[] dbid, string text)> playlists,
            ISpeechSynth synth, CancellationToken ct = default(CancellationToken))
        {
            if (synth == null || !synth.Available) return 0;
            int written = 0;
            void Write(string folder, byte[] dbid, string text)
            {
                if (dbid == null || dbid.Length != 8 || dbid.All(b => b == 0) || string.IsNullOrWhiteSpace(text)) return;
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(folder, ClipName(dbid) + ".wav");
                if (File.Exists(path)) return;
                var pcm = synth.SpeakPcm(text);
                if (pcm == null || pcm.Length == 0) return;
                Directory.CreateDirectory(folder);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, Wav(pcm));
                File.Move(tmp, path);
                written++;
            }
            foreach (var t in tracks) Write(TracksFolder(device), t.dbid, t.text);
            foreach (var p in playlists) Write(PlaylistsFolder(device), p.dbid, p.text);
            return written;
        }

        /// <summary>Deletes a clip (used when a playlist is renamed or removed). Track clips are left alone.</summary>
        public static void DeletePlaylistClip(IpodDevice device, byte[] dbid)
        {
            try
            {
                var path = Path.Combine(PlaylistsFolder(device), ClipName(dbid) + ".wav");
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }
}
