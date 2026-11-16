using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sync2.Core.Models;

namespace Sync2.Core.Scanning
{
    /// <summary>
    /// Maps the relative paths of one side to real folders. A single root maps <c>sub\a.txt</c> to
    /// <c>root\sub\a.txt</c>. A multi root (several source folders) treats the first path segment as the source's
    /// name: <c>Docs\sub\a.txt</c> maps to <c>&lt;folder of source "Docs"&gt;\sub\a.txt</c>.
    /// </summary>
    public sealed class RootSet
    {
        private readonly string _single;
        private readonly Dictionary<string, string> _byName;

        private RootSet(string single, Dictionary<string, string> byName)
        {
            _single = single;
            _byName = byName;
        }

        public static RootSet Single(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            return new RootSet(path, null);
        }

        public static RootSet Multi(IEnumerable<SourceFolder> sources)
        {
            if (sources == null) throw new ArgumentNullException(nameof(sources));

            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (SourceFolder source in sources)
                map[source.Name] = Path.GetFullPath(source.FolderPath);

            if (map.Count == 0)
                throw new ArgumentException("At least one source folder is required.", nameof(sources));
            return new RootSet(null, map);
        }

        public bool IsMulti
        {
            get { return _single == null; }
        }

        /// <summary>The root folder(s) on disk.</summary>
        public IEnumerable<string> RootPaths
        {
            get { return IsMulti ? _byName.Values.ToList() : new List<string> { _single }; }
        }

        /// <summary>Short text for logs and messages.</summary>
        public string Description
        {
            get
            {
                return IsMulti
                    ? _byName.Count + " source folders (" + string.Join(", ", _byName.Keys) + ")"
                    : _single;
            }
        }

        /// <exception cref="InvalidOperationException">Multi root: the first segment is not a known source name.</exception>
        public string Resolve(string relativePath)
        {
            if (relativePath == null) throw new ArgumentNullException(nameof(relativePath));

            if (!IsMulti)
                return relativePath.Length == 0 ? _single : Path.Combine(_single, relativePath);

            int separator = relativePath.IndexOf('\\');
            string name = separator < 0 ? relativePath : relativePath.Substring(0, separator);

            string root;
            if (!_byName.TryGetValue(name, out root))
                throw new InvalidOperationException("No source folder is mapped to \"" + name + "\".");

            return separator < 0 ? root : Path.Combine(root, relativePath.Substring(separator + 1));
        }
    }
}
