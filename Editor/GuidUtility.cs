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

            // While playing, the GUID isn't saved, so the object doesn't have to be either.
            if (Application.isPlaying)
            {
                return true;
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
        ///     Gives the object a GUID if it has none: its deterministic one, written to its scene's registry (taking back
        ///     an orphan that holds it). While playing, it's a random one that lasts until Play Mode ends.
        /// </summary>
        internal static bool TryCreateGuid(Object obj, out GUID guid, out string reason)
        {
            guid = default;
            if (!CanCreateGuid(obj, out Object target, out GameObject go, out reason))
            {
                return false;
            }

            if (TryGetMainGuid(target, out guid))
            {
                return true;
            }

            if (Application.isPlaying)
            {
                guid = GuidManager.Register(target);
                return true;
            }

            using (new UndoGroup("Create GUID"))
            {
                GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(go.scene);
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

            return true;
        }

        /// <summary>
        ///     The object's main GUID (its lowest), the one new references use.
        /// </summary>
        internal static bool TryGetMainGuid(Object obj, out GUID guid)
        {
            return GuidLookup.TryGetMainGuid(obj, out guid);
        }

        /// <summary>
        ///     The GUIDs that resolve to the object. An entry whose GUID another object holds first doesn't count.
        /// </summary>
        internal static List<GUID> GetGuids(Object obj)
        {
            return GuidLookup.GetGuids(obj) ?? new List<GUID>();
        }

        /// <summary>
        ///     Whether the object has a GUID.
        /// </summary>
        internal static bool HasGuid(Object obj)
        {
            return GuidLookup.HasGuid(obj);
        }

        /// <summary>
        ///     Whether the GUID can be removed now: while playing, scene GUIDs can't.
        /// </summary>
        internal static bool CanRemoveGuid(GUID guid)
        {
            return !Application.isPlaying || GuidLookup.IsTransient(guid);
        }

        /// <summary>
        ///     Removes one of the object's GUIDs from its scene's registry, or while playing, from the transient index.
        /// </summary>
        /// <returns>
        ///     False if <see cref="CanRemoveGuid" /> doesn't allow it, or the GUID isn't stored there for this object.
        /// </returns>
        internal static bool RemoveGuid(Object obj, GUID guid)
        {
            if (!SceneObjects.GetGuidTarget(obj, out Object target, out GameObject go) ||
                !GuidLookup.ResolvesTo(guid, target) || !CanRemoveGuid(guid))
            {
                return false;
            }

            if (Application.isPlaying)
            {
                return GuidLookup.Unregister(guid);
            }

            // The GUID can resolve through another scene's registry while this one lists it for another object.
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(go.scene);
            return registry && registry.Index.TryResolve(guid, out Object listed) && listed == target &&
                   GuidRegistryUtility.RemoveEntry(registry, guid);
        }

        /// <summary>
        ///     Removes every GUID of the object that <see cref="CanRemoveGuid" /> allows.
        /// </summary>
        /// <returns>
        ///     The number of guids removed.
        /// </returns>
        internal static int RemoveAllGuids(Object obj)
        {
            List<GUID> guids = GetGuids(obj);
            if (guids.Count == 0)
            {
                return 0;
            }

            int removed = 0;
            using (new UndoGroup("Remove All GUIDs"))
            {
                foreach (GUID guid in guids)
                {
                    if (RemoveGuid(obj, guid))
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
            return GuidHash.Compute(sceneGuid, GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(target)), salt);
        }

        /// <summary>
        ///     The object's first hash that isn't all zero and that no entry in its scene's <paramref name="registry" /> holds.
        ///     <paramref name="orphaned" /> tells whether an orphan holds it.
        /// </summary>
        private static GUID ComputeFreeHash(Object target, GuidRegistry registry, out bool orphaned)
        {
            var taken = new Dictionary<string, bool>();
            foreach (GuidRegistry.Entry entry in registry.entries)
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
    }
}
