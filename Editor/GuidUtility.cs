using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Creates, finds and removes the GUIDs of scene objects. A Transform shares the GUID of its GameObject.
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
        ///     Checks whether the object is of a kind that can have a GUID at all.
        ///     <see cref="CanCreateGuid(Object, out string)" /> also checks whether one can be created for it right
        ///     now.
        /// </summary>
        private static bool CanEverHaveGuid(Object obj, out Object target, out GameObject go, out string reason)
        {
            if (!SceneObjects.TryGetGuidTarget(obj, out target, out go))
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

        internal static bool CanCreateGuid(Object obj, out string reason)
        {
            return CanCreateGuid(obj, out _, out _, out reason);
        }

        private static bool CanCreateGuid(Object obj, out Object target, out GameObject go, out string reason)
        {
            if (!CanEverHaveGuid(obj, out target, out go, out reason))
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
        ///     Finds the object's main GUID, or adds a deterministic one to its scene's registry if it has none. If the
        ///     registry has an orphan with that GUID and the same type, the object takes it over.
        /// </summary>
        internal static bool TryGetOrCreateGuid(Object obj, out GUID guid, out string reason)
        {
            guid = default;
            if (!CanEverHaveGuid(obj, out Object target, out GameObject go, out reason))
            {
                return false;
            }

            // An existing GUID can be used even where none can be created, for example in an untitled scene or while
            // playing.
            if (TryGetMainGuid(target, out guid))
            {
                // The GUID may only be known from saved references so far. It is also added to the registry, because a
                // reference that is created in code doesn't store its target and needs the entry to resolve.
                if (CanCreateGuid(target, out _))
                {
                    using (new UndoGroup("Create GUID"))
                    {
                        GuidRegistryUtility.AddEntry(GuidRegistryUtility.GetOrCreateRegistry(go.scene), guid, target);
                    }
                }

                return true;
            }

            if (!CanCreateGuid(obj, out reason))
            {
                return false;
            }

            using (new UndoGroup("Create GUID"))
            {
                // The salt is increased until the GUID is valid, and isn't used by a live object or by an orphan of
                // another type.
                GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(go.scene);
                uint salt = 0;
                do
                {
                    guid = ComputeDeterministicGuid(target, salt++);
                } while (guid == default || GuidRegistryUtility.IsOrphanOfAnotherType(registry, guid, target) ||
                         GuidRegistryUtility.AddEntry(registry, guid, target) is not
                             (GuidRegistryUtility.AddEntryResult.Added or GuidRegistryUtility.AddEntryResult.TookOrphan));
            }

            return true;
        }

        internal static bool TryGetMainGuid(Object obj, out GUID guid)
        {
            return GuidLookup.TryGetMainGuid(obj, out guid);
        }

        /// <summary>
        ///     Returns the GUIDs that resolve to the object. A GUID that its registry lists for it is left out if it
        ///     resolves to another object.
        /// </summary>
        internal static List<GUID> GetGuids(Object obj)
        {
            return GuidLookup.GetGuids(obj) ?? new List<GUID>();
        }

        internal static bool HasRegisteredGuid(Object obj)
        {
            return GuidLookup.HasRegisteredGuid(obj);
        }

        /// <summary>
        ///     Removes one of the object's GUIDs from its scene's registry. Returns false while playing, or if the
        ///     registry doesn't list the GUID for this object.
        /// </summary>
        internal static bool RemoveGuid(Object obj, GUID guid)
        {
            if (!SceneObjects.TryGetGuidTarget(obj, out Object target, out GameObject go) ||
                !GuidLookup.ResolvesTo(guid, target) || !GuidRegistryUtility.IsEditing)
            {
                return false;
            }

            GuidRegistry registry = GuidRegistryUtility.FindRegistry(go.scene);
            return registry && GuidRegistryUtility.RemoveEntry(registry, guid, target);
        }

        /// <summary>
        ///     Computes the object's GUID for one salt. The object has to pass
        ///     <see cref="CanCreateGuid(Object, out string)" />, because the GUID is made from its scene's asset GUID
        ///     and its fileID.
        /// </summary>
        internal static GUID ComputeDeterministicGuid(Object target, uint salt)
        {
            if (!SceneObjects.TryGetScene(target, out Scene scene))
            {
                throw new System.ArgumentException("Only GameObjects and components have a hash.", nameof(target));
            }

            (GUID sceneGuid, ulong fileId) = GetSceneGuidAndFileId(target, scene);
            return GuidHash.ComputeGuid(sceneGuid, fileId, salt);
        }

        internal static (GUID scene, ulong fileId) GetSceneGuidAndFileId(Object target, Scene scene)
        {
            return (AssetDatabase.GUIDFromAssetPath(scene.path), GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(target)));
        }
    }
}
