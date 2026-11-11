using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Sync2.Core.Scanning
{
    /// <summary>
    /// Include/exclude filter using simple glob patterns, case-insensitive.
    /// <list type="bullet">
    /// <item><c>*</c> matches any run of characters (including '\'), <c>?</c> matches one character.</item>
    /// <item>A pattern without '\' matches the item name at any depth: <c>*.tmp</c>, <c>Thumbs.db</c>.</item>
    /// <item>A pattern containing '\' matches the whole relative path: <c>src\*.bak</c>.</item>
    /// <item>A leading '\' anchors the pattern at the root: <c>\Temp\</c> matches only the top-level Temp folder.</item>
    /// <item>A trailing '\' restricts the pattern to folders and everything below them: <c>obj\</c>.</item>
    /// </list>
    /// Include patterns apply to files only; folders are always traversed unless excluded.
    /// </summary>
    public sealed class GlobFilter
    {
        private sealed class Pattern
        {
            public Regex Regex;
            public bool DirectoryOnly;
            public bool MatchFullPath;
        }

        private readonly List<Pattern> _include;
        private readonly List<Pattern> _exclude;

        public GlobFilter(IEnumerable<string> includePatterns, IEnumerable<string> excludePatterns)
        {
            _include = Parse(includePatterns);
            _exclude = Parse(excludePatterns);
        }

        /// <summary>Splits user input such as "*.tmp; ~$*; obj\" into separate patterns (';' or new line).</summary>
        public static IEnumerable<string> SplitPatterns(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new string[0];
            return text.Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>True when the file or folder matches an exclude pattern (directly or via a parent folder).</summary>
        public bool IsExcluded(string relativePath, bool isDirectory)
        {
            foreach (Pattern p in _exclude)
            {
                if (Matches(p, relativePath, isDirectory))
                    return true;
            }
            return false;
        }

        /// <summary>True when the file passes both the exclude and the include lists.</summary>
        public bool IsFileIncluded(string relativePath)
        {
            if (IsExcluded(relativePath, false))
                return false;
            if (_include.Count == 0)
                return true;

            foreach (Pattern p in _include)
            {
                if (Matches(p, relativePath, false))
                    return true;
            }
            return false;
        }

        private static List<Pattern> Parse(IEnumerable<string> patterns)
        {
            List<Pattern> result = new List<Pattern>();
            if (patterns == null)
                return result;

            foreach (string raw in patterns)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string text = raw.Trim().Replace('/', '\\');

                bool directoryOnly = text.EndsWith("\\", StringComparison.Ordinal);
                if (directoryOnly)
                    text = text.TrimEnd('\\');

                bool anchored = text.StartsWith("\\", StringComparison.Ordinal);
                if (anchored)
                    text = text.TrimStart('\\');

                if (text.Length == 0)
                    continue;

                Pattern p = new Pattern();
                p.DirectoryOnly = directoryOnly;
                p.MatchFullPath = anchored || text.IndexOf('\\') >= 0;
                p.Regex = GlobToRegex(text);
                result.Add(p);
            }
            return result;
        }

        private static Regex GlobToRegex(string glob)
        {
            StringBuilder sb = new StringBuilder("^");
            foreach (char c in glob)
            {
                if (c == '*')
                    sb.Append(".*");
                else if (c == '?')
                    sb.Append('.');
                else
                    sb.Append(Regex.Escape(c.ToString()));
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool Matches(Pattern p, string relativePath, bool isDirectory)
        {
            if (!p.DirectoryOnly)
                return TestOne(p, relativePath);

            // Folder pattern: test every folder prefix of the path, e.g. "a\b\c.txt" -> "a", "a\b",
            // plus the path itself when it is a folder.
            int start = 0;
            while (true)
            {
                int sep = relativePath.IndexOf('\\', start);
                if (sep < 0)
                    return isDirectory && TestOne(p, relativePath);

                if (TestOne(p, relativePath.Substring(0, sep)))
                    return true;
                start = sep + 1;
            }
        }

        private static bool TestOne(Pattern p, string path)
        {
            string subject = p.MatchFullPath ? path : Path.GetFileName(path);
            return p.Regex.IsMatch(subject);
        }
    }
}
