using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Finds, creates and edits scene registries. It also keeps them up to date when objects are moved to another
    ///     scene, deleted or restored.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class GuidRegistryUtility
    {
        // This list is reused to avoid allocating a new one for every call.
        private static readonly List<GameObject> Roots = new List<GameObject>();

        // These registries were changed in edit scopes that are still open.
        private static readonly List<GuidRegistry> Edited = new List<GuidRegistry>();
        private static int _editDepth;

        private static bool _hasPlayModeLookup;

        static GuidRegistryUtility()
        {
            Undo.undoRedoEvent += (in UndoRedoInfo _) =>
            {
                RebuildOutdatedIndexes();
                ReferencedObjects.UpdateFoundObjects();
            };

            // Scripts can still use their references while Play Mode stops, for example in OnDisable, so the lookup is
            // cleared later.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    GuidLookup.ClearUnregisteredCallbacks();
                    _hasPlayModeLookup = true;
                }
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    ClearPlayModeLookup();
                }
            };

            EditorSceneManager.sceneSaving += (scene, _) => OnSceneSaving(scene);

            // Merging two scenes closes one of them, and Unity doesn't report the moved objects in any other way.
            EditorSceneManager.sceneClosed += _ =>
            {
                if (IsEditing)
                {
                    MoveStrayEntries();
                }
            };

            // Unity reports here when objects were moved to another scene, became part of a prefab or were deleted, so
            // that their entries can be updated.
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        /// <summary>
        ///     Checks whether scene registries can be changed, which isn't the case while playing or entering Play
        ///     Mode.
        /// </summary>
        internal static bool IsEditing => !Application.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode;

        /// <summary>
        ///     Clears what Play Mode has left in the lookup. This is called before the first registry of Edit Mode is
        ///     added, or when Edit Mode has started.
        /// </summary>
        internal static void ClearPlayModeLookup()
        {
            if (_hasPlayModeLookup)
            {
                _hasPlayModeLookup = false;
                GuidLookup.Reset();
            }
        }

        private static void ThrowIfNotEditing()
        {
            if (!IsEditing)
            {
                throw new InvalidOperationException("Scene registries are read-only while playing.");
            }
        }

        /// <summary>
        ///     Rebuilds the index of each registry whose entries were changed by an undo or a deletion.
        /// </summary>
        /// <param name="deleted">Each GUID whose target was destroyed is added to this list.</param>
        internal static void RebuildOutdatedIndexes(List<(GUID Guid, EntityId Target)> deleted = null)
        {
            if (!IsEditing)
            {
                return;
            }

            List<GuidRegistry> changed = null;
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                RebindRestoredTargets(registry);
                if (registry.Index.MatchesEntries(registry.entries))
                {
                    continue;
                }

                (changed ??= new List<GuidRegistry>()).Add(registry);
                foreach (KeyValuePair<GUID, Object> pair in registry.Index)
                {
                    if (!pair.Value)
                    {
                        deleted?.Add((pair.Key, pair.Value.GetEntityId()));
                    }
                }
            }

            if (changed != null)
            {
                GuidLookup.RefreshRegistries(changed);
            }
        }

        /// <summary>
        ///     Removes the deleted objects from the lookup, and shows a warning if references still need some of them.
        /// </summary>
        /// <param name="changed">See <see cref="ReferencedObjects.UpdateFoundObjects" />.</param>
        internal static void RemoveDeletedObjects(IEnumerable<(GameObject Object, bool WithChildren)> changed = null)
        {
            var deleted = new List<(GUID Guid, EntityId Target)>();
            RebuildOutdatedIndexes(deleted);
            ReferencedObjects.UpdateFoundObjects(changed, deleted);
            GuidDeleteWarning.QueueWarning(ReferencedObjects.GetReferencedTargets(deleted));
        }

        /// <summary>
        ///     Points entries at the objects that an undo restored. A restored script component is a new C# object with
        ///     the old entity ID, while the entry still has the destroyed C# object.
        /// </summary>
        private static void RebindRestoredTargets(GuidRegistry registry)
        {
            List<GuidRegistry.Entry> entries = registry.entries;
            for (int i = 0; i < entries.Count; i++)
            {
                GuidRegistry.Entry entry = entries[i];

                // A missing reference is really null, while a destroyed object only compares equal to null.
                if (entry.target || ReferenceEquals(entry.target, null))
                {
                    continue;
                }

                Object restored = EditorUtility.EntityIdToObject(entry.target.GetEntityId());
                if (restored)
                {
                    // This doesn't use BeginEdit, because the saved data already refers to this object and there is no
                    // change to record for Undo.
                    entry.target = restored;
                    entries[i] = entry;
                }
            }
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            if (!IsEditing)
            {
                return;
            }

            bool moved = false;
            bool destroyed = false;
            bool updated = false;

            // These GameObjects may contain an object that a broken reference is waiting for.
            var changed = new List<(GameObject Object, bool WithChildren)>();
            void AddChanged(EntityId id, bool withChildren = true)
            {
                if (EditorUtility.EntityIdToObject(id) is GameObject go && go)
                {
                    changed.Add((go, withChildren));
                }
            }

            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeGameObjectParent:
                        stream.GetChangeGameObjectParentEvent(i, out ChangeGameObjectParentEventArgs parentArgs);
                        if (parentArgs.previousScene != parentArgs.newScene)
                        {
                            moved = true;
                            AddChanged(parentArgs.entityId);
                            ReferencedObjects.RememberIfMovedDuringScan(parentArgs.entityId, parentArgs.previousScene);
                        }

                        break;
                    // Unity also sends this when an undo restores a GameObject.
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out CreateGameObjectHierarchyEventArgs createArgs);
                        AddChanged(createArgs.entityId);
                        break;
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        destroyed = true;
                        break;
                    // Unity sends these when a component is added or removed, when reverting a prefab instance removes
                    // added objects, and when an object becomes part of a prefab, which gives it another fileID.
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out ChangeGameObjectStructureEventArgs structureArgs);
                        AddChanged(structureArgs.entityId, withChildren: false);
                        destroyed = true;
                        updated = true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out ChangeGameObjectStructureHierarchyEventArgs hierarchyArgs);
                        AddChanged(hierarchyArgs.entityId);
                        destroyed = true;
                        updated = true;
                        break;
                    // Reverting a prefab instance can bring back a child that was removed.
                    case ObjectChangeKind.UpdatePrefabInstances:
                        stream.GetUpdatePrefabInstancesEvent(i, out UpdatePrefabInstancesEventArgs instancesArgs);
                        foreach (EntityId id in instancesArgs.entityIds)
                        {
                            AddChanged(id);
                        }

                        updated = true;
                        break;
                }
            }

            if (moved)
            {
                MoveStrayEntries();
            }

            if (moved || updated)
            {
                ReferencedObjects.AddEntriesForChangedObjects();
            }

            if (destroyed)
            {
                RemoveDeletedObjects(changed);
            }
            else if (changed.Count > 0)
            {
                // Saving a prefab can delete objects from its instances. This doesn't show a warning, because "Undo"
                // may not bring them back.
                if (updated)
                {
                    RebuildOutdatedIndexes();
                }

                ReferencedObjects.UpdateFoundObjects(changed);
            }
        }

        private static void OnSceneSaving(Scene scene)
        {
            // An inactive registry wouldn't be added to the lookup when its scene is loaded, so it must not be saved in
            // that state.
            ActivateRegistry(FindRegistry(scene));

            // Unity doesn't report when code changes an object without Undo. The entries have to be right before saving,
            // because Unity doesn't save references to objects in other scenes.
            if (IsEditing)
            {
                MoveStrayEntries();
                ReferencedObjects.WaitForScanIfObjectsMoved();
                ReferencedObjects.AddEntriesForChangedObjects();
            }
        }

        /// <summary>
        ///     Moves each entry whose target is now in another scene to the registry of that scene. If that registry
        ///     already uses the GUID for another object, the entry stays where it is and a warning is logged.
        /// </summary>
        internal static void MoveStrayEntries()
        {
            ThrowIfNotEditing();
            GuidSceneRepair.AdoptMovedRegistries();

            // The registries are copied to a new list, because GetOrCreateRegistry can add one to the original.
            var sources = new List<GuidRegistry>(GuidLookup.Registries);
            using EditScope scope = BeginEdit();
            foreach (GuidRegistry source in sources)
            {
                for (int i = source.entries.Count - 1; i >= 0; i--)
                {
                    if (IsTargetInAnotherScene(source, source.entries[i]))
                    {
                        MoveEntryToTargetScene(source, source.entries[i]);
                    }
                }
            }
        }

        private static bool IsTargetInAnotherScene(GuidRegistry registry, GuidRegistry.Entry entry)
        {
            return SceneObjects.TryGetScene(entry.target, out Scene scene) && scene != registry.gameObject.scene &&
                   !EditorSceneManager.IsPreviewScene(scene);
        }

        private static void MoveEntryToTargetScene(GuidRegistry source, GuidRegistry.Entry entry)
        {
            if (!GUID.TryParse(entry.guid, out GUID guid) || !SceneObjects.TryGetScene(entry.target, out Scene scene))
            {
                return;
            }

            using EditScope scope = BeginEdit();
            GuidRegistry destination = GetOrCreateRegistry(scene);
            if (AddEntry(destination, guid, entry.target) == AddEntryResult.Refused)
            {
                Object holder = destination.entries.Find(other => other.guid == entry.guid && other.target).target;
                Debug.LogWarning(
                    $"[Cross Scene References] '{GetHierarchyLabel(entry.target)}' moved to scene '{scene.name}', where '{GetHierarchyLabel(holder)}' is " +
                    "already the target of the same references. To keep them on the moved object, delete the other one, then save.", entry.target);
                return;
            }

            RemoveEntry(source, entry.guid, entry.target);
        }

        /// <summary>
        ///     Returns the scene's registry, or null if there is none. If the lookup doesn't have it yet, the root
        ///     objects of the scene are searched.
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

            // GetRootGameObjects also returns hidden objects, so it includes the registry.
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
            ThrowIfNotEditing();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                throw new ArgumentException("The scene must be loaded.", nameof(scene));
            }

            GuidRegistry registry = FindRegistry(scene);
            if (registry)
            {
                ActivateRegistry(registry);
                return registry;
            }

            registry = CreateRegistryWithoutUndo(scene);
            Undo.RegisterCreatedObjectUndo(registry.gameObject, "Edit Cross Scene References");

            // Registering the new object ended Undo's recording of the registries in open edit scopes. They can still
            // change, so they have to be recorded again.
            foreach (GuidRegistry edited in Edited)
            {
                Undo.RecordObject(edited, "Edit Cross Scene References");
            }

            return registry;
        }

        internal static GuidRegistry CreateRegistryWithoutUndo(Scene scene)
        {
            var go = new GameObject(GuidRegistry.ObjectName)
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.NotEditable
            };
            SceneManager.MoveGameObjectToScene(go, scene);
            return go.AddComponent<GuidRegistry>();
        }

        /// <summary>
        ///     Starts a change to the entries of one or more registries. When the outermost scope ends, all changes are
        ///     recorded for Undo and applied to the lookup together, and until then GUIDs resolve as they did before.
        /// </summary>
        /// <param name="registry">
        ///     The registry that is about to change, or null if inner scopes will name the registries.
        /// </param>
        /// <param name="recordUndo">False for automatic repairs, which the user shouldn't be able to undo.</param>
        internal static EditScope BeginEdit(GuidRegistry registry = null, bool recordUndo = true)
        {
            if (registry && !Edited.Contains(registry))
            {
                ThrowIfNotEditing();
                if (recordUndo)
                {
                    Undo.RecordObject(registry, "Edit Cross Scene References");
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
                GuidLookup.RefreshRegistries(edited);
            }
        }

        internal enum AddEntryResult
        {
            Added,
            TookOrphan,

            /// <summary>The registry already lists the GUID for the target, so nothing changed.</summary>
            AlreadyListed,

            /// <summary>The registry already lists the GUID for another live object, so nothing changed.</summary>
            Refused
        }

        /// <summary>
        ///     Adds an entry for the GUID and its target, which must be in the registry's scene. If an orphan has the
        ///     GUID, its entry is replaced.
        /// </summary>
        internal static AddEntryResult AddEntry(GuidRegistry registry, GUID guid, Object target)
        {
            if (!SceneObjects.TryGetScene(target, out Scene targetScene) || targetScene != registry.gameObject.scene)
            {
                throw new ArgumentException("The target must be a GameObject or component in the registry's scene.",
                    nameof(target));
            }

            List<GuidRegistry.Entry> entries = registry.entries;
            GuidRegistry.Entry entry = CreateEntry(guid, target);
            if (FindEntryIndex(entries, entry.guid, target) >= 0)
            {
                return AddEntryResult.AlreadyListed;
            }

            int index = FindFirstEntryIndex(entries, entry.guid);
            int orphan = -1;
            for (int i = index; i < entries.Count && entries[i].guid == entry.guid; i++)
            {
                if (entries[i].target)
                {
                    return AddEntryResult.Refused;
                }

                orphan = i;
            }

            using EditScope scope = BeginEdit(registry);
            if (orphan >= 0)
            {
                entries[orphan] = entry;
                return AddEntryResult.TookOrphan;
            }

            entries.Insert(index, entry);
            return AddEntryResult.Added;
        }

        /// <summary>
        ///     Checks whether a registry lists the GUID for another live object, or for an orphan that had another type
        ///     than <paramref name="target" />. An orphan can have the target's GUID if the target is a new component
        ///     that got the fileID of a removed one, because the GUID is computed from the fileID.
        /// </summary>
        internal static bool IsListedForAnotherObject(GUID guid, Object target)
        {
            string text = guid.ToString();
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                List<GuidRegistry.Entry> entries = registry.entries;
                for (int i = FindFirstEntryIndex(entries, text); i < entries.Count && entries[i].guid == text; i++)
                {
                    if (entries[i].target ? entries[i].target != target : entries[i].cachedTarget != CachedTarget.FormatEntryLine(guid, target))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        ///     Removes the entry that lists <paramref name="guid" /> for <paramref name="target" />, or for an orphan
        ///     if the target is null. Returns false if there is no such entry.
        /// </summary>
        internal static bool RemoveEntry(GuidRegistry registry, GUID guid, Object target)
        {
            return RemoveEntry(registry, guid.ToString(), target);
        }

        /// <summary>
        ///     Removes an entry like <see cref="RemoveEntry(GuidRegistry, GUID, Object)" />, but also accepts text that
        ///     isn't a valid GUID.
        /// </summary>
        internal static bool RemoveEntry(GuidRegistry registry, string guid, Object target)
        {
            int index = FindEntryIndex(registry.entries, guid, target);
            if (index < 0)
            {
                return false;
            }

            using EditScope scope = BeginEdit(registry);
            registry.entries.RemoveAt(index);
            return true;
        }

        internal static GuidRegistry.Entry CreateEntry(GUID guid, Object target)
        {
            return new GuidRegistry.Entry
            {
                guid = guid.ToString(),
                target = target,
                cachedTarget = CachedTarget.FormatEntryLine(guid, target)
            };
        }

        private static void ActivateRegistry(GuidRegistry registry)
        {
            if (!registry)
            {
                return;
            }

            registry.gameObject.SetActive(true);
            registry.enabled = true;
        }

        /// <summary>
        ///     Returns the index of the entry that lists <paramref name="guid" /> for <paramref name="target" />, or
        ///     for an orphan if the target is null. Returns -1 if there is no such entry.
        /// </summary>
        internal static int FindEntryIndex(List<GuidRegistry.Entry> entries, string guid, Object target)
        {
            for (int i = FindFirstEntryIndex(entries, guid); i < entries.Count && entries[i].guid == guid; i++)
            {
                if (entries[i].target == target)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        ///     Returns the index of the first entry for <paramref name="guid" />, or the index where such an entry has
        ///     to be inserted.
        /// </summary>
        private static int FindFirstEntryIndex(List<GuidRegistry.Entry> entries, string guid)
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

        /// <summary>Returns the object's path in the Hierarchy, followed by its type if it is a component.</summary>
        internal static string GetHierarchyLabel(Object target)
        {
            if (!SceneObjects.TryGetGuidTarget(target, out _, out GameObject go))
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
