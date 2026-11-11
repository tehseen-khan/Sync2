using System;

namespace Sync2.Core.Models
{
    /// <summary>
    /// One row of the comparison result: a relative path with its left/right entries and classification.
    /// </summary>
    public sealed class DiffItem
    {
        public DiffItem(string relativePath, FileEntry left, FileEntry right, DiffType type, string note)
        {
            if (relativePath == null) throw new ArgumentNullException(nameof(relativePath));
            if (left == null && right == null)
                throw new ArgumentException("At least one side must exist.");

            RelativePath = relativePath;
            Left = left;
            Right = right;
            Type = type;
            Note = note;
        }

        public string RelativePath { get; }

        /// <summary>Null when the path does not exist on the left.</summary>
        public FileEntry Left { get; }

        /// <summary>Null when the path does not exist on the right.</summary>
        public FileEntry Right { get; }

        public DiffType Type { get; }

        /// <summary>Human-readable detail (why it is a conflict or error); may be null.</summary>
        public string Note { get; }

        /// <summary>True when the path is a file on one side and a folder on the other.</summary>
        public bool HasTypeMismatch
        {
            get { return Left != null && Right != null && Left.IsDirectory != Right.IsDirectory; }
        }

        /// <summary>Directory flag of the left entry if present, otherwise of the right entry.</summary>
        public bool IsDirectory
        {
            get { return (Left ?? Right).IsDirectory; }
        }

        public override string ToString()
        {
            return Type + ": " + RelativePath;
        }
    }
}
