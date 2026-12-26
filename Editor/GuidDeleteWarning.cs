using System;
using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Warns when deleting objects or components leaves GUIDs without a target, and offers to undo the deletion.
    /// </summary>
    internal static class GuidDeleteWarning
    {
        internal const string Title = "Cross scene references may break";

        /// <summary>
        ///     Replaces the dialog in tests. It gets the number of orphaned GUIDs, and returns true to undo the
        ///     deletion.
        /// </summary>
        internal static Func<int, bool> Ask;

        private static readonly EditorDeferred DeferredWarning = new EditorDeferred(ShowQueuedWarning);

        private static int _orphanedSinceLastWarning;

        private static int _deleteUndoGroup;

        internal static string GetOrphanedMessage(int count)
        {
            return count == 1
                ? "1 deleted object may still be used by cross scene references. They won't work any more."
                : $"{count} deleted objects may still be used by cross scene references. They won't work any more.";
        }

        /// <summary>
        ///     Shows the warning on the next Editor update, so that the dialog and the undo don't run inside Unity's
        ///     change event.
        /// </summary>
        internal static void QueueWarning(int count)
        {
            if (count <= 0)
            {
                return;
            }

            _orphanedSinceLastWarning += count;
            _deleteUndoGroup = Undo.GetCurrentGroup();
            DeferredWarning.Request();
        }

        internal static void DiscardQueuedWarning()
        {
            DeferredWarning.Cancel();
            _orphanedSinceLastWarning = 0;
        }

        private static void ShowQueuedWarning()
        {
            int count = _orphanedSinceLastWarning;
            _orphanedSinceLastWarning = 0;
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

        // "Undo" is passed as the dialog's OK button and "OK" as its Cancel button, so that pressing Escape or closing
        // the dialog keeps the deletion.
        private static bool ShowUndoDialog(int count)
        {
            return EditorUtility.DisplayDialog(Title, GetOrphanedMessage(count), "Undo", "OK");
        }
    }
}
