using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;

// This is the fileID and the type hash, which CachedTarget.Key returns.
using TargetKey = System.ValueTuple<ulong, UnityEngine.Hash128>;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Finds objects that are referenced but not listed in a registry, and adds them to one in Play Mode or when
    ///     they change. Unity has no fast way to find an object by its fileID, so a scene is searched once for all of
    ///     its targets, and after that only the objects that Unity reports as changed are checked.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class ReferencedObjects
    {
        private const string SessionKey = "GuidReferencedObjects.";
        private const string UnsavedTargetsKey = SessionKey + "UnsavedTargets";

        // These tables have the targets from the index and from TargetsByLine. They are null until they are needed.
        private static Dictionary<GUID, List<CachedTarget>> _targetsByGuid;
        private static Dictionary<GUID, Dictionary<TargetKey, List<CachedTarget>>> _targetsByScene;

        // This is false if the tables were built while the index wasn't ready yet, so that they only have the targets
        // from TargetsByLine.
        private static bool _hasIndex;

        // These are the targets of references that were read or assigned, and whether the index has them too. The other
        // ones aren't saved yet, so they have to be kept when the index changes and during a script reload.
        private static readonly Dictionary<string, (CachedTarget Target, bool IsSaved)> TargetsByLine =
            new Dictionary<string, (CachedTarget, bool)>();

        // Each open scene has an entry. The key is the scene's handle, because using the Scene itself as the key
        // allocates memory.
        private static readonly Dictionary<SceneHandle, FoundObjects> Found = new Dictionary<SceneHandle, FoundObjects>();

        // These objects were found before the last script reload, in scenes that weren't used since then.
        private static readonly Dictionary<SceneHandle, int[]> FoundBeforeReload = new Dictionary<SceneHandle, int[]>();

        // The keys are the type hashes of all targets that aren't scripts. The values are the components to look for,
        // which is the Transform for a GameObject.
        private static ILookup<Hash128, Type> _builtInTypes;

        // Objects in DontDestroyOnLoad have no GlobalObjectId, and this internal Unity method is the only one that
        // still returns their fileID.
        private static readonly Func<Object, ulong> GetFileIdHint = (Func<Object, ulong>)Delegate.CreateDelegate(
            typeof(Func<Object, ulong>), typeof(Unsupported), "GetFileIDHint", false, false);

        // These GameObjects were moved while the background scan was still running, so it wasn't known yet whether they are
        // referenced. The GUID is the asset GUID of the scene that they were moved from.
        private static readonly List<(GameObject Object, GUID PreviousScene)> MovedDuringScan = new List<(GameObject, GUID)>();

        private static readonly EditorDeferred DeferredSearch = new EditorDeferred(SearchOpenScenes);

        private static bool _savedAs;

        static ReferencedObjects()
        {
            GuidLookup.EditorResolveReferencedGuid = ResolveReferencedGuid;
            GuidLookup.EditorCollectReferencedGuids = CollectReferencedGuids;
            GuidLookup.EditorHasUntrackedScene = () => CanSearch && TryGetUntrackedScene(out _);
            GuidReferenceBase.EditorDescribeTarget = GuidReferenceUtility.DescribeTarget;

            EditorSceneManager.sceneOpened += (scene, _) =>
            {
                OnOpenScenesChanged();

                // A script can move objects out of the scene before the next Editor update.
                SearchLoadedScene(scene);
            };
            EditorSceneManager.sceneClosed += _ => OnOpenScenesChanged();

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
            EditorSceneManager.sceneSaved += scene =>
            {
                if (_savedAs)
                {
                    _savedAs = false;
                    Found.Remove(scene.handle);
                    FoundBeforeReload.Remove(scene.handle);
                    GuidLookup.NotifyTargetsChanged();
                    SearchLoadedScene(scene);
                }
                else
                {
                    // Unity doesn't report when code restores an object without Undo, so if objects are missing, the
                    // whole scene is checked for them when it is saved.
                    UpdateFoundObjects(scene.GetRootGameObjects().Select(root => (root, true)));
                }
            };

            // This isn't done after Play Mode has started, because its scenes were already searched while they were
            // loading.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.EnteredEditMode)
                {
                    ClearFoundObjects();
                }
            };

            AssemblyReloadEvents.beforeAssemblyReload += () =>
            {
                SaveUnsavedTargets();
                SaveFoundObjects();
            };
            LoadUnsavedTargets();
            LoadFoundObjects();
            RequestSearch();
        }

        /// <summary>Gets how many times a scene was searched for new targets, which is only used by tests.</summary>
        internal static int SceneSearchCount { get; private set; }

        /// <summary>Scenes can't be searched while Play Mode is starting or ending, or during a player build.</summary>
        private static bool CanSearch =>
            Application.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer;

        private static void OnOpenScenesChanged()
        {
            if (!GuidRegistryUtility.IsEditing)
            {
                return;
            }

            // Merging two scenes closes one of them after its objects were moved to the other one.
            AddEntriesForChangedObjects();
            foreach (FoundObjects closed in Found.Values.Where(found => !found.Scene.isLoaded).ToArray())
            {
                Found.Remove(closed.Scene.handle);
            }

            // The Inspector may be showing a reference to an object in this scene, so it always has to be notified.
            GuidLookup.NotifyTargetsChanged();
            RequestSearch();
        }

        /// <summary>
        ///     Updates which objects are missing, after some of them may have been deleted or restored. This only
        ///     checks the given GameObjects and the objects that were found before, so it doesn't search a scene.
        /// </summary>
        /// <param name="changed">
        ///     The GameObjects that may contain a missing object, and whether their children may contain one too.
        /// </param>
        /// <param name="deleted">Each GUID of an object that was deleted since the last update is added to this list.</param>
        internal static void UpdateFoundObjects(IEnumerable<(GameObject Object, bool WithChildren)> changed = null,
            List<(GUID Guid, EntityId Target)> deleted = null)
        {
            if (!GuidRegistryUtility.IsEditing)
            {
                return;
            }

            bool notify = false;
            foreach (FoundObjects found in Found.Values)
            {
                KeyValuePair<TargetKey, Object>[] destroyed = found.Objects.Where(pair => !pair.Value).ToArray();
                foreach (KeyValuePair<TargetKey, Object> pair in destroyed)
                {
                    found.Objects.Remove(pair.Key);
                    found.Missing.Add(pair.Key, pair.Value.GetEntityId());
                    notify = true;
                }


                // An undo restores a deleted object with the same entity ID.
                foreach (KeyValuePair<TargetKey, EntityId> pair in found.Missing.ToArray())
                {
                    if (EditorUtility.EntityIdToObject(pair.Value) is { } restored && restored)
                    {
                        found.SetFound(pair.Key, restored);
                        notify = true;
                    }
                }

                if (changed != null && found.Missing.Count > 0)
                {
                    foreach (KeyValuePair<TargetKey, Object> pair in FindObjects(found.Scene, found.Missing.Keys.ToHashSet(),
                                 changed.Where(change => change.Object.scene == found.Scene)))
                    {
                        found.SetFound(pair.Key, pair.Value);
                        notify = true;
                    }
                }

                if (deleted != null && destroyed.Length > 0)
                {
                    BuildTargetTables(waitForScan: false);
                    foreach (KeyValuePair<TargetKey, Object> pair in destroyed)
                    {
                        if (found.Missing.ContainsKey(pair.Key) && TryGetTargets(found.SceneGuid, pair.Key, out List<CachedTarget> targets))
                        {
                            deleted.AddRange(targets.Select(target => (target.Guid, pair.Value.GetEntityId())));
                        }
                    }
                }
            }

            if (notify)
            {
                GuidLookup.NotifyTargetsChanged();
            }
        }

        /// <summary>
        ///     Forgets the targets that saved files have, because the references in one of them have changed. The
        ///     targets of unsaved references are kept, because nothing may read these references again before their
        ///     object is moved to another scene.
        /// </summary>
        internal static void ClearSavedTargets()
        {
            // In Edit Mode, BuildTargetTables does this, because an unsaved reference can still use one of the targets.
            if (!GuidRegistryUtility.IsEditing)
            {
                RemoveTargets(TargetsByLine.Where(pair => pair.Value.IsSaved));
            }

            _targetsByGuid = null;
            _targetsByScene = null;
            _hasIndex = false;
            GuidLookup.NotifyTargetsChanged();
            RequestSearch();
        }

        private static void RemoveTargets(IEnumerable<KeyValuePair<string, (CachedTarget Target, bool IsSaved)>> targets)
        {
            foreach (string line in targets.Select(pair => pair.Key).ToArray())
            {
                TargetsByLine.Remove(line);
            }
        }

        /// <summary>
        ///     Forgets the objects of the open scenes, for example because Play Mode has replaced them.
        /// </summary>
        internal static void ClearFoundObjects()
        {
            _savedAs = false;
            Found.Clear();
            FoundBeforeReload.Clear();
            ClearSavedTargets();
        }

        /// <summary>Forgets everything, which is only used by tests.</summary>
        internal static void ClearAll()
        {
            TargetsByLine.Clear();
            MovedDuringScan.Clear();
            ClearFoundObjects();
        }

        /// <summary>
        ///     Searches the open scenes on the next Editor update. <see cref="AddEntriesForChangedObjects" /> can only
        ///     follow objects that were found before they changed, because their old fileID can't be read afterwards.
        /// </summary>
        internal static void RequestSearch()
        {
            DeferredSearch.Request();
        }

        private static void SaveUnsavedTargets()
        {
            SessionState.SetString(UnsavedTargetsKey, string.Join('\n', TargetsByLine.Where(pair => !pair.Value.IsSaved).Select(pair => pair.Key)));
        }

        private static void LoadUnsavedTargets()
        {
            foreach (string line in SessionState.GetString(UnsavedTargetsKey, string.Empty).Split('\n'))
            {
                TryParseAndAddTarget(line, out _, out _);
            }
        }

        /// <summary>
        ///     Saves the found objects before a script reload, so that their scenes don't have to be searched again.
        /// </summary>
        private static void SaveFoundObjects()
        {
            if (!GuidRegistryUtility.IsEditing)
            {
                return;
            }

            foreach (FoundObjects found in Found.Values)
            {
                SavedObject[] objects = found.Objects.Where(pair => pair.Value)
                    .Select(pair => new SavedObject { Key = pair.Key, Id = pair.Value.GetEntityId() }).ToArray();
                SessionState.SetIntArray(SessionKey + found.Scene.handle, MemoryMarshal.Cast<SavedObject, int>(objects.AsSpan()).ToArray());
            }
        }

        private static void LoadFoundObjects()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                SceneHandle scene = SceneManager.GetSceneAt(i).handle;
                if (SessionState.GetIntArray(SessionKey + scene, null) is { } objects)
                {
                    FoundBeforeReload.Add(scene, objects);
                    SessionState.EraseIntArray(SessionKey + scene);
                }
            }
        }

        private static void SearchOpenScenes()
        {
            if (!GuidRegistryUtility.IsEditing)
            {
                return;
            }

            if (MovedDuringScan.Count > 0)
            {
                AddEntriesForChangedObjects();
            }

            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                SearchLoadedScene(SceneManager.GetSceneAt(i));
            }
        }

        internal static void RememberIfMovedDuringScan(EntityId moved, Scene previousScene)
        {
            if (GuidReferenceIndex.BackgroundScan != null && EditorUtility.EntityIdToObject(moved) is GameObject go)
            {
                MovedDuringScan.Add((go, AssetDatabase.GUIDFromAssetPath(previousScene.path)));
            }
        }

        /// <summary>
        ///     Waits for the background scan if objects were moved while it was running. This is needed before a scene is
        ///     saved, because the moved objects can get another fileID then.
        /// </summary>
        internal static void WaitForScanIfObjectsMoved()
        {
            if (MovedDuringScan.Count > 0)
            {
                _ = GuidReferenceIndex.Current;
            }
        }

        /// <summary>
        ///     Finds the referenced objects that were moved during the background scan, and forgets the moved GameObjects.
        /// </summary>
        private static IEnumerable<(GUID Guid, Object Target, Scene Scene)> TakeTargetsMovedDuringScan()
        {
            BuildTargetTables();
            var moved = new List<(GUID, Object, Scene)>();
            foreach ((GameObject go, GUID previousScene) in MovedDuringScan)
            {
                if (!go || !_targetsByScene.TryGetValue(previousScene, out Dictionary<TargetKey, List<CachedTarget>> targets))
                {
                    continue;
                }

                foreach (KeyValuePair<TargetKey, Object> pair in FindObjects(go.scene, targets.Keys.ToHashSet(), new[] { (go, true) }))
                {
                    moved.AddRange(targets[pair.Key].Select(target => (target.Guid, pair.Value, go.scene)));
                }
            }

            MovedDuringScan.Clear();
            return moved;
        }

        /// <summary>
        ///     Searches a scene before its objects can move or change. This does nothing if there is no index yet.
        /// </summary>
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

        /// <summary>
        ///     Adds registry entries for referenced objects that were moved to another scene, or that got another
        ///     fileID by becoming part of a prefab. References still have their old scene and fileID, so they need the
        ///     entry to find the object.
        /// </summary>
        internal static void AddEntriesForChangedObjects()
        {
            // The changed objects are collected first, because adding an entry can run callbacks that search a scene.
            var changed = new List<(GUID Guid, Object Target, Scene Scene)>();
            foreach (FoundObjects found in Found.Values)
            {
                foreach (KeyValuePair<TargetKey, Object> pair in found.Objects)
                {
                    (ulong fileId, _) = pair.Key;
                    if (!SceneObjects.TryGetScene(pair.Value, out Scene scene) || !scene.isLoaded ||
                        (scene == found.Scene ? GetFileId(pair.Value, false) == fileId : EditorSceneManager.IsPreviewScene(scene)))
                    {
                        continue;
                    }

                    BuildTargetTables(waitForScan: false);
                    if (TryGetTargets(found.SceneGuid, pair.Key, out List<CachedTarget> targets))
                    {
                        changed.AddRange(targets.Select(target => (target.Guid, pair.Value, scene)));
                    }
                }
            }

            if (MovedDuringScan.Count > 0 && GuidReferenceIndex.BackgroundScan == null)
            {
                changed.AddRange(TakeTargetsMovedDuringScan());
            }

            using GuidRegistryUtility.EditScope scope = GuidRegistryUtility.BeginEdit();
            foreach ((GUID guid, Object target, Scene scene) in changed)
            {
                // The object may already have its entry, and if two objects have the same GUID, only the first one keeps
                // it.
                if (!(GuidLookup.TryResolveRegistered(guid, out Object holder) && holder))
                {
                    GuidRegistryUtility.AddEntry(GuidRegistryUtility.GetOrCreateRegistry(scene), guid, target);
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
            if (isStored && FindObject(stored) is { } storedObject)
            {
                if (isNew)
                {
                    // An earlier lookup without this line may have found nothing, so other references have to look up
                    // their target again.
                    GuidLookup.NotifyTargetsChanged();
                }

                return storedObject;
            }

            // If the target was moved, another reference may know its new scene. Most targets that aren't found are in a
            // closed scene, so this only waits for the background scan if the reference stores no target.
            BuildTargetTables(waitForScan: !isStored);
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

        /// <summary>
        ///     Adds the target of a reference that was just assigned. Its object is already known, so the reference
        ///     resolves without a search, and the object can be followed when it changes.
        /// </summary>
        /// <param name="line">The target text that the reference stores.</param>
        internal static void AddAssignedTarget(string line, Object obj)
        {
            // In Play Mode, the object has to be found by a search instead, because that also adds it to the registry.
            if (!GuidRegistryUtility.IsEditing || !TryParseAndAddTarget(line, out CachedTarget target, out _) ||
                !SceneObjects.TryGetGuidTarget(obj, out Object guidTarget, out GameObject go))
            {
                return;
            }

            TrackNewScenes();
            if (TryGetFoundObjects(go.scene, out FoundObjects found))
            {
                found.SetFound(target.Key, guidTarget);
            }

            GuidLookup.NotifyTargetsChanged();
        }

        /// <summary>
        ///     Finds the targets that are in the scene and that no registry lists yet. The index doesn't need to have these
        ///     targets.
        /// </summary>
        internal static List<(GUID Guid, Object Target)> FindUnlistedTargets(Scene scene, CachedTarget[] targets)
        {
            var unlisted = new List<(GUID, Object)>();
            if (targets.Length == 0)
            {
                return unlisted;
            }

            // All targets are added first, so that the scene is only searched once.
            TrackNewScenes();
            BuildTargetTables(waitForScan: false);
            foreach (CachedTarget target in targets)
            {
                AddTargetToTables(target);
            }

            foreach (CachedTarget target in targets)
            {
                if (!(GuidLookup.TryResolveRegistered(target.Guid, out Object listed) && listed) && FindObject(target) is { } obj &&
                    SceneObjects.TryGetScene(obj, out Scene current) && current == scene)
                {
                    unlisted.Add((target.Guid, obj));
                }
            }

            return unlisted;
        }

        /// <summary>
        ///     Checks whether a reference uses the GUID. This waits for the index if it isn't complete yet.
        /// </summary>
        internal static bool IsReferenced(GUID guid)
        {
            BuildTargetTables();
            return _targetsByGuid.ContainsKey(guid);
        }

        /// <summary>
        ///     Returns the deleted objects that are the target of a known reference and can't be replaced by another
        ///     object with the same GUID. A reference that was changed but not saved yet still counts here.
        /// </summary>
        internal static (GUID Guid, EntityId Target)[] GetReferencedTargets(List<(GUID Guid, EntityId Target)> deleted)
        {
            if (deleted.Count == 0)
            {
                return Array.Empty<(GUID, EntityId)>();
            }

            BuildTargetTables(waitForScan: false);
            return deleted.Where(pair => _targetsByGuid.ContainsKey(pair.Guid) &&
                                         !(GuidLookup.TryResolveRegistered(pair.Guid, out Object other) && other)).ToArray();
        }

        /// <summary>Parses the line and adds its target to the tables, if they were already built.</summary>
        /// <param name="isNew">Whether this added a target that the complete tables didn't have.</param>
        private static bool TryParseAndAddTarget(string line, out CachedTarget target, out bool isNew)
        {
            isNew = false;
            target = default;
            if (string.IsNullOrEmpty(line))
            {
                return false;
            }

            if (TargetsByLine.TryGetValue(line, out (CachedTarget Target, bool) known))
            {
                target = known.Target;
                return true;
            }

            if (!CachedTarget.TryParseReferenceLine(line, out target))
            {
                return false;
            }

            isNew = _targetsByGuid != null && AddTargetToTables(target) && _hasIndex;
            TargetsByLine.Add(line, (target, _hasIndex && !isNew));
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
            TargetKey key = (GetFileId(obj, false), CachedTarget.GetTypeHash(obj));
            if (!TryGetTargets(found.SceneGuid, key, out List<CachedTarget> targets))
            {
                return;
            }

            foreach (CachedTarget target in targets)
            {
                // If two objects have the same GUID, only the first one keeps it.
                if (!(GuidLookup.TryResolveRegistered(target.Guid, out Object other) && other && other != obj))
                {
                    guids.Add(target.Guid);
                }
            }

            // In Play Mode, the object has to be found by a search instead, because that also adds it to the registry.
            if (!Application.isPlaying)
            {
                found.SetFound(key, obj);
            }
        }

        private static bool TryGetTargets(GUID scene, TargetKey key, out List<CachedTarget> targets)
        {
            targets = null;
            return _targetsByScene.TryGetValue(scene, out Dictionary<TargetKey, List<CachedTarget>> byKey) &&
                   byKey.TryGetValue(key, out targets);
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

                if (!found.HasSearched(target.Key))
                {
                    SearchScene(found);
                }

                if (found.Objects.TryGetValue(target.Key, out Object obj) && obj)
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
            if (!_targetsByScene.TryGetValue(known.SceneGuid, out Dictionary<TargetKey, List<CachedTarget>> targets))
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

            HashSet<TargetKey> missing = targets.Where(pair => !known.HasSearched(pair.Key) && !pair.Value.TrueForAll(IsListed))
                .Select(pair => pair.Key).ToHashSet();
            if (missing.Count == 0)
            {
                return;
            }

            SceneSearchCount++;
            Dictionary<TargetKey, Object> found = FindObjectsInScene(known.Scene, missing);
            foreach (KeyValuePair<TargetKey, Object> pair in found)
            {
                known.Objects.Add(pair.Key, pair.Value);
            }

            foreach (TargetKey key in missing)
            {
                known.Missing.Add(key, EntityId.None);
            }

            if (!isPlaying)
            {
                return;
            }

            // The result is copied to an array, because callbacks can change the tables.
            (CachedTarget, Object)[] added = found.SelectMany(pair => targets[pair.Key]
                .Where(target => !IsListed(target)).Select(target => (target, pair.Value))).ToArray();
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

        /// <summary>Goes through the whole scene to find the missing objects.</summary>
        /// <param name="missing">The objects to find. The ones that are found are removed from this set.</param>
        internal static Dictionary<TargetKey, Object> FindObjectsInScene(Scene scene, HashSet<TargetKey> missing)
        {
            return FindObjects(scene, missing, GetSearchRoots(scene).Select(root => (root, true)));
        }

        /// <summary>Finds the scene's missing objects, but only looks for them in the given GameObjects.</summary>
        private static Dictionary<TargetKey, Object> FindObjects(Scene scene, HashSet<TargetKey> missing,
            IEnumerable<(GameObject Object, bool WithChildren)> places)
        {
            var found = new Dictionary<TargetKey, Object>();
            HashSet<Hash128> types = missing.Select(((ulong FileId, Hash128 Type) key) => key.Type).ToHashSet();
            Type[] componentTypes = GetComponentTypes(types);
            foreach ((GameObject go, bool withChildren) in places)
            {
                bool moved = go.scene != scene;
                foreach (Type componentType in componentTypes)
                {
                    foreach (Component component in withChildren ? go.GetComponentsInChildren(componentType, true) : go.GetComponents(componentType))
                    {
                        // A component with a missing script is null.
                        if (component is null)
                        {
                            continue;
                        }

                        Object obj = component is Transform ? component.gameObject : component;
                        Hash128 type = CachedTarget.GetTypeHash(obj);
                        if (!types.Contains(type))
                        {
                            continue;
                        }

                        // A moved object that already has a GUID comes from another copy of the scene.
                        TargetKey key = (GetFileId(obj, moved), type);
                        if (missing.Contains(key) && !(moved && GuidLookup.HasRegisteredGuid(obj)))
                        {
                            found.Add(key, obj);
                            missing.Remove(key);
                        }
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
        ///     Returns which components to get from Unity to find targets of these types. Getting all components of a
        ///     large scene would take much longer, because Unity has to create a C# object for each one.
        /// </summary>
        private static Type[] GetComponentTypes(IEnumerable<Hash128> targetTypes)
        {
            _builtInTypes ??= TypeCache.GetTypesDerivedFrom<Component>().Append(typeof(Component)).Append(typeof(GameObject))
                .Where(type => !typeof(MonoBehaviour).IsAssignableFrom(type))
                .ToLookup(type => Hash128.Compute(type.FullName), type => type == typeof(GameObject) ? typeof(Transform) : type);
            return targetTypes.SelectMany(type => _builtInTypes[type].DefaultIfEmpty(typeof(MonoBehaviour))).Distinct().ToArray();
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
                var found = new FoundObjects(scene);
                Found.Add(scene.handle, found);
                if (FoundBeforeReload.Remove(scene.handle, out int[] saved))
                {
                    AddObjectsFoundBeforeReload(found, saved);
                }

                added = true;
            }

            if (added)
            {
                // The new scene may have the target of any unresolved reference, so all references have to look up
                // their target again.
                GuidLookup.InvalidateReferences();
            }
        }

        /// <summary>
        ///     Adds the objects that still exist. Objects that were deleted or missing are searched for again, because
        ///     Unity may not have reported a change that happened right before the reload.
        /// </summary>
        private static void AddObjectsFoundBeforeReload(FoundObjects found, int[] saved)
        {
            foreach (SavedObject savedObject in MemoryMarshal.Cast<int, SavedObject>(saved.AsSpan()))
            {
                if (EditorUtility.EntityIdToObject(savedObject.Id) is { } obj && obj)
                {
                    found.Objects.Add(savedObject.Key, obj);
                }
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

            IEnumerable<CachedTarget> saved = withIndex ? GuidReferenceIndex.Current.References : Enumerable.Empty<CachedTarget>();
            _hasIndex = withIndex;
            _targetsByGuid = new Dictionary<GUID, List<CachedTarget>>();
            _targetsByScene = new Dictionary<GUID, Dictionary<TargetKey, List<CachedTarget>>>();
            foreach (CachedTarget target in saved)
            {
                AddTargetToTables(target);
            }

            if (withIndex && GuidRegistryUtility.IsEditing)
            {
                RemoveUnusedTargets();
            }

            foreach ((string line, (CachedTarget target, bool wasSaved)) in TargetsByLine.ToArray())
            {
                bool isNew = AddTargetToTables(target);
                TargetsByLine[line] = (target, withIndex ? !isNew : wasSaved);
            }
        }

        /// <summary>
        ///     Forgets the targets that saved files no longer have, unless a reference that isn't saved yet uses them.
        /// </summary>
        private static void RemoveUnusedTargets()
        {
            KeyValuePair<string, (CachedTarget Target, bool IsSaved)>[] dropped = TargetsByLine.Where(pair => pair.Value.IsSaved &&
                !(_targetsByGuid.TryGetValue(pair.Value.Target.Guid, out List<CachedTarget> saved) && saved.Contains(pair.Value.Target))).ToArray();
            if (dropped.Length > 0)
            {
                HashSet<GUID> used = GuidReferenceUtility.FindUsedGuids(dropped.Select(pair => pair.Value.Target.Guid).ToHashSet());
                RemoveTargets(dropped.Where(pair => !used.Contains(pair.Value.Target.Guid)));
            }
        }

        /// <summary>Returns false if the tables already have the target.</summary>
        private static bool AddTargetToTables(CachedTarget target)
        {
            if (!_targetsByScene.TryGetValue(target.Scene, out Dictionary<TargetKey, List<CachedTarget>> byKey))
            {
                byKey = new Dictionary<TargetKey, List<CachedTarget>>();
                _targetsByScene.Add(target.Scene, byKey);
            }

            return AddToTable(byKey, target.Key, target) && AddToTable(_targetsByGuid, target.Guid, target);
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

        /// <summary>Stores a found object as numbers, which stay valid during a script reload.</summary>
        private struct SavedObject
        {
            internal TargetKey Key;
            internal EntityId Id;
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

            internal readonly Dictionary<TargetKey, Object> Objects = new Dictionary<TargetKey, Object>();

            /// <summary>
            ///     These objects aren't in the scene. The value is the object's old entity ID if it was deleted after it
            ///     had been found.
            /// </summary>
            internal readonly Dictionary<TargetKey, EntityId> Missing = new Dictionary<TargetKey, EntityId>();

            internal FoundObjects(Scene scene)
            {
                Scene = scene;
                SceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
                HasLoaded = scene.isLoaded;
            }

            internal bool HasSearched(TargetKey key)
            {
                return Objects.ContainsKey(key) || Missing.ContainsKey(key);
            }

            internal void SetFound(TargetKey key, Object obj)
            {
                Objects[key] = obj;
                Missing.Remove(key);
            }
        }
    }
}
