using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     Resolves GUIDs through the transient index and the loaded scene registries.
    /// </summary>
    internal static class GuidLookup
    {
        /// <summary>List of currently loaded scene registries, in the order they were added.</summary>
        private static readonly List<GuidRegistry> RegistryList = new List<GuidRegistry>();

        /// <summary>
        ///     Runtime-only GUIDs (code registrations, remapped duplicates and survivors of unloaded scenes).
        /// </summary>
        private static readonly GuidIndex TransientIndex = new GuidIndex();

        /// <summary>The callbacks waiting for a GUID to stop resolving to its target. Each fires once.</summary>
        private static readonly Dictionary<GUID, UnregisterWatcher> UnregisteredCallbacks = new Dictionary<GUID, UnregisterWatcher>();

        /// <summary>Raised after anything that can change what a GUID resolves to.</summary>
        internal static event Action Changed;

        /// <summary>Read-only list of currently loaded scene registries, in the order they were added.</summary>
        internal static IReadOnlyList<GuidRegistry> Registries => RegistryList;

        /// <summary>
        ///     The number of distinct GUIDs in the lookup, for tests and diagnostics.
        /// </summary>
        internal static int Count
        {
            get
            {
                var all = new HashSet<GUID>(TransientIndex.Guids);
                foreach (GuidRegistry registry in RegistryList)
                {
                    all.UnionWith(registry.Index.Guids);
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
            TransientIndex.Clear();
            UnregisteredCallbacks.Clear();

            SceneManager.sceneUnloaded -= CleanupTransients;
            SceneManager.sceneUnloaded += CleanupTransients;
        }

        /// <summary>
        ///     Adds a scene registry, or refreshes one already added.
        /// </summary>
        internal static void AddRegistry(GuidRegistry registry)
        {
            bool added = !RegistryList.Contains(registry);
            if (added)
            {
                RegistryList.Add(registry);
            }

            int invalid = BuildIndex(registry, out int heldByScenes, out Object holder);
            if (added)
            {
                Warn(registry, invalid, heldByScenes, holder);
            }

            NotifyChanged();
        }

        /// <summary>
        ///     Builds the registry's index. At runtime, a duplicate GUID that already resolves to an object is
        ///     remapped to a new GUID in the transient index. <paramref name="heldByScenes" /> and
        ///     <paramref name="holder" /> cover only those another scene holds, the ones worth a warning.
        /// </summary>
        /// <returns>The number of entries that have no valid GUID.</returns>
        private static int BuildIndex(GuidRegistry registry, out int heldByScenes, out Object holder)
        {
            int invalid = registry.Index.Build(registry.entries);
            heldByScenes = 0;
            holder = null;
            if (!Application.isPlaying)
            {
                return invalid;
            }

            List<(GUID Guid, Object Target)> duplicates = null;
            foreach (KeyValuePair<GUID, Object> pair in registry.Index)
            {
                Object target = pair.Value;
                // A duplicate registry is added onto the end of the registry list, so TryResolve will always check
                // every other registry for a pre-existing guid first.
                if (TryResolve(pair.Key, out Object resolved) && !ReferenceEquals(resolved, target))
                {
                    if (!TransientIndex.TryResolve(pair.Key, out Object inTransient) || !inTransient)
                    {
                        heldByScenes++;
                        holder ??= resolved;
                    }

                    (duplicates ??= new List<(GUID, Object)>()).Add((pair.Key, target));
                }
            }

            if (duplicates == null)
            {
                return invalid;
            }

            foreach ((GUID oldGuid, Object target) in duplicates)
            {
                registry.Index.Remove(oldGuid);

                // A rebuilt index gives the object the GUID it was given the first time.
                if (!registry.Remapped.TryGetValue(oldGuid, out GUID guid))
                {
                    guid = NewGuid();
                    registry.Remapped.Add(oldGuid, guid);
                }

                TransientIndex.Set(guid, target);
            }

            return invalid;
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

            // At runtime, targets in the registry that are alive in another scene will keep their GUIDs.
            if (Application.isPlaying)
            {
                Scene scene = registry.gameObject.scene;
                foreach (KeyValuePair<GUID, Object> pair in registry.Index)
                {
                    Object target = pair.Value;
                    if (SceneObjects.TryGetScene(target, out Scene targetScene) && targetScene != scene &&
                        ResolvesTo(pair.Key, target))
                    {
                        TransientIndex.Set(pair.Key, target);
                    }
                }
            }

            // Remapped GUIDs stay in the transient index until their targets are destroyed.
            RegistryList.RemoveAt(position);
            registry.Index.Clear();
            registry.Remapped.Clear();
            NotifyChanged();
        }

        /// <summary>
        ///     Rebuilds an added registry's index after its entries change.
        /// </summary>
        internal static void Refresh(GuidRegistry registry)
        {
            Refresh(new[] { registry });
        }

        /// <summary>
        ///     Rebuilds several added registries' indexes, then notifies once, so a GUID moving between them never stops
        ///     resolving.
        /// </summary>
        internal static void Refresh(IReadOnlyList<GuidRegistry> registries)
        {
            foreach (GuidRegistry registry in registries)
            {
                if (RegistryList.Contains(registry))
                {
                    BuildIndex(registry, out _, out _);
                }
            }

            NotifyChanged();
        }

        /// <summary>
        ///     Registers a <paramref name="target" /> for <paramref name="guid" /> in the transient index.
        /// </summary>
        /// <returns>False if <paramref name="guid" /> already resolves to a different object.</returns>
        internal static bool TryRegister(GUID guid, Object target)
        {
            if (TryResolve(guid, out Object existing) && existing)
            {
                return ReferenceEquals(existing, target);
            }

            TransientIndex.Set(guid, target);
            FlushStaleWatcher(guid, target);
            Changed?.Invoke();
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
            } while (guid == default || TryResolve(guid, out _));

            return guid;
        }

        /// <summary>
        ///     Removes <paramref name="guid" /> from the transient index.
        /// </summary>
        internal static bool Unregister(GUID guid)
        {
            if (!TransientIndex.Remove(guid))
            {
                return false;
            }

            Changed?.Invoke();
            Notify(guid);
            return true;
        }

        /// <summary>
        ///     Finds the first object listed for a GUID, or else a destroyed one.
        /// </summary>
        internal static bool TryResolve(GUID guid, out Object target)
        {
            bool found = TransientIndex.TryResolve(guid, out target);
            if (found && target)
            {
                return true;
            }

            foreach (GuidRegistry registry in RegistryList)
            {
                if (!registry.Index.TryResolve(guid, out Object listed))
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
            return TryResolve(guid, out Object resolved) && resolved == target;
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

            // The transient index is checked first, so its GUIDs for a target resolve to it.
            EntityId id = target.GetEntityId();
            List<GUID> found = TransientIndex.GetGuids(id) is { } transient ? new List<GUID>(transient) : null;
            foreach (GuidRegistry registry in RegistryList)
            {
                if (registry.Index.GetGuids(id) is not { } listed)
                {
                    continue;
                }

                foreach (GUID guid in listed)
                {
                    if (ResolvesTo(guid, target))
                    {
                        (found ??= new List<GUID>(listed.Count)).Add(guid);
                    }
                }
            }

            return found;
        }

        /// <summary>
        ///     Whether any GUID resolves to <paramref name="obj" />, without allocating.
        /// </summary>
        internal static bool HasGuid(Object obj)
        {
            if (!SceneObjects.GetGuidTarget(obj, out Object target, out _))
            {
                return false;
            }

            EntityId id = target.GetEntityId();
            if (TransientIndex.GetGuids(id) != null)
            {
                return true;
            }

            foreach (GuidRegistry registry in RegistryList)
            {
                if (registry.Index.GetGuids(id) is not { } listed)
                {
                    continue;
                }

                foreach (GUID guid in listed)
                {
                    if (ResolvesTo(guid, target))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        ///     The main GUID of <paramref name="obj" />, the one new references use: the lowest that resolves to it,
        ///     compared as hex text.
        /// </summary>
        internal static bool TryGetMainGuid(Object obj, out GUID main)
        {
            main = default;
            if (GetGuids(obj) is not { } guids)
            {
                return false;
            }

            main = guids[0];
            for (int i = 1; i < guids.Count; i++)
            {
                if (string.CompareOrdinal(guids[i].ToString(), main.ToString()) < 0)
                {
                    main = guids[i];
                }
            }

            return true;
        }

        /// <summary>
        ///     Every object a GUID resolves to, once per GUID, in the order their registries were added.
        /// </summary>
        internal static IEnumerable<Object> GetTargets()
        {
            foreach (GuidRegistry registry in RegistryList)
            {
                foreach (KeyValuePair<GUID, Object> pair in registry.Index)
                {
                    if (pair.Value && ResolvesTo(pair.Key, pair.Value))
                    {
                        yield return pair.Value;
                    }
                }
            }

            foreach (KeyValuePair<GUID, Object> pair in TransientIndex)
            {
                if (pair.Value)
                {
                    yield return pair.Value;
                }
            }
        }

        /// <summary>
        ///     Calls <paramref name="callback" /> once <paramref name="guid" /> stops resolving to <paramref name="target" />.
        /// </summary>
        internal static void AddUnregisteredCallback(GUID guid, Object target, Action callback)
        {
            UnregisterWatcher watcher = FlushStaleWatcher(guid, target);
            if (watcher == null)
            {
                watcher = new UnregisterWatcher(target);
                UnregisteredCallbacks.Add(guid, watcher);
            }

            if (!watcher.Callbacks.Contains(callback))
            {
                watcher.Callbacks.Add(callback);
            }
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
        ///     Cleanup the transient index's destroyed targets when a scene unloads.
        /// </summary>
        private static void CleanupTransients(Scene unloaded)
        {
            List<GUID> destroyed = null;
            foreach (KeyValuePair<GUID, Object> pair in TransientIndex)
            {
                if (!pair.Value)
                {
                    (destroyed ??= new List<GUID>()).Add(pair.Key);
                }
            }

            if (destroyed == null)
            {
                return;
            }

            foreach (GUID guid in destroyed)
            {
                TransientIndex.Remove(guid);
            }

            NotifyChanged();
        }

        /// <summary>
        ///     Warns about a new registry's GUIDs that another scene holds (remapped at runtime, skipped in the Editor)
        ///     and about its entries with no valid GUID.
        /// </summary>
        private static void Warn(GuidRegistry registry, int invalid, int heldByScenes, Object holder)
        {
            string sceneName = registry.gameObject.scene.name;
            if (heldByScenes > 0)
            {
                SceneObjects.TryGetScene(holder, out Scene holderScene);
                Debug.LogWarning(
                    $"[GuidRegistry] {heldByScenes} GUID(s) in scene '{sceneName}' are already registered by " +
                    $"'{holderScene.name}'. Did you duplicate the scene? Their objects in '{sceneName}' were given new GUIDs; references that hold " +
                    "the old GUIDs still resolve to the first objects.",
                    registry);
            }
#if UNITY_EDITOR
            // Undo and redo only bring back an earlier state, whose duplicates were warned about when they appeared.
            else if (!Application.isPlaying && !UnityEditor.Undo.isProcessing)
            {
                WarnSkipped(registry, sceneName);
            }
#endif

            if (invalid > 0)
            {
                Debug.LogWarning($"[GuidRegistry] {invalid} entries in scene '{sceneName}' hold no valid GUID and were skipped.",
                    registry);
            }
        }

        private static void WarnSkipped(GuidRegistry registry, string sceneName)
        {
            int position = RegistryList.IndexOf(registry);
            int skipped = 0;
            GuidRegistry holder = null;
            foreach (GUID guid in registry.Index.Guids)
            {
                for (int i = 0; i < position; i++)
                {
                    if (RegistryList[i].Index.Contains(guid))
                    {
                        skipped++;
                        holder ??= RegistryList[i];
                        break;
                    }
                }
            }

            if (skipped > 0)
            {
                Debug.LogWarning(
                    $"[GuidRegistry] {skipped} GUID(s) in scene '{sceneName}' are already registered by " +
                    $"'{holder.gameObject.scene.name}'. The first registration is kept, and these were skipped.",
                    registry);
            }
        }

        /// <summary>
        ///     Triggers the callbacks of every watched GUID that no longer resolves to its object.
        /// </summary>
        private static void NotifyChanged()
        {
            Changed?.Invoke();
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
            // Checked here, since an earlier callback can change the lookup.
            if (UnregisteredCallbacks.TryGetValue(guid, out UnregisterWatcher watcher) &&
                !(TryResolve(guid, out Object resolved) && ReferenceEquals(resolved, watcher.Target)))
            {
                UnregisteredCallbacks.Remove(guid);
                Invoke(watcher.Callbacks);
            }
        }

        /// <summary>
        ///     Like <see cref="Notify" />, when the caller knows <paramref name="guid" /> resolves to <paramref name="target" />.
        /// </summary>
        /// <returns>The GUID's watcher afterward, or null.</returns>
        private static UnregisterWatcher FlushStaleWatcher(GUID guid, Object target)
        {
            if (!UnregisteredCallbacks.TryGetValue(guid, out UnregisterWatcher watcher) ||
                ReferenceEquals(watcher.Target, target))
            {
                // Not stale, early out.
                return watcher;
            }

            UnregisteredCallbacks.Remove(guid);
            Invoke(watcher.Callbacks);

            // A callback can add a watcher for the GUID, so we need to check again here.
            UnregisteredCallbacks.TryGetValue(guid, out watcher);
            return watcher;
        }

        private static void Invoke(List<Action> callbacks)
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
            public readonly List<Action> Callbacks = new List<Action>(1);

            public UnregisterWatcher(Object target)
            {
                Target = target;
            }
        }
    }
}
