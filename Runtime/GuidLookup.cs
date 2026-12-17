using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     The one lookup built from the loaded registries: GUID to object, and object to GUIDs.
    /// </summary>
    internal static class GuidLookup
    {
        private static readonly Dictionary<GUID, Registration> ByGuid = new Dictionary<GUID, Registration>();
        private static readonly Dictionary<EntityId, List<GUID>> ByObject = new Dictionary<EntityId, List<GUID>>();

        /// <summary>
        ///     The number of registered GUIDs.
        /// </summary>
        internal static int Count => ByGuid.Count;

        /// <summary>
        ///     Clears the lookup before any scene loads.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Reset()
        {
            ByGuid.Clear();
            ByObject.Clear();
        }

        /// <summary>
        ///     Registers every entry of <paramref name="registry" /> that has a target. A GUID that is already
        ///     registered keeps its first registration; the skipped ones are reported in a warning.
        /// </summary>
        internal static void Register(GuidRegistry registry)
        {
            int skipped = 0;
            int invalid = 0;
            Object firstOwner = null;

            foreach (GuidRegistry.Entry entry in registry.Entries)
            {
                if (!GUID.TryParse(entry.guid, out GUID guid))
                {
                    invalid++;
                    continue;
                }

                // An orphan has nothing to resolve to.
                if (!entry.target)
                {
                    continue;
                }

                if (ByGuid.TryGetValue(guid, out Registration existing))
                {
                    skipped++;
                    if (!firstOwner)
                    {
                        firstOwner = existing.Owner;
                    }

                    continue;
                }

                ByGuid.Add(guid, new Registration(entry.target, registry));
                EntityId id = entry.target.GetEntityId();
                if (!ByObject.TryGetValue(id, out List<GUID> guids))
                {
                    guids = new List<GUID>(1);
                    ByObject.Add(id, guids);
                }

                guids.Add(guid);
            }

            string sceneName = registry.gameObject.scene.name;
            if (skipped > 0)
            {
                string otherScene = firstOwner is GuidRegistry other && other ? other.gameObject.scene.name : "another scene";
                Debug.LogWarning(
                    $"[GuidRegistry] {skipped} GUID(s) in scene '{sceneName}' are already registered by '{otherScene}'. " +
                    "The first registration is kept, and these were skipped.", registry);
            }

            if (invalid > 0)
            {
                Debug.LogWarning($"[GuidRegistry] {invalid} entries in scene '{sceneName}' hold no valid GUID and were skipped.",
                    registry);
            }
        }

        /// <summary>
        ///     Removes the registrations <paramref name="registry" /> made.
        ///     Note: A target that is still alive in another scene, such as one moved with
        ///     <see cref="Object.DontDestroyOnLoad" />, stays registered.
        /// </summary>
        internal static void Unregister(GuidRegistry registry)
        {
            Scene registryScene = registry.gameObject.scene;

            foreach (GuidRegistry.Entry entry in registry.Entries)
            {
                if (!GUID.TryParse(entry.guid, out GUID guid) ||
                    !ByGuid.TryGetValue(guid, out Registration registration) ||
                    !ReferenceEquals(registration.Owner, registry))
                {
                    continue;
                }

                Object target = registration.Target;
                if (target && TryGetScene(target, out Scene targetScene) && targetScene != registryScene)
                {
                    continue;
                }

                ByGuid.Remove(guid);
                EntityId id = target ? target.GetEntityId() : registration.TargetId;
                if (ByObject.TryGetValue(id, out List<GUID> guids))
                {
                    guids.Remove(guid);
                    if (guids.Count == 0)
                    {
                        ByObject.Remove(id);
                    }
                }
            }
        }

        /// <summary>
        ///     Finds the object a GUID stands for. Can return null for a destroyed object yet to be cleaned up.
        /// </summary>
        internal static bool TryResolve(GUID guid, out Object target)
        {
            if (ByGuid.TryGetValue(guid, out Registration registration))
            {
                target = registration.Target;
                return true;
            }

            target = null;
            return false;
        }

        /// <summary>
        ///     The GUIDs registered for <paramref name="target" />, in registration order.
        /// </summary>
        internal static IReadOnlyList<GUID> GetGuids(Object target)
        {
            if (target && ByObject.TryGetValue(target.GetEntityId(), out List<GUID> guids))
            {
                return guids;
            }

            return System.Array.Empty<GUID>();
        }

        private static bool TryGetScene(Object target, out Scene scene)
        {
            switch (target)
            {
                case GameObject go:
                    scene = go.scene;
                    return true;
                case Component component:
                    scene = component.gameObject.scene;
                    return true;
                default:
                    scene = default;
                    return false;
            }
        }

        private readonly struct Registration
        {
            public readonly Object Target;
            public readonly EntityId TargetId;
            public readonly Object Owner;

            public Registration(Object target, GuidRegistry owner)
            {
                Target = target;
                TargetId = target.GetEntityId();
                Owner = owner;
            }
        }
    }
}
