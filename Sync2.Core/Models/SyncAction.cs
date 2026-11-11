using System;
using System.Collections.Generic;

namespace Sync2.Core.Models
{
    /// <summary>
    /// One planned operation shown in the review grid. The user can toggle <see cref="Authorized"/>
    /// or change the direction with <see cref="Override"/> before anything is executed.
    /// </summary>
    public sealed class SyncAction
    {
        public SyncAction(DiffItem item, SyncActionType type, bool authorized, bool isConflict, string reason)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (!IsAllowed(item, type))
                throw new ArgumentException("Action " + type + " is not possible for " + item.RelativePath);

            Item = item;
            Type = type;
            Authorized = authorized && type != SyncActionType.None;
            IsConflict = isConflict;
            Reason = reason;
        }

        public DiffItem Item { get; }

        public SyncActionType Type { get; private set; }

        /// <summary>Only authorized actions are executed.</summary>
        public bool Authorized { get; set; }

        /// <summary>True when the planner could not decide safely; such actions start unauthorized.</summary>
        public bool IsConflict { get; }

        public string Reason { get; private set; }

        public string RelativePath => Item.RelativePath;

        public bool IsDeletion => Type == SyncActionType.DeleteLeft || Type == SyncActionType.DeleteRight;

        public bool IsCopy => Type == SyncActionType.CopyLeftToRight || Type == SyncActionType.CopyRightToLeft;

        /// <summary>The entry that is copied or deleted; null for <see cref="SyncActionType.None"/>.</summary>
        public FileEntry Source
        {
            get
            {
                switch (Type)
                {
                    case SyncActionType.CopyLeftToRight:
                    case SyncActionType.DeleteLeft:
                        return Item.Left;
                    case SyncActionType.CopyRightToLeft:
                    case SyncActionType.DeleteRight:
                        return Item.Right;
                    default:
                        return null;
                }
            }
        }

        /// <summary>For copies: the existing entry on the destination side that will be overwritten (or null).</summary>
        public FileEntry Target
        {
            get
            {
                switch (Type)
                {
                    case SyncActionType.CopyLeftToRight:
                        return Item.Right;
                    case SyncActionType.CopyRightToLeft:
                        return Item.Left;
                    default:
                        return null;
                }
            }
        }

        public bool OverwritesTarget => IsCopy && Target != null;

        public bool IsDirectory => Source != null ? Source.IsDirectory : Item.IsDirectory;

        public long BytesToCopy
        {
            get { return IsCopy && Source != null && !Source.IsDirectory ? Source.Size : 0L; }
        }

        /// <summary>Changes the direction/operation (manual override) and authorizes it.</summary>
        /// <exception cref="InvalidOperationException">The operation needs a side that does not exist.</exception>
        public void Override(SyncActionType newType)
        {
            if (!IsAllowed(Item, newType))
                throw new InvalidOperationException(
                    newType + " is not possible: the required side does not exist for " + Item.RelativePath);

            Type = newType;
            Authorized = newType != SyncActionType.None;
        }

        /// <summary>Operations the user may choose for the given item (drives the override menu).</summary>
        public static IList<SyncActionType> GetAllowedTypes(DiffItem item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));

            List<SyncActionType> result = new List<SyncActionType> { SyncActionType.None };
            if (item.Left != null)
            {
                result.Add(SyncActionType.CopyLeftToRight);
                result.Add(SyncActionType.DeleteLeft);
            }
            if (item.Right != null)
            {
                result.Add(SyncActionType.CopyRightToLeft);
                result.Add(SyncActionType.DeleteRight);
            }
            return result;
        }

        internal void ForceSkip(string reason)
        {
            Type = SyncActionType.None;
            Authorized = false;
            Reason = reason;
        }

        private static bool IsAllowed(DiffItem item, SyncActionType type)
        {
            switch (type)
            {
                case SyncActionType.None:
                    return true;
                case SyncActionType.CopyLeftToRight:
                case SyncActionType.DeleteLeft:
                    return item.Left != null;
                case SyncActionType.CopyRightToLeft:
                case SyncActionType.DeleteRight:
                    return item.Right != null;
                default:
                    return false;
            }
        }

        public override string ToString()
        {
            return Type + ": " + RelativePath + (Authorized ? "" : " (not authorized)");
        }
    }
}
