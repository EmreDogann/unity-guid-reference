using System;
using UnityEditor;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Runs an action once on the next Editor update, no matter how often it was requested before then.
    /// </summary>
    internal sealed class EditorDeferred
    {
        private readonly Action _action;
        private bool _requested;

        internal EditorDeferred(Action action)
        {
            _action = action;
        }

        internal void Request()
        {
            if (_requested)
            {
                return;
            }

            _requested = true;
            EditorApplication.update += OnUpdate;
        }

        internal void Cancel()
        {
            _requested = false;
            EditorApplication.update -= OnUpdate;
        }

        private void OnUpdate()
        {
            // Unity still calls a handler once if it was removed during the same update.
            if (!_requested)
            {
                return;
            }

            Cancel();
            _action();
        }
    }
}
