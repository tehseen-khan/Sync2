using System;
using System.IO;

namespace Sync2.Core.Models
{
    /// <summary>
    /// Immutable description of one file or directory found by the scanner.
    /// </summary>
    public sealed class FileEntry
    {
        public FileEntry(string relativePath, bool isDirectory, long size,
                         DateTime lastWriteUtc, FileAttributes attributes)
        {
            if (relativePath == null) throw new ArgumentNullException(nameof(relativePath));

            RelativePath = relativePath;
            IsDirectory = isDirectory;
            Size = isDirectory ? 0L : size;
            LastWriteUtc = lastWriteUtc;
            Attributes = attributes;
        }

        /// <summary>Path relative to the scan root, using '\' separators, no leading separator.</summary>
        public string RelativePath { get; }

        public bool IsDirectory { get; }

        /// <summary>Size in bytes; always 0 for directories.</summary>
        public long Size { get; }

        public DateTime LastWriteUtc { get; }

        public FileAttributes Attributes { get; }

        public string Name => Path.GetFileName(RelativePath);

        public override string ToString()
        {
            return (IsDirectory ? "[D] " : "[F] ") + RelativePath;
        }
    }
}
