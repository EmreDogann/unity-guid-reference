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
    ///     Finds objects that are referenced but not listed in a registry, and in Play Mode also adds them to the
    ///     registry of their scene. Unity has no fast way to find an object by its fileID, so each search goes through
    ///     the whole scene and looks for all of its targets at once.
    /// </summary>
    [InitializeOnLoad]
    internal static class ReferencedObjects
    {
        // These tables have the targets from the index and from TargetsByLine. They are null until they are needed.
        private static Dictionary<GUID, List<CachedTarget>> _targetsByGuid;
        private static Dictionary<GUID, Dictionary<ulong, List<CachedTarget>>> _targetsByScene;

        // This is false if the tables were built while the index wasn't ready yet, so that they only have the targets
        // from TargetsByLine.
        private static bool _hasIndex;

        // These are the targets of references that were read since the tables were last cleared. The index doesn't have
        // the ones that aren't saved yet.
        private static readonly Dictionary<string, CachedTarget> TargetsByLine = new Dictionary<string, CachedTarget>();

        // Each open scene has an entry. The key is the scene's handle, because using the Scene itself as the key
        // allocates memory.
        private static readonly Dictionary<SceneHandle, FoundObjects> Found = new Dictionary<SceneHandle, FoundObjects>();

        // Objects in DontDestroyOnLoad have no GlobalObjectId, and this internal Unity method is the only one that
        // still returns their fileID.
        private static readonly Func<Object, ulong> GetFileIdHint = (Func<Object, ulong>)Delegate.CreateDelegate(
            typeof(Func<Object, ulong>), typeof(Unsupported), "GetFileIDHint", false, false);

        private static bool _savedAs;

        static ReferencedObjects()
        {
            GuidLookup.EditorResolveReferencedGuid = ResolveReferencedGuid;
            GuidLookup.EditorCollectReferencedGuids = CollectReferencedGuids;
            GuidLookup.EditorHasUntrackedScene = () => CanSearch && TryGetUntrackedScene(out _);

            // The Inspector may be showing a reference to an object in this scene, so it always has to be notified.
            EditorSceneManager.sceneOpened += (_, _) => RemoveStaleObjects(notify: true);
            EditorSceneManager.sceneClosed += _ => RemoveStaleObjects(notify: true);

            // Unity only sends these two events in Play Mode.
            SceneManager.sceneLoaded += (scene, _) =>
            {
                TrackNewScenes();
                if (Found.TryGetValue(scene.handle, out FoundObjects found))
                {
                    found.HasLoaded = true;
                }
            };
            SceneManager.sceneUnloaded += scene => Found.Remove(scene.handle);

            // After "Save As", the open scene has another asset GUID, so its objects are no longer the targets of
            // references to the original scene.
            EditorSceneManager.sceneSaving += (scene, path) => _savedAs |= path != scene.path;
            EditorSceneManager.sceneSaved += _ =>
            {
                if (_savedAs)
                {
                    ClearAll();
                }
            };

            // This isn't done after Play Mode has started, because its scenes were already searched while they were
            // loading.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.EnteredEditMode)
                {
                    ClearAll();
                }
            };
        }

        /// <summary>Gets how many times a scene was searched, which is only used by tests.</summary>
        internal static int SceneSearchCount { get; private set; }

        /// <summary>Scenes can't be searched while Play Mode is starting or ending, or during a player build.</summary>
        private static bool CanSearch =>
            Application.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer;

        /// <summary>Forgets closed scenes and destroyed objects.</summary>
        /// <param name="searchAgain">
        ///     Whether objects that weren't found should be searched for again, because they may have been restored.
        /// </param>
        /// <param name="notify">Whether to notify references even if nothing was removed.</param>
        internal static void RemoveStaleObjects(bool searchAgain = true, bool notify = false)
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
                // A destroyed object only compares equal to null, while the value is really null for an object that
                // wasn't found.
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
                GuidLookup.NotifyTargetsChanged();
            }
        }

        /// <summary>
        ///     Forgets the targets, because the references in a saved file have changed. The objects that were found in
        ///     the open scenes are still correct.
        /// </summary>
        internal static void ClearTargets()
        {
            _targetsByGuid = null;
            _targetsByScene = null;
            TargetsByLine.Clear();
            GuidLookup.NotifyTargetsChanged();
        }

        internal static void ClearAll()
        {
            _savedAs = false;
            Found.Clear();
            ClearTargets();
        }

        /// <summary>Searches a scene that Play Mode is loading, before its objects can move to another scene.</summary>
        internal static void SearchLoadedScene(Scene scene)
        {
            if (GuidReferenceIndex.Existing != null && CanSearch)
            {
                TrackNewScenes();
                if (TryGetFoundObjects(scene, out FoundObjects found))
                {
                    SearchScene(found);
                }
            }
        }

        /// <summary>Returns the live object for a GUID that isn't in any index, or null if it can't be found.</summary>
        /// <param name="line">The target text that the reference stores, or null if it isn't known.</param>
        private static Object ResolveReferencedGuid(GUID guid, string line)
        {
            // The line is read even if no scene can be searched right now, because the reference may not pass it again
            // later.
            bool isStored = TryParseAndAddTarget(line, out CachedTarget stored, out bool isNew) && stored.Guid == guid;
            if (!CanSearch)
            {
                return null;
            }

            TrackNewScenes();
            if (isStored)
            {
                Object obj = FindObject(stored);
                if (obj && isNew)
                {
                    // An earlier lookup without this line may have found nothing, so other references have to look up
                    // their target again.
                    GuidLookup.NotifyTargetsChanged();
                }

                return obj;
            }

            BuildTargetTables();
            if (_targetsByGuid.TryGetValue(guid, out List<CachedTarget> targets))
            {
                // This can't be a foreach loop, because a search can run callbacks that add a target to the list.
                for (int i = 0; i < targets.Count; i++)
                {
                    if (FindObject(targets[i]) is { } obj)
                    {
                        return obj;
                    }
                }
            }

            return null;
        }

        /// <summary>Parses the line and adds its target to the tables, if they were already built.</summary>
        /// <param name="isNew">Whether this added a target that the complete tables didn't have.</param>
        private static bool TryParseAndAddTarget(string line, out CachedTarget target, out bool isNew)
        {
            isNew = false;
            target = default;
            if (string.IsNullOrEmpty(line) || (!TargetsByLine.TryGetValue(line, out target) && !CachedTarget.TryParseReferenceLine(line, out target)))
            {
                return false;
            }

            isNew = TargetsByLine.TryAdd(line, target) && _targetsByGuid != null && AddTargetToTables(target) && _hasIndex;
            return true;
        }

        /// <summary>
        ///     Adds the GUIDs that references use for the object. The fileID of a known object can be read directly, so
        ///     this doesn't have to search the scene.
        /// </summary>
        private static void CollectReferencedGuids(Object obj, List<GUID> guids)
        {
            if (!CanSearch || !SceneObjects.TryGetScene(obj, out Scene scene))
            {
                return;
            }

            TrackNewScenes();
            if (!TryGetFoundObjects(scene, out FoundObjects found) || found.SceneGuid.Empty())
            {
                return;
            }

            BuildTargetTables();
            ulong fileId = GetFileId(obj, false);
            if (!_targetsByScene.TryGetValue(found.SceneGuid, out Dictionary<ulong, List<CachedTarget>> byFileId) ||
                !byFileId.TryGetValue(fileId, out List<CachedTarget> targets))
            {
                return;
            }

            foreach (CachedTarget target in targets)
            {
                // If two objects have the same GUID, only the first one keeps it.
                if (target.MatchesTypeOf(obj) && !(GuidLookup.TryResolveRegistered(target.Guid, out Object other) && other && other != obj))
                {
                    guids.Add(target.Guid);
                }
            }

            // In Play Mode, the object has to be found by a search instead, because that also adds it to the registry.
            if (!Application.isPlaying)
            {
                found.Objects[fileId] = obj;
            }
        }

        /// <summary>Returns the target's object if its scene is open, and null otherwise.</summary>
        private static Object FindObject(CachedTarget target)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                if (!TryGetFoundObjects(SceneManager.GetSceneAt(i), out FoundObjects found) || found.SceneGuid != target.Scene)
                {
                    continue;
                }

                if (!found.Objects.TryGetValue(target.FileId, out Object obj))
                {
                    SearchScene(found);
                    found.Objects.TryGetValue(target.FileId, out obj);
                }

                if (obj && target.MatchesTypeOf(obj))
                {
                    return obj;
                }
            }

            return null;
        }

        /// <summary>Searches the scene once for all of its targets that haven't been searched for yet.</summary>
        private static void SearchScene(FoundObjects known)
        {
            // This doesn't wait for the background scan, because the target of the reference that is being resolved is
            // already in TargetsByLine.
            BuildTargetTables(waitForScan: false);
            if (!_targetsByScene.TryGetValue(known.SceneGuid, out Dictionary<ulong, List<CachedTarget>> targets))
            {
                return;
            }

            // In Play Mode, the same scene can be loaded twice. Targets that only the other copy lists are still
            // searched for, because their entries are gone when that copy unloads.
            bool isPlaying = Application.isPlaying;
            GuidRegistry registry = isPlaying ? GuidRegistryUtility.FindRegistry(known.Scene) : null;
            bool IsListed(CachedTarget target)
            {
                return isPlaying
                    ? registry && registry.Index.TryGetTarget(target.Guid, out Object listed) && listed
                    : GuidLookup.TryResolveRegistered(target.Guid, out listed) && listed;
            }

            HashSet<ulong> missing = targets.Where(pair => !known.Objects.ContainsKey(pair.Key) && !pair.Value.TrueForAll(IsListed))
                .Select(pair => pair.Key).ToHashSet();
            if (missing.Count == 0)
            {
                return;
            }

            SceneSearchCount++;
            Dictionary<ulong, Object> found = FindObjectsByFileId(known.Scene, missing);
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

            // The result is copied to an array, because callbacks can change the tables.
            (CachedTarget, Object)[] added = found.SelectMany(pair => targets[pair.Key]
                .Where(target => target.MatchesTypeOf(pair.Value) && !IsListed(target)).Select(target => (target, pair.Value))).ToArray();
            if (added.Length == 0)
            {
                return;
            }

            registry = registry ? registry : GuidRegistryUtility.CreateRegistryWithoutUndo(known.Scene);

            // A script reload in Play Mode clears the lookup, so the registry may have to be added again.
            if (!GuidLookup.Registries.Contains(registry))
            {
                GuidLookup.AddRegistry(registry);
            }

            foreach ((CachedTarget target, Object obj) in added)
            {
                // If two objects have the same GUID, only the first one keeps it.
                if (!IsListed(target))
                {
                    registry.Index.AddOrReplace(target.Guid, obj);
                }
            }

            GuidLookup.WarnAboutSharedGuids(registry);
            GuidLookup.NotifyTargetsChanged();
        }

        /// <summary>
        ///     Finds the scene's objects that have one of the <paramref name="missing" /> fileIDs, and removes the
        ///     fileIDs that were found from the set.
        /// </summary>
        internal static Dictionary<ulong, Object> FindObjectsByFileId(Scene scene, HashSet<ulong> missing)
        {
            var found = new Dictionary<ulong, Object>();
            var components = new List<Component>();
            foreach (GameObject root in GetSearchRoots(scene))
            {
                bool moved = root.scene != scene;
                root.GetComponentsInChildren(true, components);
                foreach (Component component in components)
                {
                    // A component with a missing script is null.
                    if (component is null)
                    {
                        continue;
                    }

                    Object obj = component is Transform ? component.gameObject : component;
                    ulong fileId = GetFileId(obj, moved);

                    // A moved object that already has a GUID comes from another copy of the scene.
                    if (missing.Contains(fileId) && !(moved && GuidLookup.HasRegisteredGuid(obj)))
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

        /// <summary>
        ///     Returns the root objects of the scene. In Play Mode, this includes the objects in DontDestroyOnLoad,
        ///     because an Awake method may already have moved some of the scene's objects there.
        /// </summary>
        private static IEnumerable<GameObject> GetSearchRoots(Scene scene)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            if (!Application.isPlaying || GetFileIdHint == null)
            {
                return roots;
            }

            // Unity has no method to get the DontDestroyOnLoad scene, so it is read from a temporary object that is
            // moved there.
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

        /// <summary>
        ///     Returns false for a scene that is unloading, because its GUIDs are removed together with its registry.
        /// </summary>
        private static bool TryGetFoundObjects(Scene scene, out FoundObjects found)
        {
            return Found.TryGetValue(scene.handle, out found) && (scene.isLoaded || !found.HasLoaded);
        }

        private static void TrackNewScenes()
        {
            bool added = false;
            while (TryGetUntrackedScene(out Scene scene))
            {
                Found.Add(scene.handle, new FoundObjects(scene));
                added = true;
            }

            if (added)
            {
                // The new scene may have the target of any unresolved reference, so all references have to look up
                // their target again.
                GuidLookup.InvalidateReferences();
            }
        }

        private static bool TryGetUntrackedScene(out Scene scene)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                // During Awake, the scene already has its objects but isn't marked as loaded yet. The root count is
                // only checked in Play Mode, because reading it is slow.
                scene = SceneManager.GetSceneAt(i);
                if (!Found.ContainsKey(scene.handle) && (Application.isPlaying ? scene.rootCount > 0 : scene.isLoaded))
                {
                    return true;
                }
            }

            scene = default;
            return false;
        }

        /// <param name="waitForScan">Whether to wait for the index if the background scan is still running.</param>
        private static void BuildTargetTables(bool waitForScan = true)
        {
            bool withIndex = waitForScan || GuidReferenceIndex.BackgroundScan == null;
            if (_targetsByGuid != null && (_hasIndex || !withIndex))
            {
                return;
            }

            IEnumerable<CachedTarget> targets = TargetsByLine.Values;
            if (withIndex)
            {
                targets = GuidReferenceIndex.Current.References.Concat(targets);
            }

            _hasIndex = withIndex;
            _targetsByGuid = new Dictionary<GUID, List<CachedTarget>>();
            _targetsByScene = new Dictionary<GUID, Dictionary<ulong, List<CachedTarget>>>();
            foreach (CachedTarget target in targets)
            {
                AddTargetToTables(target);
            }
        }

        /// <summary>Returns false if the tables already have the target.</summary>
        private static bool AddTargetToTables(CachedTarget target)
        {
            if (!_targetsByScene.TryGetValue(target.Scene, out Dictionary<ulong, List<CachedTarget>> byFileId))
            {
                byFileId = new Dictionary<ulong, List<CachedTarget>>();
                _targetsByScene.Add(target.Scene, byFileId);
            }

            return AddToTable(byFileId, target.FileId, target) && AddToTable(_targetsByGuid, target.Guid, target);
        }

        private static bool AddToTable<T>(Dictionary<T, List<CachedTarget>> table, T key, CachedTarget target)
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

        /// <summary>Stores which objects were found in an open scene.</summary>
        private sealed class FoundObjects
        {
            internal readonly Scene Scene;
            internal readonly GUID SceneGuid;

            /// <summary>
            ///     This is false while the scene is still loading, although its objects may already run their Awake.
            /// </summary>
            internal bool HasLoaded;

            /// <summary>The keys are fileIDs. The value is null if the scene has no object with that fileID.</summary>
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
