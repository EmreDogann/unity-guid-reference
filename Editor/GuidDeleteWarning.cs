using System;
using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Warns after a delete or Remove Component leaves GUIDs orphaned, and offers to undo it (design rule 12).
    /// </summary>
    internal static class GuidDeleteWarning
    {
        internal const string Title = "GUIDs orphaned";

        /// <summary>Replaces the dialog in tests: given the count, returns true to undo. Null shows the dialog.</summary>
        internal static Func<int, bool> Ask;

        private static readonly EditorDeferred Deferred = new EditorDeferred(ShowPending);

        // Orphaned since the last warning, shown on the next update.
        private static int _pending;

        // The Undo group of the delete.
        private static int _group;

        internal static string GetMessage(int count)
        {
            return count == 1
                ? "1 GUID is now orphaned. References to it won't resolve."
                : $"{count} GUIDs are now orphaned. References to them won't resolve.";
        }

        /// <summary>
        ///     Warns about <paramref name="count" /> orphaned GUIDs on the next update, outside the change event.
        /// </summary>
        internal static void Warn(int count)
        {
            if (count <= 0)
            {
                return;
            }

            _pending += count;
            _group = Undo.GetCurrentGroup();
            Deferred.Request();
        }

        /// <summary>Drops a warning that hasn't been shown yet.</summary>
        internal static void Discard()
        {
            Deferred.Cancel();
            _pending = 0;
        }

        private static void ShowPending()
        {
            int count = _pending;
            _pending = 0;
            bool isLastAction = Undo.GetCurrentGroup() == _group;
            if (!(Ask?.Invoke(count) ?? ShowDialog(count)))
            {
                return;
            }

            if (isLastAction)
            {
                Undo.PerformUndo();
            }
            else
            {
                Debug.Log("[GuidRegistry] The delete wasn't undone, because it's no longer the last action. Use Edit > Undo History.");
            }
        }

        // Undo is the default button, so Escape and closing the dialog keep the delete.
        private static bool ShowDialog(int count)
        {
            return EditorUtility.DisplayDialog(Title, GetMessage(count), "Undo", "OK");
        }
    }
}
