using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Finds, creates and edits scene registries. <see cref="Put" /> and <see cref="Remove" /> keep the entries sorted
    ///     by GUID.
    /// </summary>
    [InitializeOnLoad]
    internal static class GuidRegistryUtility
    {
        // Reused by FindRegistry.
        private static readonly List<GameObject> Roots = new List<GameObject>();

        // Reused by Reconcile.
        private static readonly GuidIndex Expected = new GuidIndex();

        // The registries changed in the open edit scopes.
        private static readonly List<GuidRegistry> Edited = new List<GuidRegistry>();
        private static int _editDepth;

        static GuidRegistryUtility()
        {
            Undo.undoRedoEvent += (in UndoRedoInfo _) =>
            {
                Reconcile();
                ReferencedObjects.Refresh();
            };

            // Clear any playmode state before going back into edit mode.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    GuidLookup.Reset();
                }
            };

            EditorSceneManager.sceneSaving += (scene, _) => OnSceneSaving(scene);

            // Scene moves take GUIDs along, and deletes are warned about.
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        /// <summary>
        ///     Whether scene registries can change: not playing, and not about to.
        /// </summary>
        internal static bool IsEditing => !Application.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode;

        /// <summary>
        ///     Throws while playing, when scene registries are read-only.
        /// </summary>
        private static void RequireEditing()
        {
            if (!IsEditing)
            {
                throw new InvalidOperationException("Scene registries are read-only while playing.");
            }
        }

        /// <summary>
        ///     Rebuilds the index of each loaded registry whose entries it no longer matches, as after an undo or a delete.
        /// </summary>
        /// <returns>The number of GUIDs that stopped resolving because their target was destroyed.</returns>
        internal static int Reconcile()
        {
            if (!IsEditing)
            {
                return 0;
            }

            int orphaned = 0;
            List<GuidRegistry> changed = null;
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                RebindRestoredTargets(registry);
                if (registry.Index.Matches(registry.entries))
                {
                    continue;
                }

                Expected.Build(registry.entries);
                (changed ??= new List<GuidRegistry>()).Add(registry);
                foreach (KeyValuePair<GUID, Object> pair in registry.Index)
                {
                    if (!pair.Value && !Expected.Contains(pair.Key))
                    {
                        orphaned++;
                    }
                }
            }

            Expected.Clear();
            if (changed != null)
            {
                GuidLookup.Refresh(changed);
            }

            return orphaned;
        }

        /// <summary>
        ///     Points entries at the objects an undo restored. A restored script component is a new C# object with the
        ///     old entity ID, while the entry still holds the destroyed one.
        /// </summary>
        private static void RebindRestoredTargets(GuidRegistry registry)
        {
            List<GuidRegistry.Entry> entries = registry.entries;
            for (int i = 0; i < entries.Count; i++)
            {
                GuidRegistry.Entry entry = entries[i];

                // A missing reference is null; a destroyed one is a C# object that compares equal to null.
                if (entry.target || ReferenceEquals(entry.target, null))
                {
                    continue;
                }

                Object restored = EditorUtility.EntityIdToObject(entry.target.GetEntityId());
                if (restored)
                {
                    // Written directly, not in an edit scope: the saved data already refers to this object.
                    entry.target = restored;
                    entries[i] = entry;
                }
            }
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            // Before MoveStrayEntries records the registries for Undo.
            GuidHierarchyDrop.Restore();
            if (!IsEditing)
            {
                return;
            }

            bool moved = false;
            bool destroyed = false;
            bool updated = false;
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeGameObjectParent:
                        stream.GetChangeGameObjectParentEvent(i, out ChangeGameObjectParentEventArgs args);
                        moved |= args.previousScene != args.newScene;
                        break;
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        destroyed = true;
                        break;
                    // Adding or removing a component, or a prefab revert that removes added objects.
                    case ObjectChangeKind.ChangeGameObjectStructure:
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        destroyed = true;
                        updated = true;
                        break;
                    // Can bring back a child that was removed.
                    case ObjectChangeKind.UpdatePrefabInstances:
                        updated = true;
                        break;
                }
            }

            if (moved)
            {
                MoveStrayEntries();
            }

            if (destroyed)
            {
                GuidDeleteWarning.Warn(Reconcile());
            }

            if (destroyed || updated)
            {
                ReferencedObjects.Refresh(searchAgain: updated);
            }
        }

        private static void OnSceneSaving(Scene scene)
        {
            // A registry is never inactive, so the scene file can't hold one that doesn't register.
            Activate(FindRegistry(scene));

            // A move from code without Undo sends no change event, and the save would drop an entry left behind.
            if (IsEditing)
            {
                MoveStrayEntries();
            }
        }

        /// <summary>
        ///     Moves each entry whose target is now in another scene to that scene's registry. An entry stays, with a
        ///     warning, if that registry already uses its GUID for another object.
        /// </summary>
        internal static void MoveStrayEntries()
        {
            RequireEditing();

            // A copy, because GetOrCreateRegistry adds to the lookup's registries.
            var sources = new List<GuidRegistry>(GuidLookup.Registries);
            using EditScope scope = Edit();
            foreach (GuidRegistry source in sources)
            {
                for (int i = source.entries.Count - 1; i >= 0; i--)
                {
                    if (IsStray(source, source.entries[i]))
                    {
                        MoveStray(source, source.entries[i]);
                    }
                }
            }
        }

        /// <summary>
        ///     Whether the entry's target is in another scene than its registry.
        /// </summary>
        private static bool IsStray(GuidRegistry registry, GuidRegistry.Entry entry)
        {
            return SceneObjects.TryGetScene(entry.target, out Scene scene) && scene != registry.gameObject.scene &&
                   !EditorSceneManager.IsPreviewScene(scene);
        }

        /// <summary>
        ///     Moves a stray entry to its target's scene, or warns if the GUID is already used there for another object.
        /// </summary>
        private static void MoveStray(GuidRegistry source, GuidRegistry.Entry entry)
        {
            if (!GUID.TryParse(entry.guid, out GUID guid) || !SceneObjects.TryGetScene(entry.target, out Scene scene))
            {
                return;
            }

            using EditScope scope = Edit();
            GuidRegistry destination = GetOrCreateRegistry(scene);
            if (Put(destination, guid, entry.target) == PutResult.Refused)
            {
                Object holder = destination.entries.Find(other => other.guid == entry.guid && other.target).target;
                Debug.LogWarning(
                    $"[GuidRegistry] '{GetLabel(entry.target)}' moved to scene '{scene.name}', where '{GetLabel(holder)}' already has " +
                    $"its GUID {entry.guid}. To keep the GUID on the moved object, delete the other one, then save.", entry.target);
                return;
            }

            Remove(source, entry.guid, entry.target);
        }

        /// <summary>
        ///     The scene's registry, or null: the one in the lookup, or else one among the root objects of a loaded scene.
        /// </summary>
        internal static GuidRegistry FindRegistry(Scene scene)
        {
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                if (registry.gameObject.scene == scene)
                {
                    return registry;
                }
            }

            if (!scene.isLoaded)
            {
                return null;
            }

            // Hidden objects are roots like any other, so GetRootGameObjects includes the registry.
            scene.GetRootGameObjects(Roots);
            foreach (GameObject root in Roots)
            {
                if (root.TryGetComponent(out GuidRegistry registry))
                {
                    Roots.Clear();
                    return registry;
                }
            }

            Roots.Clear();
            return null;
        }

        internal static GuidRegistry GetOrCreateRegistry(Scene scene)
        {
            RequireEditing();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                throw new ArgumentException("The scene must be loaded.", nameof(scene));
            }

            GuidRegistry registry = FindRegistry(scene);
            if (registry)
            {
                Activate(registry);
                return registry;
            }

            registry = CreateRegistry(scene);
            Undo.RegisterCreatedObjectUndo(registry.gameObject, "Create GUID Registry");

            // That ended the recording of the registries the open scope changed, which can still change.
            foreach (GuidRegistry edited in Edited)
            {
                Undo.RecordObject(edited, "Edit GUIDs");
            }

            return registry;
        }

        /// <summary>Adds an empty registry to the scene, without Undo.</summary>
        internal static GuidRegistry CreateRegistry(Scene scene)
        {
            var go = new GameObject(GuidRegistry.ObjectName)
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.NotEditable
            };
            SceneManager.MoveGameObjectToScene(go, scene);
            return go.AddComponent<GuidRegistry>();
        }

        /// <summary>
        ///     Opens a scope for changes to registries' entries. When the outermost one ends, they're flushed to Undo and
        ///     refreshed in the lookup together; until then, the lookup answers as before the scope.
        /// </summary>
        /// <param name="registry">A registry that is about to change, or null.</param>
        /// <param name="undo">False for a repair, which isn't recorded for Undo.</param>
        internal static EditScope Edit(GuidRegistry registry = null, bool undo = true)
        {
            if (registry && !Edited.Contains(registry))
            {
                RequireEditing();
                if (undo)
                {
                    Undo.RecordObject(registry, "Edit GUIDs");
                }

                Edited.Add(registry);
            }

            _editDepth++;
            return default;
        }

        internal readonly struct EditScope : IDisposable
        {
            public void Dispose()
            {
                if (--_editDepth > 0 || Edited.Count == 0)
                {
                    return;
                }

                GuidRegistry[] edited = Edited.ToArray();
                Edited.Clear();
                Undo.FlushUndoRecordObjects();
                GuidLookup.Refresh(edited);
            }
        }

        internal enum PutResult
        {
            Added,
            TookOrphan,

            /// <summary>The registry already lists the GUID for the target, so nothing changed.</summary>
            AlreadyListed,

            /// <summary>Another live object holds the GUID, so nothing changed.</summary>
            Refused
        }

        /// <summary>
        ///     Lists <paramref name="guid" /> for <paramref name="target" />, a GUID target in the registry's scene, in place
        ///     of an orphan that holds it.
        /// </summary>
        internal static PutResult Put(GuidRegistry registry, GUID guid, Object target)
        {
            if (!SceneObjects.TryGetScene(target, out Scene targetScene) || targetScene != registry.gameObject.scene)
            {
                throw new ArgumentException("The target must be a GameObject or component in the registry's scene.",
                    nameof(target));
            }

            List<GuidRegistry.Entry> entries = registry.entries;
            GuidRegistry.Entry entry = CreateEntry(guid, target);
            if (Find(entries, entry.guid, target) >= 0)
            {
                return PutResult.AlreadyListed;
            }

            int index = FindFirst(entries, entry.guid);
            int orphan = -1;
            for (int i = index; i < entries.Count && entries[i].guid == entry.guid; i++)
            {
                if (entries[i].target)
                {
                    return PutResult.Refused;
                }

                orphan = i;
            }

            using EditScope scope = Edit(registry);
            if (orphan >= 0)
            {
                entries[orphan] = entry;
                return PutResult.TookOrphan;
            }

            entries.Insert(index, entry);
            return PutResult.Added;
        }

        /// <summary>
        ///     Whether an orphan holds <paramref name="guid" /> for an object of another type than <paramref name="target" />.
        ///     A component can get the fileID, and so the hash, of one removed from the same GameObject.
        /// </summary>
        internal static bool IsLostByAnotherType(GuidRegistry registry, GUID guid, Object target)
        {
            int orphan = Find(registry.entries, guid.ToString(), null);
            return orphan >= 0 && registry.entries[orphan].cachedTarget != CachedTarget.DescribeEntry(guid, target);
        }

        /// <summary>
        ///     Removes the entry that lists <paramref name="guid" /> for <paramref name="target" />, or for null, an orphan's.
        /// </summary>
        /// <returns>False if there is no such entry.</returns>
        internal static bool Remove(GuidRegistry registry, GUID guid, Object target)
        {
            return Remove(registry, guid.ToString(), target);
        }

        /// <summary>
        ///     Like <see cref="Remove(GuidRegistry, GUID, Object)" />, for text that may not be a valid GUID.
        /// </summary>
        internal static bool Remove(GuidRegistry registry, string guid, Object target)
        {
            int index = Find(registry.entries, guid, target);
            if (index < 0)
            {
                return false;
            }

            using EditScope scope = Edit(registry);
            registry.entries.RemoveAt(index);
            return true;
        }

        internal static GuidRegistry.Entry CreateEntry(GUID guid, Object target)
        {
            return new GuidRegistry.Entry
            {
                guid = guid.ToString(),
                target = target,
                cachedTarget = CachedTarget.DescribeEntry(guid, target)
            };
        }

        /// <summary>
        ///     Activates the registry's GameObject and enables the registry, so it registers.
        /// </summary>
        private static void Activate(GuidRegistry registry)
        {
            if (!registry)
            {
                return;
            }

            registry.gameObject.SetActive(true);
            registry.enabled = true;
        }

        /// <summary>
        ///     The index of the entry that lists <paramref name="guid" /> for <paramref name="target" /> (an orphan's for
        ///     null), or -1.
        /// </summary>
        internal static int Find(List<GuidRegistry.Entry> entries, string guid, Object target)
        {
            for (int i = FindFirst(entries, guid); i < entries.Count && entries[i].guid == guid; i++)
            {
                if (entries[i].target == target)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        ///     The index of the first entry for <paramref name="guid" />, or the one to insert it at. Entries of equal GUIDs
        ///     are next to each other.
        /// </summary>
        private static int FindFirst(List<GuidRegistry.Entry> entries, string guid)
        {
            int low = 0;
            int high = entries.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (string.CompareOrdinal(entries[middle].guid, guid) < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        /// <summary>The object's hierarchy path, with its type if it's a component.</summary>
        internal static string GetLabel(Object target)
        {
            if (!SceneObjects.GetGuidTarget(target, out _, out GameObject go))
            {
                throw new ArgumentException("Only GameObjects and components have labels.", nameof(target));
            }

            string path = go.name;
            for (Transform parent = go.transform.parent; parent; parent = parent.parent)
            {
                path = $"{parent.name}/{path}";
            }

            return target is Component ? $"{path} \u00b7 {target.GetType().Name}" : path;
        }
    }
}
