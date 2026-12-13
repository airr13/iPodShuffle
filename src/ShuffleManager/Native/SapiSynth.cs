using System;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using ShuffleManager.Core.Library;

namespace ShuffleManager.Native
{
    /// <summary>
    /// Spoken names from Windows' built-in voices (SAPI), rendered as 22,050 Hz 16-bit mono PCM,
    /// the format the iPod's own clips use. Prefers an English voice.
    /// </summary>
    internal sealed class SapiSynth : ISpeechSynth
    {
        private static readonly Lazy<SapiSynth> _instance = new Lazy<SapiSynth>(() => new SapiSynth());
        public static SapiSynth Instance => _instance.Value;

        private readonly object _lock = new object();
        private readonly string _voice;

        public bool Available { get; }

        private SapiSynth()
        {
            try
            {
                using (var s = new SpeechSynthesizer())
                {
                    var voices = s.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo).ToList();
                    var pick = voices.FirstOrDefault(v => v.Culture.Name.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                               ?? voices.FirstOrDefault(v => v.Culture.TwoLetterISOLanguageName == "en")
                               ?? voices.FirstOrDefault();
                    _voice = pick?.Name;
                    Available = pick != null;
                }
            }
            catch { Available = false; }
        }

        public string VoiceName => _voice;

        public byte[] SpeakPcm(string text)
        {
            if (!Available || string.IsNullOrWhiteSpace(text)) return null;
            lock (_lock)
            {
                using (var s = new SpeechSynthesizer())
                using (var ms = new MemoryStream())
                {
                    if (_voice != null) s.SelectVoice(_voice);
                    s.Rate = 0;
                    s.Volume = 100;
                    s.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(VoiceOver.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                    s.Speak(text);
                    s.SetOutputToNull();
                    return ms.ToArray();
                }
            }
        }
    }
}
