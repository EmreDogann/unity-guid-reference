using System;
using UnityEditor;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Makes everything recorded inside a <c>using</c> block one named Undo step:
    ///     <c>using (new UndoGroup("Create GUID")) { … }</c>. Groups can nest.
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
            // Nested groups start groups of their own, so name the current one again before merging them all.
            Undo.SetCurrentGroupName(_name);
            Undo.CollapseUndoOperations(_group);
        }
    }
}
