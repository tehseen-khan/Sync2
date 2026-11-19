using System;
using Sync2.Core.Backups;
using Sync2.Core.Comparison;
using Sync2.Core.Scanning;

namespace Sync2.Core.Execution
{
    public sealed class ExecutorOptions
    {
        public ExecutorOptions(string leftRoot, string rightRoot)
        {
            if (string.IsNullOrWhiteSpace(leftRoot)) throw new ArgumentException("Left folder is empty.", nameof(leftRoot));
            if (string.IsNullOrWhiteSpace(rightRoot)) throw new ArgumentException("Right folder is empty.", nameof(rightRoot));

            LeftRoot = leftRoot;
            RightRoot = rightRoot;
            LeftRoots = RootSet.Single(leftRoot);
            CompareOptions = new CompareOptions();
            MaxRetries = 3;
            RetryDelay = TimeSpan.FromMilliseconds(500);
            CheckFreeSpace = true;
            VerifyUnchanged = true;
            ParallelCopies = 1;
        }

        /// <summary>Left folder (for a multi-source backup: any source folder; only used for disk-space checks).</summary>
        public string LeftRoot { get; }

        public string RightRoot { get; }

        /// <summary>
        /// How relative paths map to real left-side files. Defaults to <see cref="LeftRoot"/>; set a multi root for
        /// a multi-source backup.
        /// </summary>
        public RootSet LeftRoots { get; set; }

        /// <summary>
        /// Where overwritten and deleted files go. When null, overwritten files are replaced and deleted
        /// files are removed permanently: callers should warn the user.
        /// </summary>
        public BackupManager Backup { get; set; }

        /// <summary>Time tolerance used by the "unchanged since comparison" check.</summary>
        public CompareOptions CompareOptions { get; set; }

        /// <summary>
        /// When no <see cref="Backup"/> is set: send replaced and deleted files to the Recycle Bin instead of removing
        /// them. Only possible on fixed local drives; the run is refused up front otherwise.
        /// </summary>
        public bool UseRecycleBin { get; set; }

        /// <summary>Files copied at the same time (1 = one after another). Only the file-copy phase runs in parallel.</summary>
        public int ParallelCopies { get; set; }

        /// <summary>Simulate: nothing is touched, every action is reported as succeeded.</summary>
        public bool DryRun { get; set; }

        /// <summary>Retries for transient I/O errors (network drops, brief locks). Backoff doubles each time.</summary>
        public int MaxRetries { get; set; }

        public TimeSpan RetryDelay { get; set; }

        /// <summary>Abort before changing anything when a destination volume is too small.</summary>
        public bool CheckFreeSpace { get; set; }

        /// <summary>
        /// Skip an action whose source or target changed after the comparison (the user should compare again).
        /// Strongly recommended; costs one stat call per side per action.
        /// </summary>
        public bool VerifyUnchanged { get; set; }

        /// <summary>Receives one line per finished action, for a live log view or log file.</summary>
        public Action<string> Log { get; set; }
    }

    public sealed class ExecutionProgress
    {
        public ExecutionProgress(int actionsDone, int actionsTotal, string currentPath, long bytesDone,
                                 long bytesTotal, long currentFileBytes, long currentFileSize)
        {
            ActionsDone = actionsDone;
            ActionsTotal = actionsTotal;
            CurrentPath = currentPath;
            BytesDone = bytesDone;
            BytesTotal = bytesTotal;
            CurrentFileBytes = currentFileBytes;
            CurrentFileSize = currentFileSize;
        }

        public int ActionsDone { get; }
        public int ActionsTotal { get; }
        public string CurrentPath { get; }
        public long BytesDone { get; }
        public long BytesTotal { get; }
        public long CurrentFileBytes { get; }
        public long CurrentFileSize { get; }
    }
}
