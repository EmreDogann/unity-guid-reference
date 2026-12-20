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
    internal static class GuidRegistryUtility
    {
        private const string RegistryObjectName = "GuidRegistry";

        // Reused by TryGetRegistry when it has to search a scene.
        private static readonly List<GameObject> Roots = new List<GameObject>();

        // Each loaded scene's registry, or null for a scene known to have none. The header badges
        // look registries up on every GUI event, and a search walks every root object of the scene.
        private static readonly Dictionary<Scene, GuidRegistry> RegistryCache = new Dictionary<Scene, GuidRegistry>();

        static GuidRegistryUtility()
        {
            // A cached registry is checked on every use, but a cached "none" is only right until a registry can
            // appear without GetOrCreateRegistry: undo or redo of its creation, a scene (re)loading, or any other
            // change to the hierarchy.
            EditorApplication.hierarchyChanged += RegistryCache.Clear;
            Undo.undoRedoEvent += (in UndoRedoInfo _) => RegistryCache.Clear();
            EditorSceneManager.sceneOpened += (_, _) => RegistryCache.Clear();
            EditorSceneManager.sceneClosed += _ => RegistryCache.Clear();
            EditorSceneManager.newSceneCreated += (_, _, _) => RegistryCache.Clear();
            SceneManager.sceneLoaded += (_, _) => RegistryCache.Clear();
            SceneManager.sceneUnloaded += _ => RegistryCache.Clear();
        }

        /// <summary>
        ///     Changes whenever a registry is created or edited, so what is read from registries can be cached.
        /// </summary>
        internal static int Version { get; private set; }

        internal static void MarkChanged()
        {
            Version++;
        }

        internal static GuidRegistry TryGetRegistry(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return null;
            }

            if (RegistryCache.TryGetValue(scene, out GuidRegistry cached))
            {
                if (cached is null)
                {
                    return null;
                }

                if (cached && cached.gameObject.scene == scene)
                {
                    return cached;
                }
            }

            GuidRegistry registry = FindRegistry(scene);
            RegistryCache[scene] = registry;
            return registry;
        }

        /// <summary>
        ///     Searches the scene's root objects for its registry.
        /// </summary>
        private static GuidRegistry FindRegistry(Scene scene)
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

            GameObject go = new GameObject(RegistryObjectName) { hideFlags = HideFlags.HideInHierarchy };
            SceneManager.MoveGameObjectToScene(go, scene);
            registry = go.AddComponent<GuidRegistry>();
            registry.sceneGuid = AssetDatabase.AssetPathToGUID(scene.path);
            RegistryCache[scene] = registry;
            MarkChanged();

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
            Record(registry);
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

            Record(registry);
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

            Record(registry);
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

        private static void Record(GuidRegistry registry)
        {
            Undo.RecordObject(registry, "Edit GUIDs");
        }

        private static void Changed(GuidRegistry registry)
        {
            Undo.FlushUndoRecordObjects();
            MarkChanged();
        }

        /// <summary>
        ///     The index of the entry for <paramref name="guidText" />, or -1 if not found.
        /// </summary>
        private static int FindIndexOf(List<GuidRegistry.Entry> entries, string guidText)
        {
            return entries.FindIndex(entry => entry.guid == guidText);
        }

        /// <summary>
        ///     Find the sorted index to insert `guidText` into.
        /// </summary>
        private static int FindInsertIndex(List<GuidRegistry.Entry> entries, string guidText)
        {
            int low = 0;
            int high = entries.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (string.CompareOrdinal(entries[middle].guid, guidText) < 0)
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
            GameObject go = SceneObjects.GetGameObject(target);
            string path = go.name;
            for (Transform parent = go.transform.parent; parent; parent = parent.parent)
            {
                path = $"{parent.name}/{path}";
            }

            return target is Component ? $"{path} \u00b7 {target.GetType().Name}" : path;
        }
    }
}
