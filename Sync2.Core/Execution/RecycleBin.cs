using System;
using System.IO;
using System.Runtime.InteropServices;
using Sync2.Core.Network;

namespace Sync2.Core.Execution
{
    /// <summary>
    /// Moves files to the Windows Recycle Bin via SHFileOperation without any dialogs (so it is safe in scheduled runs).
    /// The Recycle Bin exists only for fixed local drives; for network shares and removable drives the shell would
    /// delete permanently, so <see cref="IsAvailableFor"/> must be checked first.
    /// </summary>
    public static class RecycleBin
    {
        private const uint FoDelete = 3;
        private const ushort FofSilent = 0x0004;
        private const ushort FofNoConfirmation = 0x0010;
        private const ushort FofAllowUndo = 0x0040;
        private const ushort FofNoErrorUi = 0x0400;
        private const ushort Flags = FofSilent | FofNoConfirmation | FofAllowUndo | FofNoErrorUi;

        // SHFILEOPSTRUCT is packed differently on 32-bit (1) and 64-bit (8) Windows.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Op64
        {
            public IntPtr Hwnd;
            public uint Func;
            public string From;
            public string To;
            public ushort OpFlags;
            public int AnyOperationsAborted;
            public IntPtr NameMappings;
            public string ProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct Op32
        {
            public IntPtr Hwnd;
            public uint Func;
            public string From;
            public string To;
            public ushort OpFlags;
            public int AnyOperationsAborted;
            public IntPtr NameMappings;
            public string ProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        private static extern int ShFileOperation64(ref Op64 operation);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        private static extern int ShFileOperation32(ref Op32 operation);

        private static readonly object Sync = new object();

        /// <summary>True for a path on a fixed local drive (the only place where a Recycle Bin exists).</summary>
        public static bool IsAvailableFor(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                string full = Path.GetFullPath(path);
                if (NetworkConnection.IsUncPath(full))
                    return false;

                string root = Path.GetPathRoot(full);
                return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
        }

        /// <exception cref="IOException">The shell refused (the message carries the code; sharing violations keep their Win32 HResult).</exception>
        public static void Delete(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) throw new ArgumentException("Path is empty.", nameof(fullPath));

            // pFrom must end with two null characters; the marshaller supplies the second.
            string from = fullPath + "\0";
            int code;
            int aborted;

            lock (Sync)
            {
                if (IntPtr.Size == 8)
                {
                    Op64 op = new Op64();
                    op.Func = FoDelete;
                    op.From = from;
                    op.OpFlags = Flags;
                    code = ShFileOperation64(ref op);
                    aborted = op.AnyOperationsAborted;
                }
                else
                {
                    Op32 op = new Op32();
                    op.Func = FoDelete;
                    op.From = from;
                    op.OpFlags = Flags;
                    code = ShFileOperation32(ref op);
                    aborted = op.AnyOperationsAborted;
                }
            }

            if (code != 0 || aborted != 0)
            {
                // Small codes are plain Win32 errors (e.g. 32 = sharing violation); keep them recognizable.
                int hresult = code > 0 && code < 0x100 ? unchecked((int)(0x80070000u | (uint)code)) : code;
                throw new IOException("Could not move to the Recycle Bin: " + fullPath + " (code 0x" + code.ToString("X") + ")", hresult);
            }
        }
    }
}
