using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Sync2.Core.Models;

namespace Sync2.Core.Execution
{
    public enum ActionStatus
    {
        Succeeded,

        /// <summary>Deliberately not done: file in use, changed since comparison, folder not empty.</summary>
        Skipped,

        Failed,

        /// <summary>Interrupted by the user; any partial temp file was removed.</summary>
        Cancelled
    }

    public sealed class ActionResult
    {
        internal ActionResult(SyncAction action, ActionStatus status, string message)
        {
            Action = action;
            Status = status;
            Message = message;
        }

        public SyncAction Action { get; }
        public ActionStatus Status { get; private set; }
        public string Message { get; internal set; }

        /// <summary>Where the replaced or deleted file went, or null when no backup was made.</summary>
        public string BackupPath { get; internal set; }

        /// <summary>Size and timestamp of the destination file as read back after a copy (feeds the snapshot).</summary>
        public long TargetSize { get; internal set; }
        public DateTime TargetLastWriteUtc { get; internal set; }

        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("{0,-9} {1,-16} {2}", Status, Action.Type, Action.RelativePath);
            if (!string.IsNullOrEmpty(Message))
                sb.Append(" - ").Append(Message);
            if (BackupPath != null)
                sb.Append(" [backup: ").Append(BackupPath).Append(']');
            return sb.ToString();
        }
    }

    public sealed class ExecutionReport
    {
        internal ExecutionReport(DateTime startedUtc, DateTime finishedUtc, IReadOnlyList<ActionResult> results,
                                 int authorizedCount, bool cancelled, bool dryRun)
        {
            StartedUtc = startedUtc;
            FinishedUtc = finishedUtc;
            Results = results;
            AuthorizedCount = authorizedCount;
            Cancelled = cancelled;
            DryRun = dryRun;
        }

        public DateTime StartedUtc { get; }
        public DateTime FinishedUtc { get; }
        public IReadOnlyList<ActionResult> Results { get; }

        /// <summary>Number of authorized actions the run was supposed to perform.</summary>
        public int AuthorizedCount { get; }

        public bool Cancelled { get; }
        public bool DryRun { get; }

        public int Succeeded
        {
            get { return Results.Count(r => r.Status == ActionStatus.Succeeded); }
        }

        public int Failed
        {
            get { return Results.Count(r => r.Status == ActionStatus.Failed); }
        }

        public int Skipped
        {
            get { return Results.Count(r => r.Status == ActionStatus.Skipped); }
        }

        /// <summary>Authorized actions never attempted (the run was cancelled before reaching them).</summary>
        public int NotExecuted
        {
            get { return AuthorizedCount - Succeeded - Failed - Skipped; }
        }

        public long BytesCopied
        {
            get
            {
                return Results
                    .Where(r => r.Status == ActionStatus.Succeeded && r.Action.IsCopy)
                    .Sum(r => r.Action.BytesToCopy);
            }
        }

        public bool HasProblems
        {
            get { return Failed > 0 || Skipped > 0 || NotExecuted > 0; }
        }

        public string ToLogText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Sync2 run started " + StartedUtc.ToString("u") + (DryRun ? " (dry run)" : string.Empty));
            foreach (ActionResult result in Results)
                sb.AppendLine(result.ToString());
            sb.AppendLine(string.Format(
                "Finished {0}: {1} succeeded, {2} skipped, {3} failed, {4} not executed{5}",
                FinishedUtc.ToString("u"), Succeeded, Skipped, Failed, NotExecuted,
                Cancelled ? " (cancelled)" : string.Empty));
            return sb.ToString();
        }

        public void WriteLog(string path)
        {
            File.AppendAllText(path, ToLogText() + Environment.NewLine);
        }
    }
}
