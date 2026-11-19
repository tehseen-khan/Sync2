using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Sync2.Core.Backups;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Scanning;

namespace Sync2.Core.Execution
{
    /// <summary>
    /// Executes the authorized actions of a <see cref="SyncPlan"/>.
    /// <list type="bullet">
    /// <item>Order: file deletions, folder creations, moves/renames, file copies, folder deletions (deepest first).
    /// Only the file-copy phase runs in parallel (<see cref="ExecutorOptions.ParallelCopies"/>); everything else is sequential.</item>
    /// <item>Copies go to a <c>.sync2tmp</c> file next to the target and are renamed into place, so an
    /// interrupted copy never leaves a half-written file under the real name.</item>
    /// <item>The file being replaced is moved into the backup folder (or the Recycle Bin) only after the new copy is complete;
    /// if the final rename fails, the old file is moved back from the backup folder.</item>
    /// <item>Per-item failures (locked file, access denied, network error after retries) are recorded and
    /// the run continues. Cancellation returns a report instead of throwing.</item>
    /// </list>
    /// </summary>
    public sealed class SyncExecutor
    {
        private const int CopyBufferSize = 1024 * 1024;
        private const long FreeSpaceMargin = 1024 * 1024;
        private const int MaxParallelism = 32;

        /// <summary>Marks a failure that retrying cannot fix.</summary>
        private sealed class NonRetryableIOException : IOException
        {
            public NonRetryableIOException(string message) : base(message)
            {
            }
        }

        /// <summary>Marks a deliberate skip (not an error).</summary>
        private sealed class SkipException : Exception
        {
            public SkipException(string message) : base(message)
            {
            }
        }

        /// <summary>Bytes counted so far for one file copy (so a retry or failure can take them back).</summary>
        private sealed class CopyCounter
        {
            public long Bytes;
        }

        private sealed class OrderedActions
        {
            public readonly List<SyncAction> Before = new List<SyncAction>();
            public readonly List<SyncAction> Copies = new List<SyncAction>();
            public readonly List<SyncAction> After = new List<SyncAction>();

            public List<SyncAction> All()
            {
                List<SyncAction> all = new List<SyncAction>(Before.Count + Copies.Count + After.Count);
                all.AddRange(Before);
                all.AddRange(Copies);
                all.AddRange(After);
                return all;
            }
        }

        private sealed class RunState : IDisposable
        {
            public readonly ThreadLocal<byte[]> Buffers = new ThreadLocal<byte[]>(() => new byte[CopyBufferSize]);
            public readonly Stopwatch Clock = Stopwatch.StartNew();
            public readonly object ReportLock = new object();
            public IProgress<ExecutionProgress> Progress;
            public long LastReportMs = -1000;

            public int ActionsDone;
            public int ActionsTotal;
            public string CurrentPath;
            public long BytesDone;
            public long BytesTotal;
            public long CurrentFileBytes;
            public long CurrentFileSize;

            public void Report(bool force)
            {
                if (Progress == null)
                    return;

                lock (ReportLock)
                {
                    long now = Clock.ElapsedMilliseconds;
                    if (!force && now - LastReportMs < 100)
                        return;

                    LastReportMs = now;
                    Progress.Report(new ExecutionProgress(Volatile.Read(ref ActionsDone), ActionsTotal, CurrentPath,
                                                          Interlocked.Read(ref BytesDone), BytesTotal,
                                                          Interlocked.Read(ref CurrentFileBytes), CurrentFileSize));
                }
            }

            public void Dispose()
            {
                Buffers.Dispose();
            }
        }

        public Task<ExecutionReport> ExecuteAsync(SyncPlan plan, ExecutorOptions options,
                                                  IProgress<ExecutionProgress> progress,
                                                  CancellationToken cancellationToken)
        {
            // The token is deliberately not passed to Task.Run: Execute reports cancellation in its result.
            return Task.Run(() => Execute(plan, options, progress, cancellationToken));
        }

        /// <exception cref="InsufficientDiskSpaceException">Raised before any change is made.</exception>
        /// <exception cref="InvalidOperationException">Recycle Bin requested but not available (before any change).</exception>
        public ExecutionReport Execute(SyncPlan plan, ExecutorOptions options,
                                       IProgress<ExecutionProgress> progress,
                                       CancellationToken cancellationToken)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (options == null) throw new ArgumentNullException(nameof(options));

            DateTime started = DateTime.UtcNow;
            OrderedActions ordered = OrderActions(plan);
            List<SyncAction> all = ordered.All();

            using (RunState state = new RunState())
            {
                state.Progress = progress;
                state.ActionsTotal = all.Count;
                foreach (SyncAction action in all)
                    state.BytesTotal += action.BytesToCopy;

                if (!options.DryRun)
                {
                    if (options.Backup != null)
                        options.Backup.EnsureRoot();
                    if (options.Backup == null && options.UseRecycleBin)
                        CheckRecycleBin(all, options);
                    if (options.CheckFreeSpace)
                        CheckFreeSpace(all, options);
                }

                List<ActionResult> results = new List<ActionResult>(all.Count);
                object logLock = new object();

                bool cancelled = RunSequential(ordered.Before, options, state, cancellationToken, results, logLock);
                if (!cancelled)
                    cancelled = RunCopies(ordered.Copies, options, state, cancellationToken, results, logLock);
                if (!cancelled)
                    cancelled = RunSequential(ordered.After, options, state, cancellationToken, results, logLock);

                state.Report(true);
                return new ExecutionReport(started, DateTime.UtcNow, results, all.Count, cancelled, options.DryRun);
            }
        }

        // ---- Running the phases --------------------------------------------------------------

        /// <returns>True when the run was cancelled.</returns>
        private bool RunSequential(List<SyncAction> actions, ExecutorOptions options, RunState state,
                                   CancellationToken ct, List<ActionResult> results, object logLock)
        {
            foreach (SyncAction action in actions)
            {
                if (ct.IsCancellationRequested)
                    return true;

                state.CurrentPath = action.RelativePath;
                state.Report(false);

                ActionResult result = ExecuteOne(action, options, state, ct);
                results.Add(result);
                Interlocked.Increment(ref state.ActionsDone);
                LogResult(options, result, logLock);

                if (result.Status == ActionStatus.Cancelled)
                    return true;
            }
            return false;
        }

        private bool RunCopies(List<SyncAction> copies, ExecutorOptions options, RunState state,
                               CancellationToken ct, List<ActionResult> results, object logLock)
        {
            int degree = Math.Min(Math.Max(1, options.ParallelCopies), MaxParallelism);
            if (degree == 1 || copies.Count < 2)
                return RunSequential(copies, options, state, ct, results, logLock);

            ActionResult[] slots = new ActionResult[copies.Count];
            int cancelledFlag = 0;

            ParallelOptions parallelOptions = new ParallelOptions();
            parallelOptions.MaxDegreeOfParallelism = degree;

            try
            {
                Parallel.For(0, copies.Count, parallelOptions, (index, loopState) =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        loopState.Stop();
                        return;
                    }

                    SyncAction action = copies[index];
                    state.CurrentPath = action.RelativePath;
                    state.Report(false);

                    ActionResult result = ExecuteOne(action, options, state, ct);
                    slots[index] = result;
                    Interlocked.Increment(ref state.ActionsDone);
                    LogResult(options, result, logLock);

                    if (result.Status == ActionStatus.Cancelled)
                    {
                        Interlocked.Exchange(ref cancelledFlag, 1);
                        loopState.Stop();
                    }
                });
            }
            catch (AggregateException ex)
            {
                ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw();
            }

            bool anyNotRun = false;
            foreach (ActionResult slot in slots)
            {
                if (slot == null)
                    anyNotRun = true;
                else
                    results.Add(slot);
            }

            return cancelledFlag == 1 || (anyNotRun && ct.IsCancellationRequested);
        }

        private static void LogResult(ExecutorOptions options, ActionResult result, object logLock)
        {
            if (options.Log == null)
                return;

            lock (logLock)
            {
                options.Log(result.ToString());
            }
        }

        // ---- Ordering and pre-flight ---------------------------------------------------------

        private static OrderedActions OrderActions(SyncPlan plan)
        {
            List<SyncAction> authorized = plan.Actions
                .Where(a => a.Authorized && a.Type != SyncActionType.None)
                .ToList();

            OrderedActions ordered = new OrderedActions();
            ordered.Before.AddRange(authorized.Where(a => a.IsDeletion && !a.IsDirectory));
            ordered.Before.AddRange(authorized.Where(a => a.IsCopy && a.IsDirectory).OrderBy(a => Depth(a.RelativePath)));
            ordered.Before.AddRange(authorized.Where(a => a.IsMove).OrderBy(a => Depth(a.RelativePath)));
            ordered.Copies.AddRange(authorized.Where(a => a.IsCopy && !a.IsDirectory));
            ordered.After.AddRange(authorized.Where(a => a.IsDeletion && a.IsDirectory)
                                             .OrderByDescending(a => Depth(a.RelativePath)));
            return ordered;
        }

        private static int Depth(string relativePath)
        {
            int depth = 0;
            foreach (char c in relativePath)
            {
                if (c == '\\')
                    depth++;
            }
            return depth;
        }

        private static void CheckRecycleBin(List<SyncAction> actions, ExecutorOptions options)
        {
            bool leftNeeded = false;
            bool rightNeeded = false;

            foreach (SyncAction action in actions)
            {
                FileEntry removed = action.IsDeletion ? action.Source : action.Target;
                if (removed == null || removed.IsDirectory)
                    continue;

                if (action.Type == SyncActionType.DeleteLeft || action.Type == SyncActionType.CopyRightToLeft)
                    leftNeeded = true;
                else
                    rightNeeded = true;
            }

            List<string> roots = new List<string>();
            if (leftNeeded)
                roots.AddRange(options.LeftRoots.RootPaths);
            if (rightNeeded)
                roots.Add(options.RightRoot);

            foreach (string root in roots)
            {
                if (!RecycleBin.IsAvailableFor(root))
                    throw new InvalidOperationException(
                        "The Recycle Bin is not available for " + root + " (network or removable drive). " +
                        "Choose a backup folder or permanent deletion in the profile. Nothing was changed.");
            }
        }

        private static void CheckFreeSpace(List<SyncAction> actions, ExecutorOptions options)
        {
            Dictionary<string, long> needed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> probes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (SyncAction action in actions)
            {
                if (action.IsCopy && action.BytesToCopy > 0)
                {
                    string destinationRoot = action.Type == SyncActionType.CopyLeftToRight
                        ? options.RightRoot : options.LeftRoot;
                    AddRequirement(needed, probes, destinationRoot, action.BytesToCopy);
                }

                if (options.Backup == null)
                    continue;

                // File that will be moved into the backup folder, and the side it currently lives on.
                FileEntry backedUp = action.IsDeletion ? action.Source : action.Target;
                if (backedUp == null || backedUp.IsDirectory || backedUp.Size == 0)
                    continue;

                bool onLeft = action.Type == SyncActionType.DeleteLeft || action.Type == SyncActionType.CopyRightToLeft;
                string sideRoot = onLeft ? options.LeftRoot : options.RightRoot;
                if (!SameVolume(sideRoot, options.Backup.Root))
                    AddRequirement(needed, probes, options.Backup.Root, backedUp.Size);
            }

            foreach (KeyValuePair<string, long> entry in needed)
            {
                long free;
                string probe = probes[entry.Key];
                if (DiskSpace.TryGetFreeBytes(probe, out free) && free < entry.Value + FreeSpaceMargin)
                    throw new InsufficientDiskSpaceException(probe, entry.Value, free);
            }
        }

        private static void AddRequirement(Dictionary<string, long> needed, Dictionary<string, string> probes,
                                           string root, long bytes)
        {
            string key = Path.GetPathRoot(Path.GetFullPath(root)) ?? root;
            long current;
            needed.TryGetValue(key, out current);
            needed[key] = current + bytes;
            if (!probes.ContainsKey(key))
                probes[key] = root;
        }

        private static bool SameVolume(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)),
                                 StringComparison.OrdinalIgnoreCase);
        }

        // ---- One action ----------------------------------------------------------------------

        private ActionResult ExecuteOne(SyncAction action, ExecutorOptions options, RunState state,
                                        CancellationToken ct)
        {
            ActionResult result = new ActionResult(action, ActionStatus.Succeeded, null);
            try
            {
                if (!options.DryRun && options.VerifyUnchanged)
                {
                    string problem = Verify(action, options);
                    if (problem != null)
                        return new ActionResult(action, ActionStatus.Skipped, problem);
                }

                switch (action.Type)
                {
                    case SyncActionType.CopyLeftToRight:
                    case SyncActionType.CopyRightToLeft:
                        Copy(action, options, result, state, ct);
                        break;
                    case SyncActionType.DeleteLeft:
                    case SyncActionType.DeleteRight:
                        Delete(action, options, result, ct);
                        break;
                    case SyncActionType.MoveOnLeft:
                    case SyncActionType.MoveOnRight:
                        Move(action, options, result, ct);
                        break;
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                return new ActionResult(action, ActionStatus.Cancelled, "Cancelled");
            }
            catch (SkipException ex)
            {
                return new ActionResult(action, ActionStatus.Skipped, ex.Message);
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                return new ActionResult(action, ActionStatus.Skipped, "File is in use by another process");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                                       || ex is ArgumentException || ex is NotSupportedException)
            {
                return new ActionResult(action, ActionStatus.Failed, ex.Message);
            }
        }

        private static bool IsSharingViolation(IOException ex)
        {
            int code = ex.HResult & 0xFFFF;
            return code == 32 || code == 33; // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
        }

        private static string LeftFull(ExecutorOptions o, string relativePath)
        {
            return o.LeftRoots.Resolve(relativePath);
        }

        private static string RightFull(ExecutorOptions o, string relativePath)
        {
            return Path.Combine(o.RightRoot, relativePath);
        }

        private static string LeftPath(ExecutorOptions o, SyncAction a)
        {
            return LeftFull(o, a.RelativePath);
        }

        private static string RightPath(ExecutorOptions o, SyncAction a)
        {
            return RightFull(o, a.RelativePath);
        }

        /// <summary>Returns a reason when disk state no longer matches what the user reviewed, otherwise null.</summary>
        private static string Verify(SyncAction action, ExecutorOptions o)
        {
            string leftPath = LeftPath(o, action);
            string rightPath = RightPath(o, action);

            switch (action.Type)
            {
                case SyncActionType.CopyLeftToRight:
                    return VerifyEntry(leftPath, action.Item.Left, "Source", o)
                           ?? VerifyOtherSide(rightPath, action.Item.Right, "Target", o);
                case SyncActionType.CopyRightToLeft:
                    return VerifyEntry(rightPath, action.Item.Right, "Source", o)
                           ?? VerifyOtherSide(leftPath, action.Item.Left, "Target", o);
                case SyncActionType.DeleteLeft:
                    return VerifyEntry(leftPath, action.Item.Left, "Item", o);
                case SyncActionType.DeleteRight:
                    return VerifyEntry(rightPath, action.Item.Right, "Item", o);
                case SyncActionType.MoveOnRight:
                    return VerifyEntry(RightFull(o, action.MoveFrom.RelativePath), action.MoveFrom.Right, "Item to move", o)
                           ?? VerifyEntry(leftPath, action.Item.Left, "Counterpart", o)
                           ?? VerifyOtherSide(rightPath, null, "Destination", o);
                case SyncActionType.MoveOnLeft:
                    return VerifyEntry(LeftFull(o, action.MoveFrom.RelativePath), action.MoveFrom.Left, "Item to move", o)
                           ?? VerifyEntry(rightPath, action.Item.Right, "Counterpart", o)
                           ?? VerifyOtherSide(leftPath, null, "Destination", o);
                default:
                    return null;
            }
        }

        private static string VerifyOtherSide(string path, FileEntry expected, string label, ExecutorOptions o)
        {
            if (expected != null)
                return VerifyEntry(path, expected, label, o);

            return File.Exists(path) || Directory.Exists(path)
                ? label + " appeared since comparison; compare again"
                : null;
        }

        private static string VerifyEntry(string path, FileEntry expected, string label, ExecutorOptions o)
        {
            if (expected.IsDirectory)
                return Directory.Exists(path) ? null : label + " folder is missing or of a different type";

            FileInfo info = new FileInfo(path);
            if (!info.Exists)
                return label + " is missing or of a different type";

            if (info.Length != expected.Size
                || !TimeComparison.AreEqual(info.LastWriteTimeUtc, expected.LastWriteUtc, o.CompareOptions))
                return label + " changed since comparison; compare again";

            return null;
        }

        // ---- Move ----------------------------------------------------------------------------

        /// <summary>Renames a file or folder on one side so it matches the other side's layout. No data is copied.</summary>
        private void Move(SyncAction action, ExecutorOptions o, ActionResult result, CancellationToken ct)
        {
            bool onRight = action.Type == SyncActionType.MoveOnRight;
            string from = onRight ? RightFull(o, action.MoveFrom.RelativePath) : LeftFull(o, action.MoveFrom.RelativePath);
            string to = onRight ? RightFull(o, action.RelativePath) : LeftFull(o, action.RelativePath);
            FileEntry moved = action.Source;

            result.Message = "Moved from " + action.MoveFrom.RelativePath;
            result.TargetSize = moved.Size;
            result.TargetLastWriteUtc = moved.LastWriteUtc;

            if (o.DryRun)
            {
                result.Message = "Dry run: " + result.Message;
                return;
            }

            Retry(() =>
            {
                string parent = Path.GetDirectoryName(to);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                if (moved.IsDirectory)
                    Directory.Move(from, to);
                else
                    File.Move(from, to);
            }, o, ct);

            if (!moved.IsDirectory)
            {
                FileInfo info = new FileInfo(to);
                result.TargetSize = info.Length;
                result.TargetLastWriteUtc = info.LastWriteTimeUtc;
            }
        }

        // ---- Copy ----------------------------------------------------------------------------

        private void Copy(SyncAction action, ExecutorOptions o, ActionResult result, RunState st,
                          CancellationToken ct)
        {
            bool leftToRight = action.Type == SyncActionType.CopyLeftToRight;
            string sourcePath = leftToRight ? LeftPath(o, action) : RightPath(o, action);
            string targetPath = leftToRight ? RightPath(o, action) : LeftPath(o, action);
            FileEntry source = action.Source;

            if (o.DryRun)
            {
                result.Message = "Dry run: no changes made";
                result.TargetSize = source.Size;
                result.TargetLastWriteUtc = source.LastWriteUtc;
                Interlocked.Add(ref st.BytesDone, source.Size);
                return;
            }

            if (source.IsDirectory)
                CopyDirectory(action, targetPath, o, result, ct);
            else
                CopyFile(action, sourcePath, targetPath, o, result, st, ct);
        }

        private void CopyDirectory(SyncAction action, string targetPath, ExecutorOptions o, ActionResult result,
                                   CancellationToken ct)
        {
            FileEntry existing = action.Target;
            if (existing != null && !existing.IsDirectory)
                RemoveExisting(existing, targetPath, action.RelativePath, o, result, ct);

            Retry(() => Directory.CreateDirectory(targetPath), o, ct);
            result.TargetSize = 0;
            result.TargetLastWriteUtc = action.Source.LastWriteUtc;
        }

        private void CopyFile(SyncAction action, string sourcePath, string targetPath, ExecutorOptions o,
                              ActionResult result, RunState st, CancellationToken ct)
        {
            FileEntry source = action.Source;
            FileEntry existing = action.Target;
            string tempPath = targetPath + FolderScanner.TempFileExtension;
            bool completed = false;
            bool existingRemoved = false;
            CopyCounter counter = new CopyCounter();

            st.CurrentFileSize = source.Size;
            Interlocked.Exchange(ref st.CurrentFileBytes, 0);

            try
            {
                Retry(() => Directory.CreateDirectory(Path.GetDirectoryName(targetPath)), o, ct);
                Retry(() => CopyToTemp(sourcePath, tempPath, source, st, counter, ct), o, ct);

                if (existing != null)
                {
                    RemoveExisting(existing, targetPath, action.RelativePath, o, result, ct);
                    existingRemoved = true;
                }

                Retry(() => File.Move(tempPath, targetPath), o, ct);
                completed = true;
            }
            finally
            {
                if (!completed)
                {
                    Interlocked.Add(ref st.BytesDone, -counter.Bytes);
                    counter.Bytes = 0;
                    TryDelete(tempPath);

                    // Put the old version back if the new one could not be moved into place.
                    if (existingRemoved && result.BackupPath != null && !File.Exists(targetPath)
                        && TryMove(result.BackupPath, targetPath))
                        result.BackupPath = null;
                }
                Interlocked.Exchange(ref st.CurrentFileBytes, 0);
            }

            FinalizeTarget(source, targetPath, result);
        }

        private static void CopyToTemp(string sourcePath, string tempPath, FileEntry source, RunState st,
                                       CopyCounter counter, CancellationToken ct)
        {
            // A retry starts from scratch, so take back what the failed attempt had counted.
            Interlocked.Add(ref st.BytesDone, -counter.Bytes);
            counter.Bytes = 0;

            byte[] buffer = st.Buffers.Value;
            long copied = 0;
            using (FileStream input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read,
                                                     FileShare.ReadWrite | FileShare.Delete, CopyBufferSize,
                                                     FileOptions.SequentialScan))
            using (FileStream output = new FileStream(tempPath, FileMode.Create, FileAccess.Write,
                                                      FileShare.None, CopyBufferSize, FileOptions.SequentialScan))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    copied += read;
                    counter.Bytes += read;
                    Interlocked.Add(ref st.BytesDone, read);
                    Interlocked.Exchange(ref st.CurrentFileBytes, counter.Bytes);
                    st.Report(false);
                }
            }

            if (copied != source.Size)
                throw new IOException("Source file changed while it was being copied: " + sourcePath);

            File.SetLastWriteTimeUtc(tempPath, source.LastWriteUtc);
        }

        /// <summary>
        /// Moves the file being replaced into the backup folder or the Recycle Bin (or deletes it when neither is
        /// configured).
        /// </summary>
        private static void RemoveExisting(FileEntry existing, string targetPath, string relativePath,
                                           ExecutorOptions o, ActionResult result, CancellationToken ct)
        {
            if (existing.IsDirectory)
            {
                // A folder being replaced by a file: only allowed when it is empty.
                Retry(() =>
                {
                    if (Directory.EnumerateFileSystemEntries(targetPath).Any())
                        throw new NonRetryableIOException("Target is a folder that is not empty: " + targetPath);
                    Directory.Delete(targetPath);
                }, o, ct);
                return;
            }

            Retry(() => RemoveFile(targetPath, relativePath, BackupKind.Overwritten, o, result), o, ct);
        }

        /// <summary>Backup folder, Recycle Bin or permanent deletion, as configured.</summary>
        private static void RemoveFile(string path, string relativePath, BackupKind kind, ExecutorOptions o,
                                       ActionResult result)
        {
            ClearReadOnly(path);

            if (o.Backup != null)
            {
                result.BackupPath = o.Backup.BackupFile(path, relativePath, kind);
            }
            else if (o.UseRecycleBin)
            {
                RecycleBin.Delete(path);
                result.Message = "Moved to the Recycle Bin";
            }
            else
            {
                File.Delete(path);
            }
        }

        private static void FinalizeTarget(FileEntry source, string targetPath, ActionResult result)
        {
            try
            {
                FileAttributes keep = source.Attributes
                    & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);
                File.SetAttributes(targetPath, keep == 0 ? FileAttributes.Normal : keep);
            }
            catch (IOException)
            {
                result.Message = "Copied, but file attributes could not be set";
            }
            catch (UnauthorizedAccessException)
            {
                result.Message = "Copied, but file attributes could not be set";
            }

            FileInfo info = new FileInfo(targetPath);
            result.TargetSize = info.Length;
            result.TargetLastWriteUtc = info.LastWriteTimeUtc;
        }

        // ---- Delete --------------------------------------------------------------------------

        private void Delete(SyncAction action, ExecutorOptions o, ActionResult result, CancellationToken ct)
        {
            string path = action.Type == SyncActionType.DeleteLeft ? LeftPath(o, action) : RightPath(o, action);

            if (o.DryRun)
            {
                result.Message = "Dry run: no changes made";
                return;
            }

            if (action.Source.IsDirectory)
            {
                Retry(() =>
                {
                    if (!Directory.Exists(path))
                        return;
                    if (Directory.EnumerateFileSystemEntries(path).Any())
                        throw new SkipException("Folder not empty (contains excluded or unplanned items); left in place");

                    DirectoryInfo directory = new DirectoryInfo(path);
                    if ((directory.Attributes & FileAttributes.ReadOnly) != 0)
                        directory.Attributes &= ~FileAttributes.ReadOnly;
                    directory.Delete();
                }, o, ct);
                return;
            }

            Retry(() => RemoveFile(path, action.RelativePath, BackupKind.Deleted, o, result), o, ct);
        }

        // ---- Helpers -------------------------------------------------------------------------

        /// <summary>
        /// Runs <paramref name="action"/>, retrying transient IOExceptions with exponential backoff.
        /// Missing files/folders, long paths and <see cref="NonRetryableIOException"/> fail immediately.
        /// </summary>
        private static void Retry(Action action, ExecutorOptions o, CancellationToken ct)
        {
            int attempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    action();
                    return;
                }
                catch (IOException ex) when (IsTransient(ex) && attempt < o.MaxRetries)
                {
                    attempt++;
                    TimeSpan delay = TimeSpan.FromMilliseconds(o.RetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
                    if (ct.WaitHandle.WaitOne(delay))
                        throw new OperationCanceledException(ct);
                }
            }
        }

        private static bool IsTransient(IOException ex)
        {
            return !(ex is FileNotFoundException || ex is DirectoryNotFoundException
                     || ex is PathTooLongException || ex is NonRetryableIOException);
        }

        private static void ClearReadOnly(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static bool TryMove(string from, string to)
        {
            try
            {
                File.Move(from, to);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
