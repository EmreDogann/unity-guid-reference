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
    ///     Finds, creates and edits scene registries. Every edit keeps the entries sorted by GUID.
    /// </summary>
    [InitializeOnLoad]
    internal static class GuidRegistryUtility
    {
        // Reused by FindRegistry.
        private static readonly List<GameObject> Roots = new List<GameObject>();

        static GuidRegistryUtility()
        {
            // Undo and redo write a registry's entries back in place. The registry flags itself when that happens.
            Undo.undoRedoEvent += (in UndoRedoInfo _) => RefreshDeserialized();

            // Clear any playmode state before going back into edit mode.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    GuidLookup.Reset();
                }
            };

            // A registry is never inactive, so the scene file can't hold one that doesn't register.
            EditorSceneManager.sceneSaving += (scene, _) => Activate(FindRegistry(scene));

            // A target moved to another scene takes its GUIDs along, in the move's Undo step.
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        /// <summary>
        ///     Changes whenever a registry is created, or modified.
        /// </summary>
        internal static int Version { get; private set; }

        /// <summary>
        ///     Records a change to <paramref name="registry" />, and refreshes its registrations in the lookup.
        /// </summary>
        internal static void MarkChanged(GuidRegistry registry)
        {
            MarkChanged(new[] { registry });
        }

        /// <summary>
        ///     Records a change to several registries, and refreshes them in the lookup together.
        /// </summary>
        private static void MarkChanged(IReadOnlyList<GuidRegistry> registries)
        {
            Version++;
            foreach (GuidRegistry registry in registries)
            {
                registry.Deserialized = false;
            }

            GuidLookup.Refresh(registries);
        }

        /// <summary>
        ///     Refreshes the registries that Unity wrote serialized data into.
        /// </summary>
        private static void RefreshDeserialized()
        {
            List<GuidRegistry> changed = null;
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                if (registry.Deserialized)
                {
                    (changed ??= new List<GuidRegistry>()).Add(registry);
                }
            }

            if (changed != null)
            {
                MarkChanged(changed);
            }
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            // Before MoveStrayEntries records the registries for Undo.
            GuidHierarchyDrop.Restore();
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeGameObjectParent)
                {
                    continue;
                }

                stream.GetChangeGameObjectParentEvent(i, out ChangeGameObjectParentEventArgs args);
                if (args.previousScene != args.newScene)
                {
                    MoveStrayEntries();
                    return;
                }
            }
        }

        /// <summary>
        ///     Moves each entry whose target is now in another scene to that scene's registry. An entry stays, with a
        ///     warning, if that registry already uses its GUID for another object.
        /// </summary>
        internal static void MoveStrayEntries()
        {
            var changed = new List<GuidRegistry>();

            // A copy, because GetOrCreateRegistry adds to the lookup's registries.
            foreach (GuidRegistry source in new List<GuidRegistry>(GuidLookup.Registries))
            {
                Scene scene = source.gameObject.scene;
                for (int i = source.entries.Count - 1; i >= 0; i--)
                {
                    GuidRegistry.Entry entry = source.entries[i];
                    if (!SceneObjects.TryGetScene(entry.target, out Scene targetScene) || targetScene == scene ||
                        EditorSceneManager.IsPreviewScene(targetScene))
                    {
                        continue;
                    }

                    GuidRegistry destination = GetOrCreateRegistry(targetScene);
                    int index = FindIndexOf(destination.entries, entry.guid);
                    Object held = index >= 0 ? destination.entries[index].target : null;
                    if (held && held != entry.target)
                    {
                        Debug.LogWarning(
                            $"[GuidRegistry] '{entry.label}' moved to scene '{targetScene.name}', which already uses " +
                            $"its GUID {entry.guid} for another object. The GUID stays in scene '{scene.name}' and " +
                            "is lost when that scene is saved.", entry.target);
                        continue;
                    }

                    RecordUndo(source);
                    RecordUndo(destination);
                    source.entries.RemoveAt(i);

                    // The hierarchy path may have changed. An orphan for the GUID is taken over.
                    entry.label = GetLabel(entry.target);
                    if (index >= 0)
                    {
                        destination.entries[index] = entry;
                    }
                    else
                    {
                        destination.entries.Insert(FindInsertIndex(destination.entries, entry.guid), entry);
                    }

                    if (!changed.Contains(destination))
                    {
                        changed.Add(destination);
                    }

                    if (!changed.Contains(source))
                    {
                        changed.Add(source);
                    }
                }
            }

            if (changed.Count > 0)
            {
                Undo.FlushUndoRecordObjects();
                MarkChanged(changed);
            }
        }

        /// <summary>
        ///     The registry of a loaded scene, or null.
        /// </summary>
        internal static GuidRegistry TryGetRegistry(Scene scene)
        {
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                if (registry.gameObject.scene == scene)
                {
                    return registry;
                }
            }

            return null;
        }

        /// <summary>
        ///     Searches the scene's root objects for its registry, for scenes whose registry the lookup doesn't hold.
        /// </summary>
        internal static GuidRegistry FindRegistry(Scene scene)
        {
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
            if (!scene.IsValid() || !scene.isLoaded)
            {
                throw new ArgumentException("The scene must be loaded.", nameof(scene));
            }

            GuidRegistry registry = TryGetRegistry(scene);
            if (registry)
            {
                return registry;
            }

            var go = new GameObject(GuidRegistry.ObjectName)
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.NotEditable
            };
            SceneManager.MoveGameObjectToScene(go, scene);
            registry = go.AddComponent<GuidRegistry>();
            registry.sceneGuid = AssetDatabase.AssetPathToGUID(scene.path);
            MarkChanged(registry);

            Undo.RegisterCreatedObjectUndo(go, "Create GUID Registry");
            return registry;
        }

        internal static void AddEntry(GuidRegistry registry, GUID guid, Object target)
        {
            if (!SceneObjects.TryGetScene(target, out Scene targetScene) || targetScene != registry.gameObject.scene)
            {
                throw new ArgumentException("The target must be a GameObject or component in the registry's scene.",
                    nameof(target));
            }

            GuidRegistry.Entry entry = CreateEntry(guid, target);
            RecordUndo(registry);
            registry.entries.Insert(FindInsertIndex(registry.entries, entry.guid), entry);
            Changed(registry);
        }

        internal static bool RemoveEntry(GuidRegistry registry, GUID guid)
        {
            int index = FindIndexOf(registry.entries, guid.ToString());
            if (index < 0)
            {
                return false;
            }

            RecordUndo(registry);
            registry.entries.RemoveAt(index);
            Changed(registry);
            return true;
        }

        /// <summary>
        ///     Points the orphan entry for <paramref name="guid" /> at <paramref name="target" />, a GUID target in the
        ///     registry's scene, and writes its label again. False if the registry has no orphan for that GUID.
        /// </summary>
        internal static bool Reclaim(GuidRegistry registry, GUID guid, Object target)
        {
            string guidText = guid.ToString();
            int index = registry.entries.FindIndex(entry => entry.guid == guidText && !entry.target);
            if (index < 0)
            {
                return false;
            }

            RecordUndo(registry);
            registry.entries[index] = CreateEntry(guid, target);
            Changed(registry);
            return true;
        }

        internal static GuidRegistry.Entry CreateEntry(GUID guid, Object target)
        {
            return new GuidRegistry.Entry
            {
                guid = guid.ToString(),
                target = target,
                typeName = target.GetType().FullName,
                label = GetLabel(target)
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

        private static void RecordUndo(GuidRegistry registry)
        {
            Undo.RecordObject(registry, "Edit GUIDs");
        }

        private static void Changed(GuidRegistry registry)
        {
            Undo.FlushUndoRecordObjects();
            MarkChanged(registry);
        }

        /// <summary>
        ///     The index of the entry for <paramref name="guidText" />, or -1 if not found.
        /// </summary>
        private static int FindIndexOf(List<GuidRegistry.Entry> entries, string guidText)
        {
            return entries.FindIndex(entry => entry.guid == guidText);
        }

        /// <summary>
        ///     Find the sorted index to insert `guid` into.
        /// </summary>
        private static int FindInsertIndex(List<GuidRegistry.Entry> entries, string guid)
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

        private static string GetLabel(Object target)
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
