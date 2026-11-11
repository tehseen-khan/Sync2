using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Sync2.Core.Execution
{
    /// <summary>Free-space query that also works for UNC paths (DriveInfo does not).</summary>
    public static class DiskSpace
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(string directoryName, out ulong freeBytesAvailable,
                                                      out ulong totalBytes, out ulong totalFreeBytes);

        /// <summary>
        /// Free bytes available to the current user at <paramref name="directory"/>.
        /// Returns false when the figure cannot be determined (the caller should then skip the check).
        /// </summary>
        public static bool TryGetFreeBytes(string directory, out long freeBytes)
        {
            freeBytes = 0;
            if (string.IsNullOrEmpty(directory))
                return false;

            try
            {
                string path = directory.EndsWith("\\", StringComparison.Ordinal) ? directory : directory + "\\";
                ulong available;
                ulong total;
                ulong totalFree;
                if (!GetDiskFreeSpaceEx(path, out available, out total, out totalFree))
                    return false;

                freeBytes = available > long.MaxValue ? long.MaxValue : (long)available;
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>Thrown before any change is made when a destination volume cannot hold the planned copies/backups.</summary>
    public sealed class InsufficientDiskSpaceException : Exception
    {
        public InsufficientDiskSpaceException(string location, long requiredBytes, long availableBytes)
            : base(string.Format(CultureInfo.InvariantCulture,
                                 "Not enough free space on {0}: {1:N0} bytes required, {2:N0} available.",
                                 location, requiredBytes, availableBytes))
        {
            Location = location;
            RequiredBytes = requiredBytes;
            AvailableBytes = availableBytes;
        }

        public string Location { get; }
        public long RequiredBytes { get; }
        public long AvailableBytes { get; }
    }
}
