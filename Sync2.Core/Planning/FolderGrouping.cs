using System;
using System.Collections.Generic;
using System.Linq;
using Sync2.Core.Models;

namespace Sync2.Core.Planning
{
    /// <summary>
    /// A folder that exists on only one side together with everything inside it, all planned the same way. The review
    /// grid can show it as one row so it can be checked, unchecked or redirected as a unit.
    /// </summary>
    public sealed class FolderGroup
    {
        internal FolderGroup(DiffItem root, SyncAction rootAction, List<DiffItem> memberItems,
                             List<SyncAction> memberActions, int fileCount, int folderCount, long totalBytes)
        {
            Root = root;
            RootAction = rootAction;
            MemberItems = memberItems;
            MemberActions = memberActions;
            FileCount = fileCount;
            FolderCount = folderCount;
            TotalBytes = totalBytes;
        }

        public DiffItem Root { get; }
        public SyncAction RootAction { get; }

        /// <summary>Everything below the root folder (files and sub-folders), without the root itself.</summary>
        public IReadOnlyList<DiffItem> MemberItems { get; }

        /// <summary>The planned actions of <see cref="MemberItems"/>, in the same order.</summary>
        public IReadOnlyList<SyncAction> MemberActions { get; }

        public int FileCount { get; }
        public int FolderCount { get; }
        public long TotalBytes { get; }

        /// <summary>The root folder's action followed by all member actions.</summary>
        public IEnumerable<SyncAction> AllActions()
        {
            yield return RootAction;
            foreach (SyncAction action in MemberActions)
                yield return action;
        }
    }

    public static class FolderGrouping
    {
        /// <summary>
        /// Finds the outermost folders that exist on one side only and whose whole content has the same difference
        /// type and the same planned action (type and conflict flag). A folder with any deviating item, or an empty
        /// folder, is not grouped; a deeper uniform sub-folder of it still can be.
        /// </summary>
        /// <param name="diffs">The comparison result (all items).</param>
        /// <param name="actions">Planned actions by relative path (case-insensitive).</param>
        public static IReadOnlyList<FolderGroup> Build(IReadOnlyList<DiffItem> diffs, IDictionary<string, SyncAction> actions)
        {
            if (diffs == null) throw new ArgumentNullException(nameof(diffs));
            if (actions == null) throw new ArgumentNullException(nameof(actions));

            Dictionary<string, List<DiffItem>> children = new Dictionary<string, List<DiffItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (DiffItem item in diffs)
            {
                string parent = ParentOf(item.RelativePath);
                List<DiffItem> list;
                if (!children.TryGetValue(parent, out list))
                {
                    list = new List<DiffItem>();
                    children[parent] = list;
                }
                list.Add(item);
            }

            // Deepest folders first, so a folder can rely on the verdict for its sub-folders.
            List<DiffItem> candidates = diffs
                .Where(d => d.IsDirectory && (d.Type == DiffType.LeftOnly || d.Type == DiffType.RightOnly)
                            && actions.ContainsKey(d.RelativePath))
                .OrderByDescending(d => Depth(d.RelativePath))
                .ToList();

            HashSet<string> uniform = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DiffItem folder in candidates)
            {
                SyncAction folderAction = actions[folder.RelativePath];
                bool ok = true;

                List<DiffItem> kids;
                if (children.TryGetValue(folder.RelativePath, out kids))
                {
                    foreach (DiffItem kid in kids)
                    {
                        SyncAction kidAction;
                        if (kid.Type != folder.Type
                            || !actions.TryGetValue(kid.RelativePath, out kidAction)
                            || kidAction.Type != folderAction.Type
                            || kidAction.IsConflict != folderAction.IsConflict
                            || (kid.IsDirectory && !uniform.Contains(kid.RelativePath)))
                        {
                            ok = false;
                            break;
                        }
                    }
                }

                if (ok)
                    uniform.Add(folder.RelativePath);
            }

            List<FolderGroup> groups = new List<FolderGroup>();
            foreach (DiffItem folder in candidates.Where(c => uniform.Contains(c.RelativePath)
                                                              && !uniform.Contains(ParentOf(c.RelativePath))))
            {
                FolderGroup group = Collect(folder, actions[folder.RelativePath], children, actions);
                if (group != null)
                    groups.Add(group);
            }

            groups.Sort((a, b) => string.Compare(a.Root.RelativePath, b.Root.RelativePath, StringComparison.OrdinalIgnoreCase));
            return groups;
        }

        private static FolderGroup Collect(DiffItem root, SyncAction rootAction,
                                           Dictionary<string, List<DiffItem>> children, IDictionary<string, SyncAction> actions)
        {
            List<DiffItem> memberItems = new List<DiffItem>();
            List<SyncAction> memberActions = new List<SyncAction>();
            int files = 0;
            int folders = 0;
            long bytes = 0;

            Stack<string> pending = new Stack<string>();
            pending.Push(root.RelativePath);
            while (pending.Count > 0)
            {
                List<DiffItem> kids;
                if (!children.TryGetValue(pending.Pop(), out kids))
                    continue;

                foreach (DiffItem kid in kids)
                {
                    memberItems.Add(kid);
                    memberActions.Add(actions[kid.RelativePath]);

                    if (kid.IsDirectory)
                    {
                        folders++;
                        pending.Push(kid.RelativePath);
                    }
                    else
                    {
                        files++;
                        bytes += (kid.Left ?? kid.Right).Size;
                    }
                }
            }

            if (memberItems.Count == 0)
                return null; // an empty folder is just a folder row

            return new FolderGroup(root, rootAction, memberItems, memberActions, files, folders, bytes);
        }

        private static string ParentOf(string path)
        {
            int index = path.LastIndexOf('\\');
            return index < 0 ? string.Empty : path.Substring(0, index);
        }

        private static int Depth(string path)
        {
            int depth = 0;
            foreach (char c in path)
            {
                if (c == '\\')
                    depth++;
            }
            return depth;
        }
    }
}
