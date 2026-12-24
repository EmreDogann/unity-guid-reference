using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Finds the targets that no registry lists, by the scene, fileID and type that each reference stores. Only in Edit Mode.
    /// </summary>
    /// <remarks>
    ///     Unity can't find an object by fileID without reading its whole scene. So one pass looks for all of a scene's
    ///     targets, and keeps what it finds.
    /// </remarks>
    [InitializeOnLoad]
    internal static class ReferencedObjects
    {
        // Every target that a saved file or one of Lines names. Null until needed.
        private static Dictionary<GUID, List<CachedTarget>> _targetsByGuid;
        private static Dictionary<GUID, Dictionary<ulong, List<CachedTarget>>> _targetsByScene;

        // The stored targets of references seen since the tables were last dropped. The index only knows saved files.
        private static readonly Dictionary<string, CachedTarget> Lines = new Dictionary<string, CachedTarget>();

        // For each open scene. By handle, because a Scene as the key allocates.
        private static readonly Dictionary<SceneHandle, FoundObjects> Found = new Dictionary<SceneHandle, FoundObjects>();

        private static bool _savedAs;

        static ReferencedObjects()
        {
            GuidLookup.EditorResolve = Resolve;
            GuidLookup.EditorGetGuids = GetGuids;
            GuidLookup.EditorHasNewScene = () => CanSearch && TryGetNewScene(out _);

            // A field may show a target that just came or went.
            EditorSceneManager.sceneOpened += (_, _) => Refresh(notify: true);
            EditorSceneManager.sceneClosed += _ => Refresh(notify: true);

            // Save As gives the open scene another asset GUID.
            EditorSceneManager.sceneSaving += (scene, path) => _savedAs |= path != scene.path;
            EditorSceneManager.sceneSaved += _ =>
            {
                if (_savedAs)
                {
                    Forget();
                }
            };

            EditorApplication.playModeStateChanged += state =>
            {
                if (state is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.EnteredEditMode)
                {
                    Forget();
                }
            };
        }

        /// <summary>The number of passes over a scene, for tests.</summary>
        internal static int Passes { get; private set; }

        private static bool CanSearch => GuidRegistryUtility.IsEditing && !BuildPipeline.isBuildingPlayer;

        /// <summary>Drops closed scenes and destroyed objects.</summary>
        /// <param name="searchAgain">Whether objects may have come back, so that missing ones are looked for again.</param>
        /// <param name="notify">Whether to notify even if nothing is dropped.</param>
        internal static void Refresh(bool searchAgain = true, bool notify = false)
        {
            if (!GuidRegistryUtility.IsEditing)
            {
                return;
            }

            foreach (FoundObjects closed in Found.Values.Where(found => !found.Scene.isLoaded).ToArray())
            {
                notify |= Found.Remove(closed.Scene.handle);
            }

            foreach (FoundObjects found in Found.Values)
            {
                // A destroyed object only compares equal to null.
                foreach (ulong fileId in found.Objects.Where(pair => !pair.Value && (searchAgain || pair.Value is not null))
                             .Select(pair => pair.Key).ToArray())
                {
                    found.Objects.Remove(fileId);
                    if (!searchAgain)
                    {
                        found.Objects.Add(fileId, null);
                    }

                    notify = true;
                }
            }

            if (notify)
            {
                GuidLookup.NotifyChanged();
            }
        }

        /// <summary>Drops the targets, because the references in a saved file changed. The scenes' objects didn't.</summary>
        internal static void OnReferencesChanged()
        {
            _targetsByGuid = null;
            _targetsByScene = null;
            Lines.Clear();
            GuidLookup.NotifyChanged();
        }

        /// <summary>Drops everything.</summary>
        internal static void Forget()
        {
            _savedAs = false;
            Found.Clear();
            OnReferencesChanged();
        }

        /// <summary>The live object for a GUID that no index resolves, or null.</summary>
        /// <param name="line">The reference's stored target, or null.</param>
        private static Object Resolve(GUID guid, string line)
        {
            // Read even if nothing can be searched now, because the reference may not pass it again.
            bool isStored = TryReadLine(line, out CachedTarget stored, out bool isNew) && stored.Guid == guid;
            if (!CanSearch)
            {
                return null;
            }

            AddNewScenes();
            if (isStored)
            {
                Object obj = Find(stored);
                if (obj && isNew)
                {
                    // A lookup without the line may have found nothing.
                    GuidLookup.NotifyChanged();
                }

                return obj;
            }

            BuildTables();
            if (_targetsByGuid.TryGetValue(guid, out List<CachedTarget> targets))
            {
                // Not a foreach, because a pass can run callbacks that add a target.
                for (int i = 0; i < targets.Count; i++)
                {
                    if (Find(targets[i]) is { } obj)
                    {
                        return obj;
                    }
                }
            }

            return null;
        }

        /// <summary>The target that the line names, which joins the tables if they exist.</summary>
        /// <param name="isNew">Whether the tables didn't list the target yet.</param>
        private static bool TryReadLine(string line, out CachedTarget target, out bool isNew)
        {
            isNew = false;
            target = default;
            if (string.IsNullOrEmpty(line) || (!Lines.TryGetValue(line, out target) && !CachedTarget.TryParse(line, out target)))
            {
                return false;
            }

            isNew = Lines.TryAdd(line, target) && _targetsByGuid != null && AddTarget(target);
            return true;
        }

        /// <summary>Adds the GUIDs that references give the object. Its fileID can be read, so that needs no pass.</summary>
        private static void GetGuids(Object obj, List<GUID> guids)
        {
            if (!CanSearch || !SceneObjects.TryGetScene(obj, out Scene scene))
            {
                return;
            }

            AddNewScenes();
            if (!Found.TryGetValue(scene.handle, out FoundObjects found) || found.SceneGuid.Empty())
            {
                return;
            }

            BuildTables();
            ulong fileId = GetFileId(obj);
            if (!_targetsByScene.TryGetValue(found.SceneGuid, out Dictionary<ulong, List<CachedTarget>> byFileId) ||
                !byFileId.TryGetValue(fileId, out List<CachedTarget> targets))
            {
                return;
            }

            foreach (CachedTarget target in targets)
            {
                // The first object keeps a GUID that two share.
                if (target.HasTypeOf(obj) && !(GuidLookup.TryFind(target.Guid, out Object other) && other && other != obj))
                {
                    guids.Add(target.Guid);
                }
            }

            found.Objects[fileId] = obj;
        }

        /// <summary>The target's object if its scene is open, or null.</summary>
        private static Object Find(CachedTarget target)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                if (!Found.TryGetValue(SceneManager.GetSceneAt(i).handle, out FoundObjects found) || found.SceneGuid != target.Scene)
                {
                    continue;
                }

                if (!found.Objects.TryGetValue(target.FileId, out Object obj))
                {
                    Search(found);
                    found.Objects.TryGetValue(target.FileId, out obj);
                }

                if (obj && target.HasTypeOf(obj))
                {
                    return obj;
                }
            }

            return null;
        }

        /// <summary>Looks in one pass for all of the scene's targets that weren't looked for yet.</summary>
        private static void Search(FoundObjects known)
        {
            BuildTables();
            if (!_targetsByScene.TryGetValue(known.SceneGuid, out Dictionary<ulong, List<CachedTarget>> targets))
            {
                return;
            }

            static bool IsListed(CachedTarget target)
            {
                return GuidLookup.TryFind(target.Guid, out Object listed) && listed;
            }

            HashSet<ulong> missing = targets.Where(pair => !known.Objects.ContainsKey(pair.Key) && !pair.Value.TrueForAll(IsListed))
                .Select(pair => pair.Key).ToHashSet();
            if (missing.Count == 0)
            {
                return;
            }

            Passes++;
            Dictionary<ulong, Object> found = Find(known.Scene, missing);
            foreach (KeyValuePair<ulong, Object> pair in found)
            {
                known.Objects.Add(pair.Key, pair.Value);
            }

            foreach (ulong fileId in missing)
            {
                known.Objects.Add(fileId, null);
            }
        }

        /// <summary>The scene's objects with one of the <paramref name="missing" /> fileIDs, which are removed from it.</summary>
        private static Dictionary<ulong, Object> Find(Scene scene, HashSet<ulong> missing)
        {
            var found = new Dictionary<ulong, Object>();
            var components = new List<Component>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                root.GetComponentsInChildren(true, components);
                foreach (Component component in components)
                {
                    // Null for a missing script.
                    if (component is null)
                    {
                        continue;
                    }

                    Object obj = component is Transform ? component.gameObject : component;
                    ulong fileId = GetFileId(obj);
                    if (missing.Remove(fileId))
                    {
                        found.Add(fileId, obj);
                    }
                }

                if (missing.Count == 0)
                {
                    break;
                }
            }

            return found;
        }

        private static ulong GetFileId(Object obj)
        {
            return GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(obj));
        }

        private static void AddNewScenes()
        {
            bool added = false;
            while (TryGetNewScene(out Scene scene))
            {
                Found.Add(scene.handle, new FoundObjects(scene));
                added = true;
            }

            if (added)
            {
                // Every unresolved reference may have its target now, not only the one that is looking.
                GuidLookup.RaiseChanged();
            }
        }

        /// <summary>A scene with objects that no lookup has seen yet.</summary>
        private static bool TryGetNewScene(out Scene scene)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                scene = SceneManager.GetSceneAt(i);
                if (!Found.ContainsKey(scene.handle) && scene.isLoaded)
                {
                    return true;
                }
            }

            scene = default;
            return false;
        }

        private static void BuildTables()
        {
            if (_targetsByGuid != null)
            {
                return;
            }

            IEnumerable<CachedTarget> targets = GuidReferenceIndex.Current.Files.Values.SelectMany(file => file.References).Concat(Lines.Values);
            _targetsByGuid = new Dictionary<GUID, List<CachedTarget>>();
            _targetsByScene = new Dictionary<GUID, Dictionary<ulong, List<CachedTarget>>>();
            foreach (CachedTarget target in targets)
            {
                AddTarget(target);
            }
        }

        /// <returns>False if the tables already list it.</returns>
        private static bool AddTarget(CachedTarget target)
        {
            if (!_targetsByScene.TryGetValue(target.Scene, out Dictionary<ulong, List<CachedTarget>> byFileId))
            {
                byFileId = new Dictionary<ulong, List<CachedTarget>>();
                _targetsByScene.Add(target.Scene, byFileId);
            }

            return Add(byFileId, target.FileId, target) && Add(_targetsByGuid, target.Guid, target);
        }

        private static bool Add<T>(Dictionary<T, List<CachedTarget>> table, T key, CachedTarget target)
        {
            if (!table.TryGetValue(key, out List<CachedTarget> targets))
            {
                targets = new List<CachedTarget>(1);
                table.Add(key, targets);
            }
            else if (targets.Contains(target))
            {
                return false;
            }

            targets.Add(target);
            return true;
        }

        /// <summary>What is known about an open scene's objects.</summary>
        private sealed class FoundObjects
        {
            internal readonly Scene Scene;
            internal readonly GUID SceneGuid;

            /// <summary>By fileID. Null for an object that the scene doesn't have.</summary>
            internal readonly Dictionary<ulong, Object> Objects = new Dictionary<ulong, Object>();

            internal FoundObjects(Scene scene)
            {
                Scene = scene;
                SceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            }
        }
    }
}
