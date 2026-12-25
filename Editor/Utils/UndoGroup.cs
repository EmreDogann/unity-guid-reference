using System;
using UnityEditor;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Combines everything that is recorded inside a <c>using</c> block into one Undo step with the given name.
    ///     Groups can be nested.
    /// </summary>
    internal readonly struct UndoGroup : IDisposable
    {
        private readonly string _name;
        private readonly int _group;

        internal UndoGroup(string name)
        {
            _name = name;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(name);
            _group = Undo.GetCurrentGroup();
        }

        public void Dispose()
        {
            // Nested groups change the name of the current Undo group, so the name is set again before all of them are
            // merged.
            Undo.SetCurrentGroupName(_name);
            Undo.CollapseUndoOperations(_group);
        }
    }
}
