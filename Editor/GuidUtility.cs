using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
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
        internal const string PrefabStageMessage =
            "Objects in Prefab Mode can't have GUIDs. Create them on the prefab's instances in scenes.";
        internal const string RegistryMessage = "The GUID registry can't have a GUID.";
        internal const string DontSaveMessage = "This object isn't saved with its scene (uses HideFlags.DontSaveInEditor), so it can't have a GUID.";
        internal const string UntitledSceneMessage = "Save the scene to create GUIDs.";
        internal const string NoIdentityMessage = "This object has no stable identity yet. Save the scene and try again.";

        /// <summary>
        ///     The object a GUID belongs to: a Transform or RectTransform stands for its GameObject. Null for
        ///     anything else that can't have a GUID.
        /// </summary>
        private static Object GetGuidTarget(Object obj)
        {
            switch (obj)
            {
                case Transform transform when transform:
                    return transform.gameObject;
                case GameObject go when go:
                    return go;
                case Component component when component:
                    return component;
                default:
                    return null;
            }
        }

        /// <summary>
        ///     Whether the object is the kind that can ever have a GUID: a GameObject or component in a scene, not in
        ///     Prefab Mode, and not the registry. <see cref="CanCreateGuid" /> adds the checks on its current state.
        /// </summary>
        internal static bool IsEligible(Object obj, out string reason)
        {
            Object target = GetGuidTarget(obj);
            if (!target)
            {
                reason = UnsupportedMessage;
                return false;
            }

            GameObject go = SceneObjects.GetGameObject(target);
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

        internal static bool CanCreateGuid(Object obj, out string reason)
        {
            if (!IsEligible(obj, out reason))
            {
                return false;
            }

            Object target = GetGuidTarget(obj);
            GameObject go = SceneObjects.GetGameObject(target);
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
        ///     The object's GUID: its main GUID if it has one, otherwise a new deterministic GUID written to its
        ///     scene's registry. Creating a GUID again for the same object gives the same value.
        /// </summary>
        internal static bool TryCreateGuid(Object obj, out GUID guid, out string reason)
        {
            guid = default;
            if (!CanCreateGuid(obj, out reason))
            {
                return false;
            }

            Object target = GetGuidTarget(obj);

            using (new UndoGroup("Create GUID"))
            {
                GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(SceneObjects.GetGameObject(target).scene);
                if (!TryGetMainGuid(target, registry, out guid))
                {
                    guid = ComputeFreeHash(target, registry);
                    GuidRegistryUtility.AddEntry(registry, guid, target);
                }
            }

            return true;
        }

        /// <summary>
        ///     The object's main GUID, the one new references use.
        /// </summary>
        internal static bool TryGetMainGuid(Object obj, out GUID guid)
        {
            Object target = GetGuidTarget(obj);
            return TryGetMainGuid(target, GetRegistryOf(target), out guid);
        }

        /// <summary>
        ///     The main GUID of <paramref name="target" />, a GUID target, read from its scene's
        ///     <paramref name="registry" />, which may be null.
        /// </summary>
        private static bool TryGetMainGuid(Object target, GuidRegistry registry, out GUID guid)
        {
            guid = default;
            if (!registry)
            {
                return false;
            }

            foreach (GuidRegistry.Entry entry in registry.Entries)
            {
                if (entry.isMain && entry.target == target && GUID.TryParse(entry.guid, out guid))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     Makes <paramref name="guid" /> the object's main GUID, the one new references use. Recorded for Undo.
        /// </summary>
        internal static bool SetMainGuid(Object obj, GUID guid)
        {
            Object target = GetGuidTarget(obj);
            GuidRegistry registry = GetRegistryOf(target);
            if (!registry || !GetGuids(target, registry).Contains(guid))
            {
                return false;
            }

            using (new UndoGroup("Make GUID Main"))
            {
                return GuidRegistryUtility.SetMain(registry, guid);
            }
        }

        /// <summary>
        ///     The object's GUIDs, in registry order (ascending).
        /// </summary>
        internal static List<GUID> GetGuids(Object obj)
        {
            Object target = GetGuidTarget(obj);
            return GetGuids(target, GetRegistryOf(target));
        }

        /// <summary>
        ///     Whether the object has a GUID. Cheaper than <see cref="GetGuids(Object)" />: it stops at the first one.
        /// </summary>
        internal static bool HasGuid(Object obj)
        {
            Object target = GetGuidTarget(obj);
            GuidRegistry registry = GetRegistryOf(target);
            if (!registry)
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
            if (!registry)
            {
                return guids;
            }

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
        ///     Removes one of the object's GUIDs from its scene's registry. False if the object doesn't have that
        ///     GUID, so a GUID of another object is never removed.
        /// </summary>
        internal static bool RemoveGuid(Object obj, GUID guid)
        {
            Object target = GetGuidTarget(obj);
            GuidRegistry registry = GetRegistryOf(target);
            return registry && GetGuids(target, registry).Contains(guid) &&
                   GuidRegistryUtility.RemoveEntry(registry, guid);
        }

        /// <summary>
        ///     Removes every GUID of the object. Returns how many were removed.
        /// </summary>
        internal static int RemoveAllGuids(Object obj)
        {
            Object target = GetGuidTarget(obj);
            GuidRegistry registry = GetRegistryOf(target);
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
            GameObject go = SceneObjects.GetGameObject(target);
            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(go.scene.path);
            return GuidHash.Compute(sceneGuid, GetNormalizedFileId(target), salt);
        }

        /// <summary>
        ///     The object's first hash that isn't all zero and that no entry or kept orphan in its scene's
        ///     <paramref name="registry" /> already holds.
        /// </summary>
        private static GUID ComputeFreeHash(Object target, GuidRegistry registry)
        {
            var taken = new HashSet<string>(registry.Entries.Select(entry => entry.guid));
            for (uint salt = 0;; salt++)
            {
                GUID guid = ComputeHash(target, salt);
                if (guid != default && !taken.Contains(guid.ToString()))
                {
                    return guid;
                }
            }
        }

        /// <summary>
        ///     The object's fileID as the hash reads it: the same before and after an unpack.
        /// </summary>
        private static ulong GetNormalizedFileId(Object target)
        {
            return GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(target));
        }

        /// <summary>The registry of the scene that <paramref name="target" />, a GUID target or null, is in.</summary>
        private static GuidRegistry GetRegistryOf(Object target)
        {
            return target ? GuidRegistryUtility.TryGetRegistry(SceneObjects.GetGameObject(target).scene) : null;
        }
    }
}
