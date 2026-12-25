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
    ///     Finds the targets that no registry lists, by the scene, fileID and type that each reference stores.
    ///     In Play Mode, it also adds them to their scene's registry, as in a build.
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

        // False if they were made while the index wasn't there yet, so only from Lines.
        private static bool _hasIndex;

        // The stored targets of references seen since the tables were last dropped. The index only knows saved files.
        private static readonly Dictionary<string, CachedTarget> Lines = new Dictionary<string, CachedTarget>();

        // For each open scene. By handle, because a Scene as the key allocates.
        private static readonly Dictionary<SceneHandle, FoundObjects> Found = new Dictionary<SceneHandle, FoundObjects>();

        // Objects in DontDestroyOnLoad have no GlobalObjectId. Only this internal method still knows their fileID.
        private static readonly Func<Object, ulong> GetFileIdHint = (Func<Object, ulong>)Delegate.CreateDelegate(
            typeof(Func<Object, ulong>), typeof(Unsupported), "GetFileIDHint", false, false);

        private static bool _savedAs;

        static ReferencedObjects()
        {
            GuidLookup.EditorResolve = Resolve;
            GuidLookup.EditorGetGuids = GetGuids;
            GuidLookup.EditorHasNewScene = () => CanSearch && TryGetNewScene(out _);

            // A field may show a target that just came or went.
            EditorSceneManager.sceneOpened += (_, _) => Refresh(notify: true);
            EditorSceneManager.sceneClosed += _ => Refresh(notify: true);

            // Only sent in Play Mode.
            SceneManager.sceneLoaded += (scene, _) =>
            {
                AddNewScenes();
                if (Found.TryGetValue(scene.handle, out FoundObjects found))
                {
                    found.HasLoaded = true;
                }
            };
            SceneManager.sceneUnloaded += scene => Found.Remove(scene.handle);

            // Save As gives the open scene another asset GUID.
            EditorSceneManager.sceneSaving += (scene, path) => _savedAs |= path != scene.path;
            EditorSceneManager.sceneSaved += _ =>
            {
                if (_savedAs)
                {
                    Forget();
                }
            };

            // Not once Play Mode has started, because its scenes were searched as they loaded.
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

        /// <summary>Not while Play Mode starts or ends, or while a player builds.</summary>
        private static bool CanSearch =>
            Application.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer;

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

        /// <summary>Searches a scene that Play Mode loaded, before its objects can move to another one.</summary>
        internal static void OnSceneLoaded(Scene scene)
        {
            if (GuidReferenceIndex.Existing != null && CanSearch)
            {
                AddNewScenes();
                if (TryGetFound(scene, out FoundObjects found))
                {
                    Search(found);
                }
            }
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

            isNew = Lines.TryAdd(line, target) && _targetsByGuid != null && AddTarget(target) && _hasIndex;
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
            if (!TryGetFound(scene, out FoundObjects found) || found.SceneGuid.Empty())
            {
                return;
            }

            BuildTables();
            ulong fileId = GetFileId(obj, false);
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

            // In Play Mode, a pass has to find it, because that also adds it to the registry.
            if (!Application.isPlaying)
            {
                found.Objects[fileId] = obj;
            }
        }

        /// <summary>The target's object if its scene is open, or null.</summary>
        private static Object Find(CachedTarget target)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                if (!TryGetFound(SceneManager.GetSceneAt(i), out FoundObjects found) || found.SceneGuid != target.Scene)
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
            // The stored target that asks is in Lines, so this doesn't have to wait.
            BuildTables(false);
            if (!_targetsByScene.TryGetValue(known.SceneGuid, out Dictionary<ulong, List<CachedTarget>> targets))
            {
                return;
            }

            // In Play Mode, another copy of the scene may list them, but goes when that one unloads.
            bool isPlaying = Application.isPlaying;
            GuidRegistry registry = isPlaying ? GuidRegistryUtility.FindRegistry(known.Scene) : null;
            bool IsListed(CachedTarget target)
            {
                return isPlaying
                    ? registry && registry.Index.TryResolve(target.Guid, out Object listed) && listed
                    : GuidLookup.TryFind(target.Guid, out listed) && listed;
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

            if (!isPlaying)
            {
                return;
            }

            // A copy, because callbacks can change the tables.
            (CachedTarget, Object)[] added = found.SelectMany(pair => targets[pair.Key]
                .Where(target => target.HasTypeOf(pair.Value) && !IsListed(target)).Select(target => (target, pair.Value))).ToArray();
            if (added.Length == 0)
            {
                return;
            }

            registry = registry ? registry : GuidRegistryUtility.CreateRegistry(known.Scene);

            // After a script reload in Play Mode, the lookup has lost its registries.
            if (!GuidLookup.Registries.Contains(registry))
            {
                GuidLookup.AddRegistry(registry);
            }

            foreach ((CachedTarget target, Object obj) in added)
            {
                // The first object keeps a GUID that two targets share.
                if (!IsListed(target))
                {
                    registry.Index.Set(target.Guid, obj);
                }
            }

            GuidLookup.WarnShared(registry);
            GuidLookup.NotifyChanged();
        }

        /// <summary>The scene's objects with one of the <paramref name="missing" /> fileIDs, which are removed from it.</summary>
        private static Dictionary<ulong, Object> Find(Scene scene, HashSet<ulong> missing)
        {
            var found = new Dictionary<ulong, Object>();
            var components = new List<Component>();
            foreach (GameObject root in GetRoots(scene))
            {
                bool moved = root.scene != scene;
                root.GetComponentsInChildren(true, components);
                foreach (Component component in components)
                {
                    // Null for a missing script.
                    if (component is null)
                    {
                        continue;
                    }

                    Object obj = component is Transform ? component.gameObject : component;
                    ulong fileId = GetFileId(obj, moved);

                    // A moved object with a GUID is from another copy of the scene.
                    if (missing.Contains(fileId) && !(moved && GuidLookup.HasGuid(obj)))
                    {
                        found.Add(fileId, obj);
                        missing.Remove(fileId);
                    }
                }

                if (missing.Count == 0)
                {
                    break;
                }
            }

            return found;
        }

        /// <summary>The scene's roots, and in Play Mode the ones that an Awake may have moved to DontDestroyOnLoad.</summary>
        private static IEnumerable<GameObject> GetRoots(Scene scene)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            if (!Application.isPlaying || GetFileIdHint == null)
            {
                return roots;
            }

            // The only way to that scene is an object in it.
            var probe = new GameObject();
            Object.DontDestroyOnLoad(probe);
            Scene moved = probe.scene;
            Object.DestroyImmediate(probe);
            return roots.Concat(moved.GetRootGameObjects());
        }

        private static ulong GetFileId(Object obj, bool moved)
        {
            return moved ? GetFileIdHint(obj) : GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(obj));
        }

        /// <summary>False for a scene that is unloading, because its GUIDs go with its registry.</summary>
        private static bool TryGetFound(Scene scene, out FoundObjects found)
        {
            return Found.TryGetValue(scene.handle, out found) && (scene.isLoaded || !found.HasLoaded);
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
                // In an Awake, the scene isn't loaded yet but has its objects. Counting them is slow.
                scene = SceneManager.GetSceneAt(i);
                if (!Found.ContainsKey(scene.handle) && (Application.isPlaying ? scene.rootCount > 0 : scene.isLoaded))
                {
                    return true;
                }
            }

            scene = default;
            return false;
        }

        /// <param name="wait">Whether to wait for the index if the background scan still makes it.</param>
        private static void BuildTables(bool wait = true)
        {
            bool withIndex = wait || GuidReferenceIndex.Scan == null;
            if (_targetsByGuid != null && (_hasIndex || !withIndex))
            {
                return;
            }

            IEnumerable<CachedTarget> targets = Lines.Values;
            if (withIndex)
            {
                targets = GuidReferenceIndex.Current.Files.Values.SelectMany(file => file.References).Concat(targets);
            }

            _hasIndex = withIndex;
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

            /// <summary>False from its objects' first Awake until it has loaded.</summary>
            internal bool HasLoaded;

            /// <summary>By fileID. Null for an object that the scene doesn't have.</summary>
            internal readonly Dictionary<ulong, Object> Objects = new Dictionary<ulong, Object>();

            internal FoundObjects(Scene scene)
            {
                Scene = scene;
                SceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
                HasLoaded = scene.isLoaded;
            }
        }
    }
}
