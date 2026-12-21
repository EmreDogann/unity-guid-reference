using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Hides registry entries from the Hierarchy drop's cross-scene reference check, which runs before
    ///     <see cref="GuidRegistryUtility.MoveStrayEntries" /> can move them.
    /// </summary>
    [InitializeOnLoad]
    internal static class GuidHierarchyDrop
    {
        private readonly struct Hidden
        {
            internal readonly GuidRegistry Registry;
            internal readonly string Guid;
            internal readonly Object Target;

            internal Hidden(GuidRegistry registry, string guid, Object target)
            {
                Registry = registry;
                Guid = guid;
                Target = target;
            }
        }

        private static readonly List<Hidden> HiddenEntries = new List<Hidden>();
        private static readonly EditorDeferred DeferredRestore = new EditorDeferred(Restore);

        static GuidHierarchyDrop()
        {
            DragAndDrop.AddDropHandlerV2(OnHierarchyDrop);
        }

        /// <summary>
        ///     Blanks the targets of entries for the dragged objects, and lets Unity handle the drop.
        /// </summary>
        private static DragAndDropVisualMode OnHierarchyDrop(EntityId dropTarget, HierarchyDropFlags flags,
            Transform parent, bool perform)
        {
            if (!perform || !GuidRegistryUtility.IsEditing)
            {
                return DragAndDropVisualMode.None;
            }

            var dragged = new List<Transform>();
            foreach (Object obj in DragAndDrop.objectReferences)
            {
                if (obj is GameObject go && go.scene.IsValid())
                {
                    dragged.Add(go.transform);
                }
            }

            if (dragged.Count > 0)
            {
                Hide(dragged);
            }

            return DragAndDropVisualMode.None;
        }

        private static void Hide(List<Transform> dragged)
        {
            Restore();
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                List<GuidRegistry.Entry> entries = registry.entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    GuidRegistry.Entry entry = entries[i];
                    if (!SceneObjects.GetGuidTarget(entry.target, out _, out GameObject go) || !IsUnder(go.transform, dragged))
                    {
                        continue;
                    }

                    // Written directly, not in an edit scope, because Restore puts it back before anything can save it.
                    HiddenEntries.Add(new Hidden(registry, entry.guid, entry.target));
                    entry.target = null;
                    entries[i] = entry;
                }
            }

            if (HiddenEntries.Count > 0)
            {
                // In case Unity publishes no change, as for a drop that doesn't move anything.
                DeferredRestore.Request();
            }
        }

        /// <summary>
        ///     Puts back the targets the last drop blanked. Runs before anything records the registries for Undo.
        /// </summary>
        internal static void Restore()
        {
            DeferredRestore.Cancel();
            foreach (Hidden hidden in HiddenEntries)
            {
                if (!hidden.Registry)
                {
                    continue;
                }

                List<GuidRegistry.Entry> entries = hidden.Registry.entries;
                int index = GuidRegistryUtility.Find(entries, hidden.Guid, null);
                if (index >= 0)
                {
                    GuidRegistry.Entry entry = entries[index];
                    entry.target = hidden.Target;
                    entries[index] = entry;
                }
            }

            HiddenEntries.Clear();
        }

        private static bool IsUnder(Transform transform, List<Transform> roots)
        {
            foreach (Transform root in roots)
            {
                if (transform.IsChildOf(root))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
