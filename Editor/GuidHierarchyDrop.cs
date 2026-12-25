using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Hides the registry entries of objects while they are dropped into another scene in the Hierarchy. Unity
    ///     checks for references between scenes during the drop, which is before
    ///     <see cref="GuidRegistryUtility.MoveStrayEntries" /> can move the entries.
    /// </summary>
    [InitializeOnLoad]
    internal static class GuidHierarchyDrop
    {
        private readonly struct HiddenEntry
        {
            internal readonly GuidRegistry Registry;
            internal readonly int Index;
            internal readonly GuidRegistry.Entry Entry;

            internal HiddenEntry(GuidRegistry registry, int index)
            {
                Registry = registry;
                Index = index;
                Entry = registry.entries[index];
            }
        }

        private static readonly List<HiddenEntry> HiddenEntries = new List<HiddenEntry>();
        private static readonly EditorDeferred DeferredRestore = new EditorDeferred(RestoreHiddenEntries);

        static GuidHierarchyDrop()
        {
            DragAndDrop.AddDropHandlerV2(OnHierarchyDrop);
        }

        /// <summary>Hides the entries of the dragged objects, and then leaves the drop itself to Unity.</summary>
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

            if (!DropStaysInScene(dragged, dropTarget, parent))
            {
                HideEntriesInHierarchies(dragged);
            }

            return DragAndDropVisualMode.None;
        }

        /// <summary>
        ///     Checks whether the drop is certain to keep every dragged object in its scene. This isn't known for a
        ///     drop on the header of a scene, because Unity passes no object for it.
        /// </summary>
        private static bool DropStaysInScene(List<Transform> dragged, EntityId dropTarget, Transform parent)
        {
            GameObject destination = parent ? parent.gameObject : EditorUtility.EntityIdToObject(dropTarget) as GameObject;
            return destination && dragged.TrueForAll(transform => transform.gameObject.scene == destination.scene);
        }

        private static void HideEntriesInHierarchies(List<Transform> dragged)
        {
            RestoreHiddenEntries();
            foreach (Transform root in dragged)
            {
                // The components include each Transform, which represents its GameObject. A component with a missing
                // script is null, and is skipped.
                foreach (Component component in root.GetComponentsInChildren<Component>(true))
                {
                    if (SceneObjects.TryGetGuidTarget(component, out Object target, out _))
                    {
                        HideEntriesOf(target);
                    }
                }
            }

            if (HiddenEntries.Count > 0)
            {
                // The entries are normally restored when Unity reports the move, but a drop that doesn't move anything
                // isn't reported.
                DeferredRestore.Request();
            }
        }

        private static void HideEntriesOf(Object target)
        {
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                if (registry.Index.GetGuidsForEntity(target.GetEntityId()) is not { } guids)
                {
                    continue;
                }

                foreach (GUID guid in guids)
                {
                    // The entry is already hidden if a parent of the object was dragged as well.
                    int index = GuidRegistryUtility.FindEntryIndex(registry.entries, guid.ToString(), target);
                    if (index < 0)
                    {
                        continue;
                    }

                    // This doesn't use BeginEdit, because the target is restored before anything can save the entry.
                    var hidden = new HiddenEntry(registry, index);
                    HiddenEntries.Add(hidden);
                    GuidRegistry.Entry blank = hidden.Entry;
                    blank.target = null;
                    registry.entries[index] = blank;
                }
            }
        }

        /// <summary>
        ///     Restores the entries that were hidden for the last drop. This has to happen before anything records the
        ///     registries for Undo.
        /// </summary>
        internal static void RestoreHiddenEntries()
        {
            DeferredRestore.Cancel();
            foreach (HiddenEntry hidden in HiddenEntries)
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
