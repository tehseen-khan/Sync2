using System;
using System.Collections.Generic;

namespace Sync2.Core.Models
{
    /// <summary>One item of a folder move: the old path (<see cref="From"/>) and the new path (<see cref="To"/>).</summary>
    public sealed class MovedPair
    {
        public MovedPair(DiffItem from, DiffItem to)
        {
            From = from;
            To = to;
        }

        public DiffItem From { get; }
        public DiffItem To { get; }
    }

    /// <summary>
    /// One planned operation shown in the review grid. The user can toggle <see cref="Authorized"/>
    /// or change the direction with <see cref="Override"/> before anything is executed.
    /// A move action renames an item on one side; <see cref="Item"/> is the item at the new path (it exists on the
    /// other side) and <see cref="MoveFrom"/> the item at the old path (it exists on the side being renamed).
    /// </summary>
    public sealed class SyncAction
    {
        private static readonly IReadOnlyList<MovedPair> NoMembers = new List<MovedPair>().AsReadOnly();

        private readonly SyncActionType _plannedMoveType;

        public SyncAction(DiffItem item, SyncActionType type, bool authorized, bool isConflict, string reason)
            : this(item, type, authorized, isConflict, reason, null, null)
        {
        }

        public SyncAction(DiffItem item, SyncActionType type, bool authorized, bool isConflict, string reason,
                          DiffItem moveFrom, IReadOnlyList<MovedPair> moveMembers)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (!IsAllowed(item, moveFrom, type))
                throw new ArgumentException("Action " + type + " is not possible for " + item.RelativePath);

            Item = item;
            Type = type;
            Authorized = authorized && type != SyncActionType.None;
            IsConflict = isConflict;
            Reason = reason;
            MoveFrom = moveFrom;
            MoveMembers = moveMembers ?? NoMembers;
            _plannedMoveType = type;
        }

        /// <summary>The item the action is about (for a move: the item at the new path).</summary>
        public DiffItem Item { get; }

        public SyncActionType Type { get; private set; }

        /// <summary>Only authorized actions are executed.</summary>
        public bool Authorized { get; set; }

        /// <summary>True when the planner could not decide safely; such actions start unauthorized.</summary>
        public bool IsConflict { get; }

        public string Reason { get; private set; }

        /// <summary>Move actions only: the item at the old path.</summary>
        public DiffItem MoveFrom { get; }

        /// <summary>Folder moves only: every item inside the folder with its old and new path.</summary>
        public IReadOnlyList<MovedPair> MoveMembers { get; }

        public string RelativePath => Item.RelativePath;

        public bool IsDeletion => Type == SyncActionType.DeleteLeft || Type == SyncActionType.DeleteRight;

        public bool IsCopy => Type == SyncActionType.CopyLeftToRight || Type == SyncActionType.CopyRightToLeft;

        public bool IsMove => Type == SyncActionType.MoveOnLeft || Type == SyncActionType.MoveOnRight;

        /// <summary>True for an action the planner created as a move, even after the user set it to "do nothing".</summary>
        public bool IsMovePlanned => MoveFrom != null;

        /// <summary>The entry that is copied, deleted or moved; null for <see cref="SyncActionType.None"/>.</summary>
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
                    case SyncActionType.MoveOnRight:
                        return MoveFrom.Right;
                    case SyncActionType.MoveOnLeft:
                        return MoveFrom.Left;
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

        /// <summary>Operations the user may choose for this action (drives the override menu).</summary>
        public IList<SyncActionType> AllowedTypes()
        {
            if (MoveFrom != null)
                return new List<SyncActionType> { SyncActionType.None, _plannedMoveType };
            return GetAllowedTypes(Item);
        }

        /// <summary>Changes the direction/operation (manual override) and authorizes it.</summary>
        /// <exception cref="InvalidOperationException">The operation needs a side that does not exist.</exception>
        public void Override(SyncActionType newType)
        {
            if (!IsAllowed(Item, MoveFrom, newType))
                throw new InvalidOperationException(
                    newType + " is not possible for " + Item.RelativePath + " (the required side does not exist, or this is a move)");

            Type = newType;
            Authorized = newType != SyncActionType.None;
        }

        /// <summary>Operations the user may choose for an ordinary (non-move) item.</summary>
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

        private static bool IsAllowed(DiffItem item, DiffItem moveFrom, SyncActionType type)
        {
            switch (type)
            {
                case SyncActionType.None:
                    return true;
                case SyncActionType.CopyLeftToRight:
                case SyncActionType.DeleteLeft:
                    return moveFrom == null && item.Left != null;
                case SyncActionType.CopyRightToLeft:
                case SyncActionType.DeleteRight:
                    return moveFrom == null && item.Right != null;
                case SyncActionType.MoveOnRight:
                    return moveFrom != null && item.Left != null && moveFrom.Right != null;
                case SyncActionType.MoveOnLeft:
                    return moveFrom != null && item.Right != null && moveFrom.Left != null;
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
