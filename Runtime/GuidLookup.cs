using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     Resolves GUIDs through the runtime index and the loaded scene registries.
    /// </summary>
    // Unity must not reset these fields when Play Mode starts, because the Editor callbacks are only set after a script
    // reload. Everything that belongs to the loaded scenes is cleared by Reset.
    [NoAutoStaticsCleanup]
    internal static class GuidLookup
    {
        /// <summary>
        ///     At runtime, the registries are in the order in which they were added, and in Edit Mode they are in the
        ///     order of the open scenes. If several registries list a GUID, the first one with a live object resolves
        ///     it.
        /// </summary>
        private static readonly List<GuidRegistry> RegistryList = new List<GuidRegistry>();

        /// <summary>
        ///     This index has the GUIDs that were registered from code. It also has the GUIDs of objects that were
        ///     moved to another scene and are still alive after their own scene was unloaded.
        /// </summary>
        private static readonly GuidIndex RuntimeIndex = new GuidIndex();

        /// <summary>
        ///     The indexes are searched in this order, which starts with the runtime index and continues with the index
        ///     of each registry.
        /// </summary>
        private static readonly List<GuidIndex> Indexes = new List<GuidIndex> { RuntimeIndex };

#if UNITY_EDITOR
        /// <summary>
        ///     Finds the live object for a GUID that isn't in any index, or returns null. The string is the target text
        ///     that the reference stores, or null if it isn't known.
        /// </summary>
        internal static Func<GUID, string, Object> EditorResolveReferencedGuid;

        /// <summary>Adds the GUIDs that references use for an object, even if no registry lists them.</summary>
        internal static Action<Object, List<GUID>> EditorCollectReferencedGuids;

        /// <summary>
        ///     Checks whether there is a scene that <see cref="EditorResolveReferencedGuid" /> hasn't searched yet.
        /// </summary>
        internal static Func<bool> EditorHasUntrackedScene;
#endif

        // This list is reused to avoid allocating a new one for every lookup.
        private static readonly List<GUID> ReferencedGuids = new List<GUID>();

        /// <summary>
        ///     Each callback is called once, when its GUID stops resolving to the object that it resolved to when the
        ///     callback was added.
        /// </summary>
        private static readonly Dictionary<GUID, UnregisterWatcher> UnregisteredCallbacks = new Dictionary<GUID, UnregisterWatcher>();

        /// <summary>This is raised after every change that can affect what a GUID resolves to.</summary>
        internal static event Action Changed;

        /// <summary>
        ///     The version increases with every change that can affect what a GUID resolves to, except when an object
        ///     is destroyed. It is never 0, so references can use 0 if they haven't looked up their target yet.
        /// </summary>
        internal static int Version { get; private set; } = 1;

        /// <summary>Gets the number of GUIDs that have callbacks, which is only used by tests.</summary>
        internal static int WatchedCount => UnregisteredCallbacks.Count;

        internal static IReadOnlyList<GuidRegistry> Registries => RegistryList;

        /// <summary>Gets the number of distinct GUIDs in the lookup, which is only used by tests.</summary>
        internal static int Count
        {
            get
            {
                var all = new HashSet<GUID>();
                foreach (GuidIndex index in Indexes)
                {
                    all.UnionWith(index.Guids);
                }

                return all.Count;
            }
        }

        /// <summary>
        ///     Clears the lookup before any scene loads, because static fields keep their values when domain reload is
        ///     disabled.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Reset()
        {
            RegistryList.Clear();
            RuntimeIndex.Clear();
            RebuildIndexList();
            UnregisteredCallbacks.Clear();
            Version++;

            SceneManager.sceneUnloaded -= RemoveDestroyedRuntimeTargets;
            SceneManager.sceneUnloaded += RemoveDestroyedRuntimeTargets;
        }

        /// <summary>Forgets all callbacks without calling them, which the Editor does when Play Mode stops.</summary>
        internal static void ClearUnregisteredCallbacks()
        {
            UnregisteredCallbacks.Clear();
        }

        internal static bool HasRegistry(GuidRegistry registry)
        {
            return RegistryList.Contains(registry);
        }

        /// <summary>Adds a registry to the lookup, or only rebuilds its index if it was already added.</summary>
        internal static void AddRegistry(GuidRegistry registry)
        {
            if (!RegistryList.Contains(registry))
            {
                RegistryList.Add(registry);

                // After a script reload, Unity enables the registries in any order. Sorting them makes sure that a GUID
                // that several scenes share still resolves to the same scene as before.
                if (!Application.isPlaying)
                {
                    RegistryList.Sort((a, b) => GetSceneOrder(a).CompareTo(GetSceneOrder(b)));
                }

                RebuildIndexList();
            }

            int invalid = registry.Index.RebuildFrom(registry.entries);
            if (Application.isPlaying)
            {
                WarnAboutSharedGuids(registry);
                WarnAboutInvalidEntries(registry, invalid);
            }

            NotifyTargetsChanged();
        }

        private static void RebuildIndexList()
        {
            Indexes.RemoveRange(1, Indexes.Count - 1);
            foreach (GuidRegistry registry in RegistryList)
            {
                Indexes.Add(registry.Index);
            }
        }

        private static int GetSceneOrder(GuidRegistry registry)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                if (SceneManager.GetSceneAt(i) == registry.gameObject.scene)
                {
                    return i;
                }
            }

            return int.MaxValue;
        }

        /// <summary>
        ///     Returns the registry's GUIDs that resolve to another object than the one that the registry lists,
        ///     together with the listed object.
        /// </summary>
        internal static List<(GUID Guid, Object Target)> GetGuidsResolvingElsewhere(GuidRegistry registry)
        {
            var duplicates = new List<(GUID, Object)>();
            foreach (KeyValuePair<GUID, Object> pair in registry.Index)
            {
                if (!ResolvesTo(pair.Key, pair.Value))
                {
                    duplicates.Add((pair.Key, pair.Value));
                }
            }

            return duplicates;
        }

        /// <summary>
        ///     Warns if a new registry has GUIDs that already belong to another loaded scene, for example because a
        ///     scene was loaded twice. GUIDs in the runtime index are ignored, because it is normal that the scene of a
        ///     DontDestroyOnLoad object is loaded again.
        /// </summary>
        internal static void WarnAboutSharedGuids(GuidRegistry registry)
        {
            int shared = 0;
            Object holder = null;
            foreach ((GUID guid, _) in GetGuidsResolvingElsewhere(registry))
            {
                if (!RuntimeIndex.TryGetTarget(guid, out Object kept) || !kept)
                {
                    shared++;
                    if (!holder)
                    {
                        TryResolve(guid, out holder);
                    }
                }
            }

            if (shared > 0)
            {
                string sceneName = registry.gameObject.scene.name;
                SceneObjects.TryGetScene(holder, out Scene holderScene);
                Debug.LogWarning(
                    $"[Cross Scene References] {shared} reference target(s) in scene '{sceneName}' are already registered by '{holderScene.name}'. " +
                    $"Did you load the scene twice? References to them resolve to the objects in '{holderScene.name}' while it's loaded.",
                    registry);
            }
        }

        internal static void RemoveRegistry(GuidRegistry registry)
        {
            int position = RegistryList.IndexOf(registry);
            if (position < 0)
            {
                return;
            }

            // Objects that were moved to another scene, for example with DontDestroyOnLoad, keep their GUIDs when their
            // original scene is unloaded. The scene's own objects keep them until they are destroyed as well, which can be
            // after the registry.
            if (Application.isPlaying)
            {
                Scene scene = registry.gameObject.scene;
                bool isUnloading = !scene.isLoaded;
                foreach (KeyValuePair<GUID, Object> pair in registry.Index)
                {
                    Object target = pair.Value;
                    if (SceneObjects.TryGetScene(target, out Scene targetScene) && (isUnloading || targetScene != scene) &&
                        ResolvesTo(pair.Key, target))
                    {
                        RuntimeIndex.AddOrReplace(pair.Key, target);
                    }
                }
            }

            RegistryList.RemoveAt(position);
            RebuildIndexList();
            registry.Index.Clear();
            NotifyTargetsChanged();
        }

        /// <summary>
        ///     Rebuilds the indexes of several registries in Edit Mode. The change is only announced after all of them
        ///     are rebuilt, so that a GUID that moves from one registry to another never seems to be unregistered.
        /// </summary>
        internal static void RefreshRegistries(IReadOnlyList<GuidRegistry> registries)
        {
            if (Application.isPlaying)
            {
                throw new InvalidOperationException("Scene registries are read-only while playing.");
            }

            foreach (GuidRegistry registry in registries)
            {
                if (RegistryList.Contains(registry))
                {
                    registry.Index.RebuildFrom(registry.entries);
                }
            }

            NotifyTargetsChanged();
        }

        internal static bool TryRegisterRuntimeGuid(GUID guid, Object target)
        {
            if (TryResolveRegistered(guid, out Object existing) && existing)
            {
                return existing == target;
            }

            RuntimeIndex.AddOrReplace(guid, target);
            InvalidateReferences();
            InvokeCallbacksIfUnregistered(guid);
            return true;
        }

        internal static GUID GenerateUnusedGuid()
        {
            GUID guid;
            do
            {
                guid = GUID.Generate();
            } while (guid == default || TryResolveRegistered(guid, out _));

            return guid;
        }

        internal static bool UnregisterRuntimeGuid(GUID guid)
        {
            if (!RuntimeIndex.Remove(guid))
            {
                return false;
            }

            InvalidateReferences();
            InvokeCallbacksIfUnregistered(guid);
            return true;
        }

        /// <summary>
        ///     Returns the object for a GUID, or null if there is none or if it isn't a <paramref name="type" />. If
        ///     there is one, <paramref name="onUnregistered" /> is called once when the GUID stops resolving to it.
        /// </summary>
        /// <param name="cachedTarget">
        ///     The target text that a reference stores, which helps the Editor to find the object.
        /// </param>
        internal static Object ResolveAs(GUID guid, Type type, Action onUnregistered = null, string cachedTarget = null)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            if (!TryResolve(guid, out Object target, cachedTarget))
            {
                return null;
            }

            Object result = SceneObjects.CastTarget(target, type);
            if (result is not null && onUnregistered != null)
            {
                AddUnregisteredCallback(guid, target, onUnregistered);
            }

            return result;
        }

        /// <summary>
        ///     Finds the object for a GUID, or a destroyed object if none of the listed ones is alive. In the Editor,
        ///     this also finds objects that are only known from references.
        /// </summary>
        internal static bool TryResolve(GUID guid, out Object target, string cachedTarget = null)
        {
            bool found = TryResolveRegistered(guid, out target);
#if UNITY_EDITOR
            // While playing, a destroyed object can't come back, so there is no need to search for it again.
            if (!target && !(found && Application.isPlaying) && EditorResolveReferencedGuid?.Invoke(guid, cachedTarget) is { } referenced)
            {
                target = referenced;
                return true;
            }
#endif
            return found;
        }

        /// <summary>
        ///     Checks whether the Editor has a scene that wasn't searched yet, so that an unresolved reference should
        ///     be looked up again.
        /// </summary>
        internal static bool HasUntrackedScene()
        {
#if UNITY_EDITOR
            return EditorHasUntrackedScene != null && EditorHasUntrackedScene();
#else
            return false;
#endif
        }

        /// <summary>
        ///     Resolves a GUID like <see cref="TryResolve" />, but ignores objects that are only known from references
        ///     in the Editor.
        /// </summary>
        internal static bool TryResolveRegistered(GUID guid, out Object target)
        {
            bool found = false;
            target = null;
            foreach (GuidIndex index in Indexes)
            {
                if (!index.TryGetTarget(guid, out Object listed))
                {
                    continue;
                }

                if (listed)
                {
                    target = listed;
                    return true;
                }

                // The listed object was destroyed, but another index may still have a live one.
                if (!found)
                {
                    found = true;
                    target = listed;
                }
            }

            return found;
        }

        /// <summary>
        ///     Checks whether <paramref name="guid" /> resolves to <paramref name="target" />. They are compared with
        ///     ==, because an object that was restored by an undo can have two C# instances.
        /// </summary>
        internal static bool ResolvesTo(GUID guid, Object target)
        {
            return TryResolveRegistered(guid, out Object resolved) && resolved == target;
        }

        /// <summary>Returns the GUIDs that resolve to <paramref name="obj" />, or null if there are none.</summary>
        internal static List<GUID> GetGuids(Object obj)
        {
            if (!SceneObjects.TryGetGuidTarget(obj, out Object target, out _))
            {
                return null;
            }

            EntityId id = target.GetEntityId();
            List<GUID> found = null;
            foreach (GuidIndex index in Indexes)
            {
                if (index.GetGuidsForEntity(id) is not { } listed)
                {
                    continue;
                }

                foreach (GUID guid in listed)
                {
                    if (ResolvesTo(guid, target) && !(found?.Contains(guid) ?? false))
                    {
                        (found ??= new List<GUID>(listed.Count)).Add(guid);
                    }
                }
            }

            return found == null && GetReferencedGuids(target) is { Count: > 0 } referenced ? new List<GUID>(referenced) : found;
        }

        /// <summary>
        ///     Returns the GUIDs that references use for <paramref name="target" />, which is always empty in a player.
        ///     The next call reuses the same list.
        /// </summary>
        private static List<GUID> GetReferencedGuids(Object target)
        {
            ReferencedGuids.Clear();
#if UNITY_EDITOR
            EditorCollectReferencedGuids?.Invoke(target, ReferencedGuids);
#endif
            return ReferencedGuids;
        }

        internal static bool HasRegisteredGuid(Object obj)
        {
            return TryGetRegisteredMainGuid(obj, out _);
        }

        /// <summary>
        ///     Finds the main GUID of an object, which is the one that new references use. If several GUIDs resolve to
        ///     the object, it is the lowest one when they are compared as text.
        /// </summary>
        internal static bool TryGetMainGuid(Object obj, out GUID main)
        {
            if (!TryGetRegisteredMainGuid(obj, out main) && SceneObjects.TryGetGuidTarget(obj, out Object target, out _))
            {
                foreach (GUID guid in GetReferencedGuids(target))
                {
                    KeepLowestGuid(ref main, guid);
                }
            }

            return main != default;
        }

        private static bool TryGetRegisteredMainGuid(Object obj, out GUID main)
        {
            main = default;
            if (!SceneObjects.TryGetGuidTarget(obj, out Object target, out _))
            {
                return false;
            }

            // This doesn't use GetGuids, because that allocates a list and games may look up many objects at once.
            EntityId id = target.GetEntityId();
            foreach (GuidIndex index in Indexes)
            {
                if (index.GetGuidsForEntity(id) is not { } listed)
                {
                    continue;
                }

                foreach (GUID guid in listed)
                {
                    if (ResolvesTo(guid, target))
                    {
                        KeepLowestGuid(ref main, guid);
                    }
                }
            }

            return main != default;
        }

        private static void KeepLowestGuid(ref GUID lowest, GUID guid)
        {
            // Converting a GUID to text allocates memory, but this is only needed for the few objects that have several
            // GUIDs.
            if (lowest == default || string.CompareOrdinal(guid.ToString(), lowest.ToString()) < 0)
            {
                lowest = guid;
            }
        }

        private static void AddUnregisteredCallback(GUID guid, Object target, Action callback)
        {
            // Destroying an object sends no event, so an older watcher may still be waiting for an object that is
            // already gone. Its callbacks have to be called before a new one is added.
            InvokeCallbacksIfUnregistered(guid);
            if (!UnregisteredCallbacks.TryGetValue(guid, out UnregisterWatcher watcher))
            {
                watcher = new UnregisterWatcher(target);
                UnregisteredCallbacks.Add(guid, watcher);
            }

            watcher.Callbacks.Add(callback);
        }

        internal static void RemoveUnregisteredCallback(GUID guid, Action callback)
        {
            if (UnregisteredCallbacks.TryGetValue(guid, out UnregisterWatcher watcher) && watcher.Callbacks.Remove(callback) &&
                watcher.Callbacks.Count == 0)
            {
                UnregisteredCallbacks.Remove(guid);
            }
        }

        /// <summary>
        ///     Removes the GUIDs of destroyed objects from the runtime index. This happens when a scene unloads,
        ///     because Unity sends no event when a single object is destroyed.
        /// </summary>
        private static void RemoveDestroyedRuntimeTargets(Scene unloaded)
        {
            if (RuntimeIndex.RemoveDestroyedTargets() > 0)
            {
                NotifyTargetsChanged();
            }
        }

        private static void WarnAboutInvalidEntries(GuidRegistry registry, int invalidCount)
        {
            if (invalidCount > 0)
            {
                Debug.LogWarning(
                    $"[Cross Scene References] Skipped {invalidCount} invalid entries in scene '{registry.gameObject.scene.name}'.",
                    registry);
            }
        }

        /// <summary>Makes every reference look up its target again when it is read the next time.</summary>
        internal static void InvalidateReferences()
        {
            Version++;
            Changed?.Invoke();
        }

        /// <summary>
        ///     Makes every reference look up its target again, and calls the callbacks of GUIDs that no longer resolve
        ///     to their object.
        /// </summary>
        internal static void NotifyTargetsChanged()
        {
            InvalidateReferences();
            if (UnregisteredCallbacks.Count == 0)
            {
                return;
            }

            // The keys are copied, because callbacks can add and remove watchers.
            foreach (GUID guid in new List<GUID>(UnregisteredCallbacks.Keys))
            {
                InvokeCallbacksIfUnregistered(guid);
            }
        }

        private static void InvokeCallbacksIfUnregistered(GUID guid)
        {
            // An earlier callback may have changed the lookup, so the GUID is resolved again here. In the Editor,
            // resolving can call this method for the same GUID, so the watcher may already be gone afterwards.
            if (UnregisteredCallbacks.TryGetValue(guid, out UnregisterWatcher watcher) &&
                !(TryResolve(guid, out Object resolved) && ReferenceEquals(resolved, watcher.Target)) &&
                UnregisteredCallbacks.Remove(guid))
            {
                InvokeSafely(watcher.Callbacks);
            }
        }

        private static void InvokeSafely(HashSet<Action> callbacks)
        {
            foreach (Action callback in callbacks)
            {
                try
                {
                    callback();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                }
            }
        }

        /// <summary>
        ///     Stores the object that a GUID resolved to when its first callback was added, and the callbacks to call
        ///     when it no longer does.
        /// </summary>
        private sealed class UnregisterWatcher
        {
            public readonly Object Target;
            public readonly HashSet<Action> Callbacks = new HashSet<Action>();

            public UnregisterWatcher(Object target)
            {
                Target = target;
            }
        }
    }
}
