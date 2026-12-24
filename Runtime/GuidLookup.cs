using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     Resolves GUIDs through the runtime index and the loaded scene registries.
    /// </summary>
    internal static class GuidLookup
    {
        /// <summary>The loaded scene registries: at runtime in the order they were added, in Edit Mode in scene order.</summary>
        private static readonly List<GuidRegistry> RegistryList = new List<GuidRegistry>();

        /// <summary>
        ///     At runtime, the GUIDs registered from code, and the targets that were alive in another scene when their
        ///     own scene's registry went.
        /// </summary>
        private static readonly GuidIndex RuntimeIndex = new GuidIndex();

        /// <summary>The indexes in the order they resolve: the runtime index, then each registry's.</summary>
        private static readonly List<GuidIndex> Indexes = new List<GuidIndex> { RuntimeIndex };

#if UNITY_EDITOR
        /// <summary>
        ///     The live object for a GUID that no index resolves, or null. The text is the reference's stored target, or
        ///     null.
        /// </summary>
        internal static Func<GUID, string, Object> EditorResolve;

        /// <summary>Adds the GUIDs that references give a GUID target.</summary>
        internal static Action<Object, List<GUID>> EditorGetGuids;

        /// <summary>Whether a scene has objects that <see cref="EditorResolve" /> hasn't seen yet.</summary>
        internal static Func<bool> EditorHasNewScene;
#endif

        // Reused by GetReferencedGuids.
        private static readonly List<GUID> ReferencedGuids = new List<GUID>();

        /// <summary>The callbacks waiting for a GUID to stop resolving to its target. Each fires once.</summary>
        private static readonly Dictionary<GUID, UnregisterWatcher> UnregisteredCallbacks = new Dictionary<GUID, UnregisterWatcher>();

        /// <summary>Raised after anything that can change what a GUID resolves to.</summary>
        internal static event Action Changed;

        /// <summary>Increases with every change to what a GUID may resolve to, except a destroy. Never 0.</summary>
        internal static int Version { get; private set; } = 1;

        /// <summary>The number of GUIDs with <c>onUnregistered</c> callbacks, for tests.</summary>
        internal static int WatchedCount => UnregisteredCallbacks.Count;

        /// <summary>The loaded scene registries. The first one that lists a GUID for a live object resolves it.</summary>
        internal static IReadOnlyList<GuidRegistry> Registries => RegistryList;

        /// <summary>
        ///     The number of distinct GUIDs in the lookup, for tests and diagnostics.
        /// </summary>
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
        ///     Clears the lookup before any scene loads.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Reset()
        {
            RegistryList.Clear();
            RuntimeIndex.Clear();
            UpdateIndexes();
            UnregisteredCallbacks.Clear();
            Version++;

            SceneManager.sceneUnloaded -= RemoveDestroyedRuntimeTargets;
            SceneManager.sceneUnloaded += RemoveDestroyedRuntimeTargets;
        }

        /// <summary>
        ///     Adds a scene registry, or refreshes one already added.
        /// </summary>
        internal static void AddRegistry(GuidRegistry registry)
        {
            if (!RegistryList.Contains(registry))
            {
                RegistryList.Add(registry);

                // Unity enables them in any order after a script reload, which must not change which scene wins a shared GUID.
                if (!Application.isPlaying)
                {
                    RegistryList.Sort((a, b) => GetSceneIndex(a).CompareTo(GetSceneIndex(b)));
                }

                UpdateIndexes();
            }

            int invalid = registry.Index.Build(registry.entries);
            if (Application.isPlaying)
            {
                WarnShared(registry);
                WarnInvalid(registry, invalid);
            }

            NotifyChanged();
        }

        private static void UpdateIndexes()
        {
            Indexes.RemoveRange(1, Indexes.Count - 1);
            foreach (GuidRegistry registry in RegistryList)
            {
                Indexes.Add(registry.Index);
            }
        }

        private static int GetSceneIndex(GuidRegistry registry)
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
        ///     The registry's GUIDs that resolve to another object, with the objects the registry lists for them.
        /// </summary>
        internal static List<(GUID Guid, Object Target)> GetDuplicates(GuidRegistry registry)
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
        ///     Warns about the GUIDs a new registry shares with a loaded scene, as when a scene is loaded twice. None for
        ///     the runtime index: a survivor's scene loading again is the usual DontDestroyOnLoad pattern.
        /// </summary>
        internal static void WarnShared(GuidRegistry registry)
        {
            int shared = 0;
            Object holder = null;
            foreach ((GUID guid, _) in GetDuplicates(registry))
            {
                if (!RuntimeIndex.TryResolve(guid, out Object kept) || !kept)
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
                    $"[GuidRegistry] {shared} GUID(s) in scene '{sceneName}' are already registered by '{holderScene.name}'. " +
                    $"Did you load the scene twice? References to them resolve to the objects in '{holderScene.name}' while it's loaded.",
                    registry);
            }
        }

        /// <summary>
        ///     Removes a scene registry.
        /// </summary>
        internal static void RemoveRegistry(GuidRegistry registry)
        {
            int position = RegistryList.IndexOf(registry);
            if (position < 0)
            {
                return;
            }

            // At runtime, targets in the registry that are alive in another scene keep their GUIDs.
            if (Application.isPlaying)
            {
                Scene scene = registry.gameObject.scene;
                foreach (KeyValuePair<GUID, Object> pair in registry.Index)
                {
                    Object target = pair.Value;
                    if (SceneObjects.TryGetScene(target, out Scene targetScene) && targetScene != scene &&
                        ResolvesTo(pair.Key, target))
                    {
                        RuntimeIndex.Set(pair.Key, target);
                    }
                }
            }

            RegistryList.RemoveAt(position);
            UpdateIndexes();
            registry.Index.Clear();
            NotifyChanged();
        }

        /// <summary>
        ///     Rebuilds several added registries' indexes, then notifies once, so a GUID moving between them never stops
        ///     resolving. Edit Mode only.
        /// </summary>
        internal static void Refresh(IReadOnlyList<GuidRegistry> registries)
        {
            if (Application.isPlaying)
            {
                throw new InvalidOperationException("Scene registries are read-only while playing.");
            }

            foreach (GuidRegistry registry in registries)
            {
                if (RegistryList.Contains(registry))
                {
                    registry.Index.Build(registry.entries);
                }
            }

            NotifyChanged();
        }

        /// <summary>
        ///     Registers a <paramref name="target" /> for <paramref name="guid" /> in the runtime index.
        /// </summary>
        /// <returns>False if <paramref name="guid" /> already resolves to a different live object.</returns>
        internal static bool TryRegister(GUID guid, Object target)
        {
            if (TryFind(guid, out Object existing) && existing)
            {
                return existing == target;
            }

            RuntimeIndex.Set(guid, target);
            RaiseChanged();
            Notify(guid);
            return true;
        }

        /// <summary>
        ///     A new random GUID that resolves to nothing.
        /// </summary>
        internal static GUID NewGuid()
        {
            GUID guid;
            do
            {
                guid = GUID.Generate();
            } while (guid == default || TryFind(guid, out _));

            return guid;
        }

        /// <summary>
        ///     Removes <paramref name="guid" /> from the runtime index.
        /// </summary>
        internal static bool Unregister(GUID guid)
        {
            if (!RuntimeIndex.Remove(guid))
            {
                return false;
            }

            RaiseChanged();
            Notify(guid);
            return true;
        }

        /// <summary>
        ///     The object for a GUID if it is a <paramref name="type" />, otherwise null. If there is one,
        ///     <paramref name="onUnregistered" /> is called once the GUID stops resolving to it.
        /// </summary>
        /// <param name="cachedTarget">The target that a reference stores, which helps the Editor find it.</param>
        internal static Object Resolve(GUID guid, Type type, Action onUnregistered = null, string cachedTarget = null)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            if (!TryResolve(guid, out Object target, cachedTarget))
            {
                return null;
            }

            Object result = SceneObjects.As(target, type);
            if (result is not null && onUnregistered != null)
            {
                AddUnregisteredCallback(guid, target, onUnregistered);
            }

            return result;
        }

        /// <summary>
        ///     Finds the first object listed for a GUID, or else a destroyed one.
        /// </summary>
        internal static bool TryResolve(GUID guid, out Object target, string cachedTarget = null)
        {
            bool found = TryFind(guid, out target);
#if UNITY_EDITOR
            // While playing, a destroyed target can't come back.
            if (!target && !(found && Application.isPlaying) && EditorResolve?.Invoke(guid, cachedTarget) is { } referenced)
            {
                target = referenced;
                return true;
            }
#endif
            return found;
        }

        /// <summary>Whether an unresolved reference is worth another try, because the Editor has a new scene.</summary>
        internal static bool HasNewScene()
        {
#if UNITY_EDITOR
            return EditorHasNewScene != null && EditorHasNewScene();
#else
            return false;
#endif
        }

        /// <summary>Like <see cref="TryResolve" />, without the targets that only references know in the Editor.</summary>
        internal static bool TryFind(GUID guid, out Object target)
        {
            bool found = false;
            target = null;
            foreach (GuidIndex index in Indexes)
            {
                if (!index.TryResolve(guid, out Object listed))
                {
                    continue;
                }

                if (listed)
                {
                    target = listed;
                    return true;
                }

                // Found a destroyed target.
                if (!found)
                {
                    found = true;
                    target = listed;
                }
            }

            return found;
        }

        /// <summary>
        ///     Whether <paramref name="guid" /> resolves to <paramref name="target" />. Compared with ==, because an
        ///     object that Undo restored can have two C# instances.
        /// </summary>
        internal static bool ResolvesTo(GUID guid, Object target)
        {
            return TryFind(guid, out Object resolved) && resolved == target;
        }

        /// <summary>
        ///     The GUIDs that resolve to <paramref name="obj" />, or null. A Transform stands for its GameObject.
        /// </summary>
        internal static List<GUID> GetGuids(Object obj)
        {
            if (!SceneObjects.GetGuidTarget(obj, out Object target, out _))
            {
                return null;
            }

            EntityId id = target.GetEntityId();
            List<GUID> found = null;
            foreach (GuidIndex index in Indexes)
            {
                if (index.GetGuids(id) is not { } listed)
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
        ///     The GUIDs that only references give <paramref name="target" />, in a list that the next call reuses. Always
        ///     empty in a player.
        /// </summary>
        private static List<GUID> GetReferencedGuids(Object target)
        {
            ReferencedGuids.Clear();
#if UNITY_EDITOR
            EditorGetGuids?.Invoke(target, ReferencedGuids);
#endif
            return ReferencedGuids;
        }

        /// <summary>
        ///     Whether any index has a GUID that resolves to <paramref name="obj" />.
        /// </summary>
        internal static bool HasGuid(Object obj)
        {
            return TryFindMainGuid(obj, out _);
        }

        /// <summary>
        ///     The main GUID of <paramref name="obj" />, the one new references use: the lowest that resolves to it,
        ///     compared as hex text.
        /// </summary>
        internal static bool TryGetMainGuid(Object obj, out GUID main)
        {
            if (!TryFindMainGuid(obj, out main) && SceneObjects.GetGuidTarget(obj, out Object target, out _))
            {
                foreach (GUID guid in GetReferencedGuids(target))
                {
                    KeepLowest(ref main, guid);
                }
            }

            return main != default;
        }

        private static bool TryFindMainGuid(Object obj, out GUID main)
        {
            main = default;
            if (!SceneObjects.GetGuidTarget(obj, out Object target, out _))
            {
                return false;
            }

            // Without allocating, since code may ask for many objects at once.
            EntityId id = target.GetEntityId();
            foreach (GuidIndex index in Indexes)
            {
                if (index.GetGuids(id) is not { } listed)
                {
                    continue;
                }

                foreach (GUID guid in listed)
                {
                    if (ResolvesTo(guid, target))
                    {
                        KeepLowest(ref main, guid);
                    }
                }
            }

            return main != default;
        }

        private static void KeepLowest(ref GUID lowest, GUID guid)
        {
            // Compared as text only when the object has several GUIDs, which is rare.
            if (lowest == default || string.CompareOrdinal(guid.ToString(), lowest.ToString()) < 0)
            {
                lowest = guid;
            }
        }

        /// <summary>
        ///     Calls <paramref name="callback" /> once <paramref name="guid" /> stops resolving to <paramref name="target" />.
        /// </summary>
        private static void AddUnregisteredCallback(GUID guid, Object target, Action callback)
        {
            // An older watcher can hold a target that was destroyed since, which sends no event.
            Notify(guid);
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
        ///     Forgets the runtime index's targets that were destroyed since, as a scene unloads.
        /// </summary>
        private static void RemoveDestroyedRuntimeTargets(Scene unloaded)
        {
            if (RuntimeIndex.RemoveDestroyed() > 0)
            {
                NotifyChanged();
            }
        }

        /// <summary>
        ///     Warns if the registry has entries with no valid GUID.
        /// </summary>
        private static void WarnInvalid(GuidRegistry registry, int invalid)
        {
            if (invalid > 0)
            {
                Debug.LogWarning(
                    $"[GuidRegistry] {invalid} entries in scene '{registry.gameObject.scene.name}' hold no valid GUID and were skipped.",
                    registry);
            }
        }

        /// <summary>Makes every reference look again.</summary>
        internal static void RaiseChanged()
        {
            Version++;
            Changed?.Invoke();
        }

        /// <summary>
        ///     Triggers the callbacks of every watched GUID that no longer resolves to its object.
        /// </summary>
        internal static void NotifyChanged()
        {
            RaiseChanged();
            if (UnregisteredCallbacks.Count == 0)
            {
                return;
            }

            // A copy of the keys, because callbacks can add and remove watchers.
            foreach (GUID guid in new List<GUID>(UnregisteredCallbacks.Keys))
            {
                Notify(guid);
            }
        }

        private static void Notify(GUID guid)
        {
            // Checked here, since an earlier callback can change the lookup. In the Editor, resolving can notify too.
            if (UnregisteredCallbacks.TryGetValue(guid, out UnregisterWatcher watcher) &&
                !(TryResolve(guid, out Object resolved) && ReferenceEquals(resolved, watcher.Target)) &&
                UnregisteredCallbacks.Remove(guid))
            {
                Invoke(watcher.Callbacks);
            }
        }

        private static void Invoke(HashSet<Action> callbacks)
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
        ///     The object a GUID resolved to when its first callback was added, and the callbacks to trigger once it
        ///     no longer does.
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
