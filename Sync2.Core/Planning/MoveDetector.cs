using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sync2.Core.Comparison;
using Sync2.Core.Models;

namespace Sync2.Core.Planning
{
    public sealed class MoveDetectionOptions
    {
        public bool Enabled { get; set; }

        /// <summary>
        /// Compares the content of the left file at the first relative path with the right file at the second one.
        /// Needed to confirm renames and ambiguous matches; when null only unambiguous same-name moves are detected.
        /// </summary>
        public Func<string, string, bool> ContentVerifier { get; set; }
    }

    /// <summary>A move found by <see cref="MoveDetector"/>; the planner turns it into one move action.</summary>
    public sealed class DetectedMove
    {
        internal DetectedMove(DiffItem to, DiffItem from, SyncActionType type, List<MovedPair> members, HashSet<string> consumed)
        {
            To = to;
            From = from;
            Type = type;
            Members = members;
            ConsumedPaths = consumed;
        }

        /// <summary>The item at the new path (exists on the side that did NOT get renamed).</summary>
        public DiffItem To { get; }

        /// <summary>The item at the old path (exists on the side to be renamed).</summary>
        public DiffItem From { get; }

        public SyncActionType Type { get; }

        /// <summary>For a folder move: every item inside, old path to new path.</summary>
        public IReadOnlyList<MovedPair> Members { get; }

        /// <summary>Comparison items whose own actions are replaced by this move (everything except <see cref="To"/>).</summary>
        public IReadOnlyCollection<string> ConsumedPaths { get; }
    }

    /// <summary>
    /// Finds files and folders that were moved or renamed: an item that exists only on one side at one path and an
    /// item on the other side at another path with the same size and modification time.
    /// <list type="bullet">
    /// <item>Unique match with the same file name: trusted. Rename, or several look-alikes: confirmed by content.</item>
    /// <item>Mirror: the left layout wins, the move is replayed on the right.</item>
    /// <item>Update and both two-way modes: the last-sync snapshot proves which side moved; without it nothing is detected.
    /// Update only ever changes the right side.</item>
    /// <item>A folder whose whole content moved together becomes one folder move.</item>
    /// </list>
    /// </summary>
    public sealed class MoveDetector
    {
        private enum Side
        {
            None,
            OnRight,
            OnLeft
        }

        private sealed class FilePair
        {
            public DiffItem Left;
            public DiffItem Right;
            public Side Side;
            public bool Consumed;
        }

        private readonly CompareOptions _options;

        public MoveDetector(CompareOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public IReadOnlyList<DetectedMove> Detect(IReadOnlyList<DiffItem> diffs, SyncMode mode, SyncSnapshot snapshot,
                                                  MoveDetectionOptions moveOptions)
        {
            List<DetectedMove> result = new List<DetectedMove>();
            if (diffs == null || moveOptions == null || !moveOptions.Enabled)
                return result;
            if (mode != SyncMode.Mirror && snapshot == null)
                return result;

            List<FilePair> pairs = FindFilePairs(diffs, moveOptions);
            foreach (FilePair pair in pairs)
                pair.Side = Decide(pair, mode, snapshot);
            pairs = pairs.Where(p => p.Side != Side.None).ToList();
            if (pairs.Count == 0)
                return result;

            DetectFolderMoves(diffs, pairs, mode, snapshot, result);

            foreach (FilePair pair in pairs.Where(p => !p.Consumed))
                result.Add(FileMove(pair));
            return result;
        }

        // ---- Pairing files ----------------------------------------------------------------

        private List<FilePair> FindFilePairs(IReadOnlyList<DiffItem> diffs, MoveDetectionOptions moveOptions)
        {
            List<DiffItem> leftFiles = diffs.Where(d => d.Type == DiffType.LeftOnly && !d.IsDirectory && d.Left.Size > 0).ToList();
            List<DiffItem> rightFiles = diffs.Where(d => d.Type == DiffType.RightOnly && !d.IsDirectory && d.Right.Size > 0).ToList();

            List<FilePair> pairs = new List<FilePair>();
            if (leftFiles.Count == 0 || rightFiles.Count == 0)
                return pairs;

            Dictionary<long, List<DiffItem>> rightBySize = new Dictionary<long, List<DiffItem>>();
            foreach (DiffItem right in rightFiles)
            {
                List<DiffItem> list;
                if (!rightBySize.TryGetValue(right.Right.Size, out list))
                {
                    list = new List<DiffItem>();
                    rightBySize[right.Right.Size] = list;
                }
                list.Add(right);
            }

            Dictionary<DiffItem, List<DiffItem>> leftCandidates = new Dictionary<DiffItem, List<DiffItem>>();
            Dictionary<DiffItem, List<DiffItem>> rightCandidates = new Dictionary<DiffItem, List<DiffItem>>();
            foreach (DiffItem left in leftFiles)
            {
                List<DiffItem> sameSize;
                if (!rightBySize.TryGetValue(left.Left.Size, out sameSize))
                    continue;

                foreach (DiffItem right in sameSize)
                {
                    if (!TimeComparison.AreEqual(left.Left.LastWriteUtc, right.Right.LastWriteUtc, _options))
                        continue;

                    AddEdge(leftCandidates, left, right);
                    AddEdge(rightCandidates, right, left);
                }
            }

            foreach (DiffItem left in leftFiles)
            {
                List<DiffItem> candidates;
                if (!leftCandidates.TryGetValue(left, out candidates))
                    continue;

                DiffItem match = null;
                if (candidates.Count == 1 && rightCandidates[candidates[0]].Count == 1)
                {
                    // Unique look-alike. A rename (different name) has to be confirmed by content.
                    DiffItem only = candidates[0];
                    if (SameName(left, only) || Verify(moveOptions, left, only))
                        match = only;
                }
                else
                {
                    // Several look-alikes: pair only a unique same-name partner, and only after a content check.
                    List<DiffItem> named = candidates.Where(r => SameName(left, r)).ToList();
                    if (named.Count == 1)
                    {
                        DiffItem partner = named[0];
                        int reverse = rightCandidates[partner].Count(l => SameName(l, partner));
                        if (reverse == 1 && Verify(moveOptions, left, partner))
                            match = partner;
                    }
                }

                if (match != null)
                    pairs.Add(new FilePair { Left = left, Right = match });
            }

            return pairs;
        }

        private static void AddEdge(Dictionary<DiffItem, List<DiffItem>> graph, DiffItem from, DiffItem to)
        {
            List<DiffItem> list;
            if (!graph.TryGetValue(from, out list))
            {
                list = new List<DiffItem>();
                graph[from] = list;
            }
            list.Add(to);
        }

        private static bool Verify(MoveDetectionOptions moveOptions, DiffItem left, DiffItem right)
        {
            return moveOptions.ContentVerifier != null
                   && moveOptions.ContentVerifier(left.RelativePath, right.RelativePath);
        }

        private static bool SameName(DiffItem a, DiffItem b)
        {
            return string.Equals(Path.GetFileName(a.RelativePath), Path.GetFileName(b.RelativePath),
                                 StringComparison.OrdinalIgnoreCase);
        }

        // ---- Which side moved ---------------------------------------------------------------

        private Side Decide(FilePair pair, SyncMode mode, SyncSnapshot snapshot)
        {
            if (mode == SyncMode.Mirror)
                return Side.OnRight; // left is master: make the right layout match it

            SnapshotEntry atLeftPath;
            SnapshotEntry atRightPath;
            bool knownAtLeftPath = snapshot.TryGetEntry(pair.Left.RelativePath, out atLeftPath);
            bool knownAtRightPath = snapshot.TryGetEntry(pair.Right.RelativePath, out atRightPath);

            // The right path existed at the last sync and both sides still match what was recorded there: the left
            // side moved the file to its new path.
            if (knownAtRightPath && !knownAtLeftPath && !atRightPath.IsDirectory
                && !SnapshotCompare.Changed(pair.Right.Right, atRightPath, false, _options)
                && !SnapshotCompare.Changed(pair.Left.Left, atRightPath, true, _options))
                return Side.OnRight;

            // The opposite: the right side moved it. Update mode never changes the left side.
            if (knownAtLeftPath && !knownAtRightPath && !atLeftPath.IsDirectory
                && !SnapshotCompare.Changed(pair.Left.Left, atLeftPath, true, _options)
                && !SnapshotCompare.Changed(pair.Right.Right, atLeftPath, false, _options))
                return mode == SyncMode.Update ? Side.None : Side.OnLeft;

            return Side.None;
        }

        // ---- Folder moves -------------------------------------------------------------------

        private void DetectFolderMoves(IReadOnlyList<DiffItem> diffs, List<FilePair> pairs, SyncMode mode,
                                       SyncSnapshot snapshot, List<DetectedMove> result)
        {
            Dictionary<string, List<DiffItem>> children = BuildChildren(diffs);
            Dictionary<string, FilePair> byLeftPath = pairs.ToDictionary(p => p.Left.RelativePath, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, DiffItem> rightOnlyFolders = diffs
                .Where(d => d.IsDirectory && d.Type == DiffType.RightOnly)
                .ToDictionary(d => d.RelativePath, StringComparer.OrdinalIgnoreCase);
            List<DiffItem> leftFolders = diffs
                .Where(d => d.IsDirectory && d.Type == DiffType.LeftOnly)
                .OrderBy(d => Depth(d.RelativePath))
                .ToList();

            HashSet<string> insideCollapsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (DiffItem leftFolder in leftFolders)
            {
                if (insideCollapsed.Contains(leftFolder.RelativePath))
                    continue;

                List<DiffItem> leftContent = Descendants(leftFolder.RelativePath, children);
                if (leftContent.Count == 0)
                    continue;

                // Find the right-hand folder through one paired file: same remainder below the folder.
                DiffItem anchor = leftContent.FirstOrDefault(d => !d.IsDirectory && byLeftPath.ContainsKey(d.RelativePath)
                                                                  && !byLeftPath[d.RelativePath].Consumed);
                if (anchor == null)
                    continue;

                string remainder = anchor.RelativePath.Substring(leftFolder.RelativePath.Length + 1);
                string rightFilePath = byLeftPath[anchor.RelativePath].Right.RelativePath;
                string suffix = "\\" + remainder;
                if (rightFilePath.Length <= suffix.Length
                    || !rightFilePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                DiffItem rightFolder;
                if (!rightOnlyFolders.TryGetValue(rightFilePath.Substring(0, rightFilePath.Length - suffix.Length), out rightFolder))
                    continue;

                List<DiffItem> rightContent = Descendants(rightFolder.RelativePath, children);
                if (rightContent.Count != leftContent.Count)
                    continue;

                Dictionary<string, DiffItem> rightByPath = rightContent.ToDictionary(d => d.RelativePath, StringComparer.OrdinalIgnoreCase);
                List<KeyValuePair<DiffItem, DiffItem>> matched = new List<KeyValuePair<DiffItem, DiffItem>>();
                List<FilePair> filePairs = new List<FilePair>();
                bool ok = true;

                foreach (DiffItem leftItem in leftContent)
                {
                    string relative = leftItem.RelativePath.Substring(leftFolder.RelativePath.Length + 1);
                    DiffItem rightItem;
                    if (!rightByPath.TryGetValue(rightFolder.RelativePath + "\\" + relative, out rightItem)
                        || leftItem.IsDirectory != rightItem.IsDirectory
                        || leftItem.Type != DiffType.LeftOnly || rightItem.Type != DiffType.RightOnly)
                    {
                        ok = false;
                        break;
                    }

                    if (!leftItem.IsDirectory)
                    {
                        FilePair pair;
                        if (!byLeftPath.TryGetValue(leftItem.RelativePath, out pair) || pair.Consumed
                            || !string.Equals(pair.Right.RelativePath, rightItem.RelativePath, StringComparison.OrdinalIgnoreCase))
                        {
                            ok = false;
                            break;
                        }
                        filePairs.Add(pair);
                    }

                    matched.Add(new KeyValuePair<DiffItem, DiffItem>(leftItem, rightItem));
                }

                if (!ok || filePairs.Count == 0)
                    continue;

                Side side = filePairs[0].Side;
                if (filePairs.Any(p => p.Side != side))
                    continue;

                if (mode != SyncMode.Mirror)
                {
                    // Folders are recorded in the snapshot too: the old path must be known, the new one not.
                    SnapshotEntry ignored;
                    bool knownLeft = snapshot.TryGetEntry(leftFolder.RelativePath, out ignored);
                    bool knownRight = snapshot.TryGetEntry(rightFolder.RelativePath, out ignored);
                    bool consistent = side == Side.OnRight ? (knownRight && !knownLeft) : (knownLeft && !knownRight);
                    if (!consistent)
                        continue;
                }

                bool onRight = side == Side.OnRight;
                DiffItem to = onRight ? leftFolder : rightFolder;
                DiffItem from = onRight ? rightFolder : leftFolder;

                List<MovedPair> members = new List<MovedPair>();
                HashSet<string> consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { from.RelativePath };
                foreach (KeyValuePair<DiffItem, DiffItem> item in matched)
                {
                    members.Add(onRight ? new MovedPair(item.Value, item.Key) : new MovedPair(item.Key, item.Value));
                    consumed.Add(item.Key.RelativePath);
                    consumed.Add(item.Value.RelativePath);
                    insideCollapsed.Add(item.Key.RelativePath);
                }

                insideCollapsed.Add(leftFolder.RelativePath);
                foreach (FilePair pair in filePairs)
                    pair.Consumed = true;

                result.Add(new DetectedMove(to, from, onRight ? SyncActionType.MoveOnRight : SyncActionType.MoveOnLeft,
                                            members, consumed));
            }
        }

        private static DetectedMove FileMove(FilePair pair)
        {
            bool onRight = pair.Side == Side.OnRight;
            DiffItem to = onRight ? pair.Left : pair.Right;
            DiffItem from = onRight ? pair.Right : pair.Left;
            HashSet<string> consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { from.RelativePath };

            return new DetectedMove(to, from, onRight ? SyncActionType.MoveOnRight : SyncActionType.MoveOnLeft,
                                    new List<MovedPair>(), consumed);
        }

        private static Dictionary<string, List<DiffItem>> BuildChildren(IReadOnlyList<DiffItem> diffs)
        {
            Dictionary<string, List<DiffItem>> children = new Dictionary<string, List<DiffItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (DiffItem item in diffs)
            {
                int index = item.RelativePath.LastIndexOf('\\');
                string parent = index < 0 ? string.Empty : item.RelativePath.Substring(0, index);

                List<DiffItem> list;
                if (!children.TryGetValue(parent, out list))
                {
                    list = new List<DiffItem>();
                    children[parent] = list;
                }
                list.Add(item);
            }
            return children;
        }

        private static List<DiffItem> Descendants(string folderPath, Dictionary<string, List<DiffItem>> children)
        {
            List<DiffItem> result = new List<DiffItem>();
            Stack<string> pending = new Stack<string>();
            pending.Push(folderPath);

            while (pending.Count > 0)
            {
                List<DiffItem> kids;
                if (!children.TryGetValue(pending.Pop(), out kids))
                    continue;

                foreach (DiffItem kid in kids)
                {
                    result.Add(kid);
                    if (kid.IsDirectory)
                        pending.Push(kid.RelativePath);
                }
            }
            return result;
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
