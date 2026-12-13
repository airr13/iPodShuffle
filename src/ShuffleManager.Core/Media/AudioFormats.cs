using System;
using System.Collections.Generic;
using System.IO;

namespace ShuffleManager.Core
{
    public static class AudioFormats
    {
        /// <summary>Extensions the shuffle can play directly (subject to codec check for .m4a).</summary>
        public static readonly HashSet<string> DevicePlayable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".m4a", ".m4b", ".wav" };

        /// <summary>Extensions we can convert with ffmpeg.</summary>
        public static readonly HashSet<string> Convertible = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".flac", ".ogg", ".oga", ".opus", ".webm", ".wma", ".aiff", ".aif", ".ape", ".wv", ".mka", ".mp4", ".aac", ".alac", ".mp2", ".ac3", ".dsf" };

        public static bool IsDevicePlayableExtension(string path) => DevicePlayable.Contains(Path.GetExtension(path));

        public static bool IsSupportedInput(string path)
        {
            var e = Path.GetExtension(path);
            return DevicePlayable.Contains(e) || Convertible.Contains(e);
        }
    }
}
