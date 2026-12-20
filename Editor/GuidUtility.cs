using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Creates, finds and removes the GUIDs of scene objects. A Transform stands for its GameObject.
    /// </summary>
    internal static class GuidUtility
    {
        internal const string UnsupportedMessage = "Only GameObjects and components can have GUIDs.";
        internal const string AssetMessage = "Assets can't have GUIDs. Only scene objects can.";
        internal const string PrefabStageMessage = "Objects in Prefab Mode can't have GUIDs. Create them on the prefab's instances in scenes.";
        internal const string RegistryMessage = "The GUID registry can't have a GUID.";
        internal const string DontSaveMessage = "This object isn't saved with its scene (uses HideFlags.DontSaveInEditor), so it can't have a GUID.";
        internal const string UntitledSceneMessage = "Save the scene to create GUIDs.";
        internal const string NoIdentityMessage = "This object has no stable identity yet. Save the scene and try again.";

        /// <summary>
        ///     Whether the object is the kind that can ever have a GUID: a GameObject or component in a scene, not in
        ///     Prefab Mode, and not the registry. <see cref="CanCreateGuid" /> adds the checks on its current state.
        /// </summary>
        internal static bool IsEligible(Object obj, out string reason)
        {
            return IsEligible(obj, out _, out _, out reason);
        }

        private static bool IsEligible(Object obj, out Object target, out GameObject go, out string reason)
        {
            if (!SceneObjects.GetGuidTarget(obj, out target, out go))
            {
                reason = UnsupportedMessage;
                return false;
            }

            if (EditorUtility.IsPersistent(target))
            {
                reason = AssetMessage;
                return false;
            }

            if (PrefabStageUtility.GetPrefabStage(go) != null)
            {
                reason = PrefabStageMessage;
                return false;
            }

            if (target is GuidRegistry || go.TryGetComponent(out GuidRegistry _))
            {
                reason = RegistryMessage;
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        ///     Checks if guid can be created in the current object.
        /// </summary>
        internal static bool CanCreateGuid(Object obj, out string reason)
        {
            return CanCreateGuid(obj, out _, out _, out reason);
        }

        private static bool CanCreateGuid(Object obj, out Object target, out GameObject go, out string reason)
        {
            if (!IsEligible(obj, out target, out go, out reason))
            {
                return false;
            }

            if (((target.hideFlags | go.hideFlags) & HideFlags.DontSaveInEditor) != 0)
            {
                reason = DontSaveMessage;
                return false;
            }

            if (string.IsNullOrEmpty(go.scene.path))
            {
                reason = UntitledSceneMessage;
                return false;
            }

            if (GlobalObjectId.GetGlobalObjectIdSlow(target).targetObjectId == 0)
            {
                reason = NoIdentityMessage;
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        ///     Try to create the object's GUID: either its main GUID if it has one, otherwise its deterministic GUID, written to its scene's
        ///     registry. An orphan that holds that GUID is taken back, so creating a GUID again for the same object, or
        ///     for one that a prefab revert restored, gives the same value.
        /// </summary>
        internal static bool TryCreateGuid(Object obj, out GUID guid, out string reason)
        {
            guid = default;
            if (!CanCreateGuid(obj, out Object target, out GameObject go, out reason))
            {
                return false;
            }

            using (new UndoGroup("Create GUID"))
            {
                GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(go.scene);
                if (!TryGetMainGuid(target, registry, out guid))
                {
                    guid = ComputeFreeHash(target, registry, out bool orphaned);
                    if (orphaned)
                    {
                        GuidRegistryUtility.Reclaim(registry, guid, target);
                    }
                    else
                    {
                        GuidRegistryUtility.AddEntry(registry, guid, target);
                    }
                }
            }

            return true;
        }

        /// <summary>
        ///     The object's main GUID (it's lowest), the one new references use.
        /// </summary>
        internal static bool TryGetMainGuid(Object obj, out GUID guid)
        {
            if (!TryGetRegistry(obj, out Object target, out GuidRegistry registry))
            {
                guid = default;
                return false;
            }

            return TryGetMainGuid(target, registry, out guid);
        }

        /// <summary>
        ///     The main GUID of <paramref name="target" />.
        /// </summary>
        private static bool TryGetMainGuid(Object target, GuidRegistry registry, out GUID guid)
        {
            guid = default;

            // Entries are sorted, but a merge can leave them out of order until the scene's repair.
            string lowest = null;
            foreach (GuidRegistry.Entry entry in registry.Entries)
            {
                if (entry.target == target && GUID.TryParse(entry.guid, out _) &&
                    (lowest == null || string.CompareOrdinal(entry.guid, lowest) < 0))
                {
                    lowest = entry.guid;
                }
            }

            return lowest != null && GUID.TryParse(lowest, out guid);
        }

        /// <summary>
        ///     The object's GUIDs, in registry order (ascending).
        /// </summary>
        internal static List<GUID> GetGuids(Object obj)
        {
            return TryGetRegistry(obj, out Object target, out GuidRegistry registry)
                ? GetGuids(target, registry)
                : new List<GUID>();
        }

        /// <summary>
        ///     Whether the object has a GUID.
        /// </summary>
        internal static bool HasGuid(Object obj)
        {
            if (!TryGetRegistry(obj, out Object target, out GuidRegistry registry))
            {
                return false;
            }

            List<GuidRegistry.Entry> entries = registry.entries;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].target == target)
                {
                    return true;
                }
            }

            return false;
        }

        private static List<GUID> GetGuids(Object target, GuidRegistry registry)
        {
            var guids = new List<GUID>();
            foreach (GuidRegistry.Entry entry in registry.Entries)
            {
                if (entry.target == target && GUID.TryParse(entry.guid, out GUID guid))
                {
                    guids.Add(guid);
                }
            }

            return guids;
        }

        /// <summary>
        ///     Removes one of the object's GUIDs from its scene's registry.
        /// </summary>
        /// <returns>
        ///     False if the object doesn't have that GUID, so a GUID of another object is never removed.
        /// </returns>
        internal static bool RemoveGuid(Object obj, GUID guid)
        {
            return TryGetRegistry(obj, out Object target, out GuidRegistry registry) &&
                   GetGuids(target, registry).Contains(guid) &&
                   GuidRegistryUtility.RemoveEntry(registry, guid);
        }

        /// <summary>
        ///     Removes every GUID of the object.
        /// </summary>
        /// <returns>
        ///     The number of guids removed.
        /// </returns>
        internal static int RemoveAllGuids(Object obj)
        {
            if (!TryGetRegistry(obj, out Object target, out GuidRegistry registry))
            {
                return 0;
            }

            List<GUID> guids = GetGuids(target, registry);
            if (guids.Count == 0)
            {
                return 0;
            }

            int removed = 0;
            using (new UndoGroup("Remove All GUIDs"))
            {
                foreach (GUID guid in guids)
                {
                    if (GuidRegistryUtility.RemoveEntry(registry, guid))
                    {
                        removed++;
                    }
                }
            }

            return removed;
        }

        /// <summary>
        ///     The object's hash for one salt. The object must pass <see cref="CanCreateGuid" />.
        /// </summary>
        internal static GUID ComputeHash(Object target, uint salt)
        {
            if (!SceneObjects.TryGetScene(target, out Scene scene))
            {
                throw new System.ArgumentException("Only GameObjects and components have a hash.", nameof(target));
            }

            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            return GuidHash.Compute(sceneGuid, GetNormalizedFileId(target), salt);
        }

        /// <summary>
        ///     The object's first hash that isn't all zero and that no entry in its scene's <paramref name="registry" /> holds.
        ///     <paramref name="orphaned" /> tells whether an orphan holds it.
        /// </summary>
        private static GUID ComputeFreeHash(Object target, GuidRegistry registry, out bool orphaned)
        {
            var taken = new Dictionary<string, bool>();
            foreach (GuidRegistry.Entry entry in registry.Entries)
            {
                taken[entry.guid] = (taken.TryGetValue(entry.guid, out bool live) && live) || entry.target;
            }

            for (uint salt = 0;; salt++)
            {
                GUID guid = ComputeHash(target, salt);
                if (guid == default)
                {
                    continue;
                }

                if (!taken.TryGetValue(guid.ToString(), out bool live))
                {
                    orphaned = false;
                    return guid;
                }

                if (!live)
                {
                    orphaned = true;
                    return guid;
                }
            }
        }

        /// <summary>
        ///     The object's fileID as the hash reads it (the same before and after an prefab unpack).
        /// </summary>
        private static ulong GetNormalizedFileId(Object target)
        {
            return GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(target));
        }

        /// <summary>
        ///     Whether <paramref name="obj" /> is a GUID target whose scene has a registry.
        /// </summary>
        private static bool TryGetRegistry(Object obj, out Object target, out GuidRegistry registry)
        {
            registry = SceneObjects.GetGuidTarget(obj, out target, out GameObject go)
                ? GuidRegistryUtility.TryGetRegistry(go.scene)
                : null;
            return registry;
        }
    }
}
