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
            internal readonly int Index;
            internal readonly GuidRegistry.Entry Entry;

            internal Hidden(GuidRegistry registry, int index)
            {
                Registry = registry;
                Index = index;
                Entry = registry.entries[index];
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

            if (!StaysInScene(dragged, dropTarget, parent))
            {
                Hide(dragged);
            }

            return DragAndDropVisualMode.None;
        }

        /// <summary>
        ///     Whether the drop is known to leave every dragged object in its scene. Unity gives a parent only for a drop
        ///     outside the items; a drop on a scene's header isn't known.
        /// </summary>
        private static bool StaysInScene(List<Transform> dragged, EntityId dropTarget, Transform parent)
        {
            GameObject destination = parent ? parent.gameObject : EditorUtility.EntityIdToObject(dropTarget) as GameObject;
            return destination && dragged.TrueForAll(transform => transform.gameObject.scene == destination.scene);
        }

        private static void Hide(List<Transform> dragged)
        {
            Restore();
            foreach (Transform root in dragged)
            {
                // Includes each GameObject's Transform, which stands for it, and null for a missing script.
                foreach (Component component in root.GetComponentsInChildren<Component>(true))
                {
                    if (SceneObjects.GetGuidTarget(component, out Object target, out _))
                    {
                        Hide(target);
                    }
                }
            }

            if (HiddenEntries.Count > 0)
            {
                // In case Unity publishes no change, as for a drop that doesn't move anything.
                DeferredRestore.Request();
            }
        }

        private static void Hide(Object target)
        {
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                if (registry.Index.GetGuids(target.GetEntityId()) is not { } guids)
                {
                    continue;
                }

                foreach (GUID guid in guids)
                {
                    // Already blank if the object's parent was dragged too.
                    int index = GuidRegistryUtility.Find(registry.entries, guid.ToString(), target);
                    if (index < 0)
                    {
                        continue;
                    }

                    // Written directly, not in an edit scope, because Restore puts it back before anything can save it.
                    var hidden = new Hidden(registry, index);
                    HiddenEntries.Add(hidden);
                    GuidRegistry.Entry blank = hidden.Entry;
                    blank.target = null;
                    registry.entries[index] = blank;
                }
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
                if (hidden.Index < entries.Count && entries[hidden.Index].guid == hidden.Entry.guid && !entries[hidden.Index].target)
                {
                    entries[hidden.Index] = hidden.Entry;
                }
            }

            HiddenEntries.Clear();
        }
    }
}
