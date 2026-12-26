using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using GUID = UnityEngine.GUID;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Warns when objects or components that references still need are deleted, and offers to undo the deletion.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class GuidDeleteWarning
    {
        internal const string Title = "Deleted objects are still referenced";

        /// <summary>
        ///     Replaces the dialog in tests. It gets the number of deleted objects, and returns true to undo the
        ///     deletion.
        /// </summary>
        internal static Func<int, bool> Ask;

        private static readonly EditorDeferred DeferredWarning = new EditorDeferred(ShowQueuedWarning);

        private static readonly List<(GUID Guid, EntityId Target)> DeletedSinceLastWarning = new List<(GUID, EntityId)>();

        private static int _deleteUndoGroup;

        internal static string GetMessage(int count)
        {
            return (count == 1 ? "1 deleted object is" : $"{count} deleted objects are") +
                   " still used by cross scene references, which won't work any more. You can undo the delete now, or " +
                   "find the references later in Project Auditor and assign them again.";
        }

        /// <summary>
        ///     Shows the warning on the next Editor update, so that the dialog and the undo don't run inside Unity's
        ///     change event.
        /// </summary>
        internal static void QueueWarning((GUID Guid, EntityId Target)[] deleted)
        {
            if (deleted.Length == 0)
            {
                return;
            }

            DeletedSinceLastWarning.AddRange(deleted);
            _deleteUndoGroup = Undo.GetCurrentGroup();
            DeferredWarning.Request();
        }

        internal static void DiscardQueuedWarning()
        {
            DeferredWarning.Cancel();
            DeletedSinceLastWarning.Clear();
        }

        private static void ShowQueuedWarning()
        {
            int count = CountStillReferenced();
            DeletedSinceLastWarning.Clear();
            if (count == 0)
            {
                return;
            }

            bool isLastAction = Undo.GetCurrentGroup() == _deleteUndoGroup;
            if (!(Ask?.Invoke(count) ?? ShowUndoDialog(count)))
            {
                return;
            }

            if (isLastAction)
            {
                Undo.PerformUndo();
            }
            else
            {
                Debug.Log("[Cross Scene References] The delete wasn't undone, because it's no longer the last action. Use Edit > Undo History.");
            }
        }

        /// <summary>
        ///     Leaves out objects whose references were changed or deleted as well. An object with several GUIDs only
        ///     counts once.
        /// </summary>
        private static int CountStillReferenced()
        {
            HashSet<GUID> used = GuidReferenceUtility.FindUsedGuids(DeletedSinceLastWarning.Select(deleted => deleted.Guid).ToHashSet());
            return DeletedSinceLastWarning.Where(deleted => used.Contains(deleted.Guid)).Select(deleted => deleted.Target).Distinct().Count();
        }

        // "Undo" is passed as the dialog's OK button and "OK" as its Cancel button, so that pressing Escape or closing
        // the dialog keeps the deletion.
        private static bool ShowUndoDialog(int count)
        {
            return EditorUtility.DisplayDialog(Title, GetMessage(count), "Undo", "OK");
        }
    }
}
