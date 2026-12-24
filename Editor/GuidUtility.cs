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
        internal const string PlayModeMessage = "GUIDs can't be created while playing.";

        /// <summary>
        ///     Whether the object is the kind that can ever have a GUID: a GameObject or component in a scene, not in
        ///     Prefab Mode, and not the registry. <see cref="CanCreateGuid" /> adds the checks on its current state.
        /// </summary>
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

            if (!GuidRegistryUtility.IsEditing)
            {
                reason = PlayModeMessage;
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
        ///     The object's main GUID, created if it has none: its deterministic one, written to its scene's registry
        ///     (taking back an orphan of the same type that holds it). Edit Mode only.
        /// </summary>
        internal static bool TryCreateGuid(Object obj, out GUID guid, out string reason)
        {
            return TryCreateGuid(obj, out guid, out reason, true);
        }

        /// <param name="ownUndoStep">False to record into the current Undo group, or into none in an edit scope without Undo.</param>
        internal static bool TryCreateGuid(Object obj, out GUID guid, out string reason, bool ownUndoStep)
        {
            guid = default;
            if (!IsEligible(obj, out Object target, out GameObject go, out reason))
            {
                return false;
            }

            // An object that already has a GUID needs nothing else, also in an untitled scene or while playing.
            if (TryGetMainGuid(target, out guid))
            {
                return true;
            }

            if (!CanCreateGuid(obj, out reason))
            {
                return false;
            }

            UndoGroup? group = ownUndoStep ? new UndoGroup("Create GUID") : null;
            try
            {
                // The first hash that isn't all zero and that no live object or orphan of another type holds.
                GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(go.scene);
                uint salt = 0;
                do
                {
                    guid = ComputeHash(target, salt++);
                } while (guid == default || GuidRegistryUtility.IsLostByAnotherType(registry, guid, target) ||
                         GuidRegistryUtility.Put(registry, guid, target) is not
                             (GuidRegistryUtility.PutResult.Added or GuidRegistryUtility.PutResult.TookOrphan));
            }
            finally
            {
                group?.Dispose();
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
        ///     Removes one of the object's GUIDs from its scene's registry. Edit Mode only.
        /// </summary>
        /// <returns>False while playing, or if the GUID isn't stored there for this object.</returns>
        internal static bool RemoveGuid(Object obj, GUID guid)
        {
            if (!SceneObjects.GetGuidTarget(obj, out Object target, out GameObject go) ||
                !GuidLookup.ResolvesTo(guid, target) || !GuidRegistryUtility.IsEditing)
            {
                return false;
            }

            GuidRegistry registry = GuidRegistryUtility.FindRegistry(go.scene);
            return registry && GuidRegistryUtility.Remove(registry, guid, target);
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

            (GUID sceneGuid, ulong fileId) = GetHashInput(target, scene);
            return GuidHash.Compute(sceneGuid, fileId, salt);
        }

        /// <summary>What the object's hash is made of, besides the salt.</summary>
        internal static (GUID scene, ulong fileId) GetHashInput(Object target, Scene scene)
        {
            return (AssetDatabase.GUIDFromAssetPath(scene.path), GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(target)));
        }
    }
}
