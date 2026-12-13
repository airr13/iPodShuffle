using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using ComIStream = System.Runtime.InteropServices.ComTypes.IStream;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace ShuffleManager.Native
{
    /// <summary>One file offered to Explorer during a drag: the name Explorer will create, and where to read it.</summary>
    internal sealed class VirtualFile
    {
        public string Name { get; set; }        // e.g. "Artist - Title.mp3"
        public string SourcePath { get; set; }  // file on the iPod
        public long Size { get; set; }
        public DateTime LastWriteUtc { get; set; }
    }

    /// <summary>
    /// Drags files out of the app as "virtual files" (FileGroupDescriptorW + FileContents), so Explorer
    /// writes them with readable names straight from the iPod, without temporary copies.
    /// </summary>
    internal static class VirtualFileDragSource
    {
        public const string InternalFormat = "ShuffleManager.InternalDrag";

        public static DragDropEffects DoDrag(IList<VirtualFile> files)
        {
            if (files.Count == 0) return DragDropEffects.None;
            Application.OleRequired();
            var data = new VirtualFileDataObject(files);
            var source = new DropSource();
            int hr = DoDragDrop(data, source, (int)DragDropEffects.Copy, out int effect);
            return hr == DRAGDROP_S_DROP ? (DragDropEffects)effect : DragDropEffects.None;
        }

        private const int DRAGDROP_S_DROP = 0x00040100, DRAGDROP_S_CANCEL = 0x00040101, DRAGDROP_S_USEDEFAULTCURSORS = 0x00040102;

        [DllImport("ole32.dll")]
        private static extern int DoDragDrop(ComIDataObject data, IDropSource source, int okEffects, out int effect);

        [DllImport("ole32.dll")]
        internal static extern void ReleaseStgMedium(ref STGMEDIUM medium);

        [ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IDropSource
        {
            [PreserveSig] int QueryContinueDrag(int fEscapePressed, int grfKeyState);
            [PreserveSig] int GiveFeedback(int dwEffect);
        }

        [ComVisible(true)]
        private sealed class DropSource : IDropSource
        {
            private const int MK_LBUTTON = 1;
            public int QueryContinueDrag(int fEscapePressed, int grfKeyState)
            {
                if (fEscapePressed != 0) return DRAGDROP_S_CANCEL;
                if ((grfKeyState & MK_LBUTTON) == 0) return DRAGDROP_S_DROP;
                return 0;
            }
            public int GiveFeedback(int dwEffect) => DRAGDROP_S_USEDEFAULTCURSORS;
        }
    }

    [ComVisible(true)]
    internal sealed class VirtualFileDataObject : ComIDataObject
    {
        private static readonly short CF_DESCRIPTOR = (short)DataFormats.GetFormat("FileGroupDescriptorW").Id;
        private static readonly short CF_CONTENTS = (short)DataFormats.GetFormat("FileContents").Id;
        private static readonly short CF_DROPEFFECT = (short)DataFormats.GetFormat("Preferred DropEffect").Id;
        private static readonly short CF_INTERNAL = (short)DataFormats.GetFormat(VirtualFileDragSource.InternalFormat).Id;

        private const int S_OK = 0, S_FALSE = 1, E_NOTIMPL = unchecked((int)0x80004001), DV_E_FORMATETC = unchecked((int)0x80040064),
            DV_E_TYMED = unchecked((int)0x80040069), DV_E_LINDEX = unchecked((int)0x80040068), OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003);

        private readonly IList<VirtualFile> _files;
        public VirtualFileDataObject(IList<VirtualFile> files) { _files = files; }

        private FORMATETC[] Formats() => new[]
        {
            Fmt(CF_DESCRIPTOR, TYMED.TYMED_HGLOBAL, -1),
            Fmt(CF_CONTENTS, TYMED.TYMED_ISTREAM, -1),
            Fmt(CF_DROPEFFECT, TYMED.TYMED_HGLOBAL, -1),
            Fmt(CF_INTERNAL, TYMED.TYMED_HGLOBAL, -1),
        };

        private static FORMATETC Fmt(short cf, TYMED tymed, int lindex) =>
            new FORMATETC { cfFormat = cf, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = lindex, ptd = IntPtr.Zero, tymed = tymed };

        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            medium = new STGMEDIUM();
            int hr = QueryGetData(ref format);
            if (hr != S_OK) Marshal.ThrowExceptionForHR(hr);

            if (format.cfFormat == CF_DESCRIPTOR)
            {
                medium.tymed = TYMED.TYMED_HGLOBAL;
                medium.unionmember = BuildDescriptor();
            }
            else if (format.cfFormat == CF_CONTENTS)
            {
                var f = _files[format.lindex];
                medium.tymed = TYMED.TYMED_ISTREAM;
                medium.unionmember = Marshal.GetComInterfaceForObject(new ManagedIStream(f.SourcePath, f.Name), typeof(ComIStream));
            }
            else if (format.cfFormat == CF_DROPEFFECT)
            {
                medium.tymed = TYMED.TYMED_HGLOBAL;
                medium.unionmember = Global(BitConverter.GetBytes((int)DragDropEffects.Copy));
            }
            else
            {
                medium.tymed = TYMED.TYMED_HGLOBAL;
                medium.unionmember = Global(new byte[] { 1 });
            }
        }

        private IntPtr BuildDescriptor()
        {
            const int FdSize = 592;
            const uint FD_FILESIZE = 0x40, FD_WRITESTIME = 0x20, FD_PROGRESSUI = 0x4000, FD_ATTRIBUTES = 0x4, FD_UNICODE = 0x80000000;
            var buf = new byte[4 + FdSize * _files.Count];
            BitConverter.GetBytes(_files.Count).CopyTo(buf, 0);
            for (int i = 0; i < _files.Count; i++)
            {
                var f = _files[i];
                int o = 4 + i * FdSize;
                BitConverter.GetBytes(FD_FILESIZE | FD_WRITESTIME | FD_PROGRESSUI | FD_ATTRIBUTES | FD_UNICODE).CopyTo(buf, o);
                BitConverter.GetBytes(0x80u).CopyTo(buf, o + 36);                   // FILE_ATTRIBUTE_NORMAL
                BitConverter.GetBytes(f.LastWriteUtc.ToFileTimeUtc()).CopyTo(buf, o + 56); // ftLastWriteTime
                BitConverter.GetBytes((uint)(f.Size >> 32)).CopyTo(buf, o + 64);
                BitConverter.GetBytes((uint)(f.Size & 0xFFFFFFFF)).CopyTo(buf, o + 68);
                var name = Encoding.Unicode.GetBytes(f.Name.Length > 259 ? f.Name.Substring(0, 259) : f.Name);
                Buffer.BlockCopy(name, 0, buf, o + 72, name.Length);
            }
            return Global(buf);
        }

        private static IntPtr Global(byte[] data)
        {
            var h = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, h, data.Length);
            return h;
        }

        public int QueryGetData(ref FORMATETC format)
        {
            if (format.dwAspect != DVASPECT.DVASPECT_CONTENT) return DV_E_FORMATETC;
            if (format.cfFormat == CF_CONTENTS)
            {
                if ((format.tymed & TYMED.TYMED_ISTREAM) == 0) return DV_E_TYMED;
                if (format.lindex < 0 || format.lindex >= _files.Count) return DV_E_LINDEX;
                return S_OK;
            }
            if (format.cfFormat == CF_DESCRIPTOR || format.cfFormat == CF_DROPEFFECT || format.cfFormat == CF_INTERNAL)
                return (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? S_OK : DV_E_TYMED;
            return DV_E_FORMATETC;
        }

        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
            return new FormatEnumerator(Formats());
        }

        public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release)
        {
            // Explorer reports results (e.g. "Performed DropEffect") here; we don't need them.
            if (release) VirtualFileDragSource.ReleaseStgMedium(ref medium);
        }

        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => Marshal.ThrowExceptionForHR(E_NOTIMPL);

        public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut)
        {
            formatOut = formatIn;
            formatOut.ptd = IntPtr.Zero;
            return E_NOTIMPL;
        }

        public int DAdvise(ref FORMATETC pFormatetc, ADVF advf, IAdviseSink adviseSink, out int connection) { connection = 0; return OLE_E_ADVISENOTSUPPORTED; }
        public void DUnadvise(int connection) => Marshal.ThrowExceptionForHR(OLE_E_ADVISENOTSUPPORTED);
        public int EnumDAdvise(out IEnumSTATDATA enumAdvise) { enumAdvise = null; return OLE_E_ADVISENOTSUPPORTED; }

        [ComVisible(true)]
        private sealed class FormatEnumerator : IEnumFORMATETC
        {
            private readonly FORMATETC[] _items;
            private int _pos;
            public FormatEnumerator(FORMATETC[] items, int pos = 0) { _items = items; _pos = pos; }
            public int Next(int celt, FORMATETC[] rgelt, int[] pceltFetched)
            {
                int n = 0;
                while (n < celt && _pos < _items.Length) rgelt[n++] = _items[_pos++];
                if (pceltFetched != null && pceltFetched.Length > 0) pceltFetched[0] = n;
                return n == celt ? S_OK : S_FALSE;
            }
            public int Skip(int celt) { _pos = Math.Min(_items.Length, _pos + celt); return _pos < _items.Length ? S_OK : S_FALSE; }
            public int Reset() { _pos = 0; return S_OK; }
            public void Clone(out IEnumFORMATETC newEnum) => newEnum = new FormatEnumerator(_items, _pos);
        }
    }

    /// <summary>
    /// Read-only COM IStream over a file. The file is opened lazily and closed as soon as it has been
    /// read to the end, so the iPod isn't left with open handles (which would block Eject).
    /// </summary>
    [ComVisible(true)]
    internal sealed class ManagedIStream : ComIStream
    {
        private readonly string _path;
        private readonly string _name;
        private readonly long _length;
        private FileStream _s;
        private long _pos;

        public ManagedIStream(string path, string name)
        {
            _path = path;
            _name = name;
            _length = new FileInfo(path).Length;
        }

        private FileStream S()
        {
            if (_s == null)
            {
                _s = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                _s.Position = _pos;
            }
            return _s;
        }

        private void CloseFile() { _s?.Dispose(); _s = null; }

        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            int total = 0;
            try
            {
                if (_pos < _length)
                {
                    var s = S();
                    while (total < cb)
                    {
                        int n = s.Read(pv, total, cb - total);
                        if (n == 0) break;
                        total += n;
                    }
                    _pos = s.Position;
                }
            }
            finally
            {
                if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, total);
                if (_pos >= _length) CloseFile();
            }
        }

        public void Seek(long offset, int origin, IntPtr plibNewPosition)
        {
            long basePos = origin == 0 ? 0 : origin == 1 ? _pos : _length;
            _pos = Math.Max(0, basePos + offset);
            if (_s != null) _s.Position = _pos;
            if (plibNewPosition != IntPtr.Zero) Marshal.WriteInt64(plibNewPosition, _pos);
        }

        public void Stat(out STATSTG stat, int flag)
        {
            stat = new STATSTG { type = 2 /*STGTY_STREAM*/, cbSize = _length, pwcsName = (flag & 1) != 0 ? null : _name };
        }

        public void Write(byte[] pv, int cb, IntPtr pcbWritten) => throw new NotSupportedException();
        public void SetSize(long libNewSize) => throw new NotSupportedException();
        public void CopyTo(ComIStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) => throw new NotSupportedException();
        public void Commit(int grfCommitFlags) { }
        public void Revert() => throw new NotSupportedException();
        public void LockRegion(long libOffset, long cb, int dwLockType) => throw new NotSupportedException();
        public void UnlockRegion(long libOffset, long cb, int dwLockType) => throw new NotSupportedException();
        public void Clone(out ComIStream ppstm) => throw new NotSupportedException();
    }
}
