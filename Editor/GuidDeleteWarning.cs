using System;
using UnityEditor;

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

        // Orphaned since the last warning, shown on the next update.
        private static int _pending;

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

            if (_pending == 0)
            {
                EditorApplication.update += ShowPending;
            }

            _pending += count;
        }

        /// <summary>Drops a warning that hasn't been shown yet.</summary>
        internal static void Discard()
        {
            EditorApplication.update -= ShowPending;
            _pending = 0;
        }

        private static void ShowPending()
        {
            // The update that is running still calls a handler that Discard removed.
            int count = _pending;
            Discard();
            if (count == 0)
            {
                return;
            }

            if (Ask?.Invoke(count) ?? ShowDialog(count))
            {
                Undo.PerformUndo();
            }
        }

        // Undo is the default button, so Escape and closing the dialog keep the delete.
        private static bool ShowDialog(int count)
        {
            return EditorUtility.DisplayDialog(Title, GetMessage(count), "Undo", "OK");
        }
    }
}
