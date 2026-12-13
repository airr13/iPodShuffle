using System;
using System.IO;

namespace ShuffleManager.Tests
{
    internal sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "smtest-" + Guid.NewGuid().ToString("N"));
        public TempDir() { Directory.CreateDirectory(Path); }
        public string Sub(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts));
        public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
    }

    internal static class Fx
    {
        public static string Dir => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures");
        public static string Audio(string name) => System.IO.Path.Combine(Dir, "audio", name);

        /// <summary>Creates a minimal fake iPod (iPod_Control folders) in a temp dir.</summary>
        public static TempDir FakeIpod()
        {
            var t = new TempDir();
            Directory.CreateDirectory(t.Sub("iPod_Control", "iTunes"));
            Directory.CreateDirectory(t.Sub("iPod_Control", "Music"));
            return t;
        }
    }

    internal static class ArrayExt
    {
        public static T[] Concat<T>(this T[] a, T[] b)
        {
            var r = new T[a.Length + b.Length];
            a.CopyTo(r, 0); b.CopyTo(r, a.Length);
            return r;
        }
    }
}
