using System;
using System.Collections.Generic;
using System.IO;

namespace Sync2.Core.Models
{
    /// <summary>
    /// One source folder of a multi-source backup profile. <see cref="Name"/> is the sub-folder it gets in the
    /// destination (and the first segment of every relative path of that source).
    /// </summary>
    public sealed class SourceFolder
    {
        public SourceFolder()
        {
            FolderPath = string.Empty;
            Name = string.Empty;
        }

        public SourceFolder(string folderPath, string name)
        {
            FolderPath = folderPath ?? string.Empty;
            Name = name ?? string.Empty;
        }

        public string FolderPath { get; set; }
        public string Name { get; set; }

        public SourceFolder Clone()
        {
            return new SourceFolder(FolderPath, Name);
        }

        /// <summary>A destination folder name must be usable as a single Windows folder name.</summary>
        public static bool IsValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..")
                return false;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
            return !name.EndsWith(" ", StringComparison.Ordinal) && !name.EndsWith(".", StringComparison.Ordinal);
        }

        /// <summary>
        /// Proposes a destination folder name from the source path (its last folder name, "Drive_D" for a drive root),
        /// made unique among <paramref name="existingNames"/> by appending " (2)", " (3)", ...
        /// </summary>
        public static string SuggestName(string folderPath, IEnumerable<string> existingNames)
        {
            string trimmed = (folderPath ?? string.Empty).Trim().TrimEnd('\\', '/');

            string leaf;
            if (trimmed.Length == 2 && trimmed[1] == ':')
                leaf = "Drive_" + char.ToUpperInvariant(trimmed[0]);
            else
                leaf = Path.GetFileName(trimmed);

            if (string.IsNullOrEmpty(leaf))
                leaf = "Source";

            foreach (char invalid in Path.GetInvalidFileNameChars())
                leaf = leaf.Replace(invalid, '_');
            leaf = leaf.TrimEnd(' ', '.');
            if (leaf.Length == 0)
                leaf = "Source";

            HashSet<string> taken = new HashSet<string>(existingNames ?? new string[0], StringComparer.OrdinalIgnoreCase);
            string name = leaf;
            int counter = 2;
            while (taken.Contains(name))
            {
                name = leaf + " (" + counter + ")";
                counter++;
            }
            return name;
        }
    }
}
