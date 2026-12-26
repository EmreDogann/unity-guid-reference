using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     Stores the GUIDs of objects in one scene. Each scene has at most one registry, which is on a hidden root
    ///     GameObject. An object that is only referenced from other files isn't listed in the scene file, but it is
    ///     added to the registry in Play Mode and in builds.
    /// </summary>
    [AddComponentMenu("")]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(int.MinValue)]
    internal sealed class GuidRegistry : MonoBehaviour
    {
        internal const string ObjectName = "GuidRegistry";

        /// <summary>
        ///     The entries are always sorted by GUID in ordinal order, because they are found with a binary search.
        /// </summary>
        [SerializeField]
        internal List<Entry> entries = new List<Entry>();

#if UNITY_EDITOR
        /// <summary>
        ///     This is the asset GUID of the scene that the registry belongs to. If it differs from the asset GUID of
        ///     the scene that the registry is in, that scene is a copy.
        /// </summary>
        [SerializeField]
        internal string sceneGuid;

        /// <summary>
        ///     Repairs a registry before it is added to the lookup, and returns false if it must not be added.
        /// </summary>
        [NoAutoStaticsCleanup]
        internal static Func<GuidRegistry, bool> EditorRepair;
#endif

        /// <summary>
        ///     The index is built from <see cref="entries" /> whenever <see cref="GuidLookup" /> adds or refreshes the
        ///     registry.
        /// </summary>
        [NonSerialized]
        internal readonly GuidIndex Index = new GuidIndex();

        private void Awake()
        {
            if (Application.isPlaying)
            {
                AddToLookup();
            }
        }

#if UNITY_EDITOR
        private void OnEnable()
        {
            // Unity doesn't call Awake if Play Mode starts without reloading the scene. Player builds open their scenes in
            // the Editor, and the registries in these scenes must not be added to the lookup.
            if (Application.isPlaying ? !GuidLookup.HasRegistry(this) : !UnityEditor.BuildPipeline.isBuildingPlayer)
            {
                AddToLookup();
            }
        }
#endif

        private void AddToLookup()
        {
#if UNITY_EDITOR
            // Preview scenes are only used by Editor tools, also in Play Mode, so their objects must not be resolved.
            // IsPreviewScene can't be used here, because it returns false while the scene is still opening.
            if (UnityEditor.SceneManagement.EditorSceneManager.IsPreviewSceneObject(this) ||
                (EditorRepair != null && !EditorRepair(this)))
            {
                return;
            }
#endif
            GuidLookup.AddRegistry(this);
        }

        private void OnDestroy()
        {
            GuidLookup.RemoveRegistry(this);
        }

        [Serializable]
        internal struct Entry
        {
            /// <summary>
            ///     The GUID is stored as 32 lowercase hex characters, which is what <see cref="GUID.ToString" />
            ///     returns.
            /// </summary>
            public string guid;

            /// <summary>
            ///     This is the GameObject or component that has the GUID. It is null if the object no longer exists,
            ///     which makes the entry an orphan.
            /// </summary>
            public Object target;

#if UNITY_EDITOR
            /// <summary>This text describes the target, and is written by <c>CachedTarget</c> in the Editor.</summary>
            public string cachedTarget;
#endif
        }
    }
}
