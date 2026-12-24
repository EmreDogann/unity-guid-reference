using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     The GUIDs of one scene. Each scene holds at most one registry, on a hidden root GameObject.
    /// </summary>
    [AddComponentMenu("")]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(int.MinValue)]
    internal sealed class GuidRegistry : MonoBehaviour
    {
        /// <summary>The name of the hidden root GameObject that holds a scene's registry.</summary>
        internal const string ObjectName = "GuidRegistry";

        /// <summary>Sorted by <see cref="Entry.guid" />, ordinal.</summary>
        [SerializeField]
        internal List<Entry> entries = new List<Entry>();

#if UNITY_EDITOR
        /// <summary>
        ///     The asset GUID of the scene this registry belongs to.
        /// </summary>
        [SerializeField]
        internal string sceneGuid;

        /// <summary>
        ///     Repairs a registry before the lookup adds it. Returns false if it shouldn't be added.
        /// </summary>
        internal static Func<GuidRegistry, bool> EditorRepair;
#endif

        /// <summary>
        ///     The GUIDs this registry resolves, built from <see cref="entries" /> when <see cref="GuidLookup" /> adds or
        ///     refreshes it.
        /// </summary>
        [NonSerialized]
        internal readonly GuidIndex Index = new GuidIndex();

        private void Awake()
        {
            if (Application.isPlaying)
            {
                Register();
            }
        }

#if UNITY_EDITOR
        private void OnEnable()
        {
            // A player build opens its scenes in the Editor, and preview scenes aren't the user's scenes.
            if (Application.isPlaying || UnityEditor.BuildPipeline.isBuildingPlayer ||
                UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(gameObject.scene))
            {
                return;
            }

            Register();
        }
#endif

        private void Register()
        {
#if UNITY_EDITOR
            if (EditorRepair != null && !EditorRepair(this))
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
            /// <summary>The GUID as 32 lowercase hex characters (<see cref="GUID.ToString" />).</summary>
            public string guid;

            /// <summary>The GameObject or component. Null when the target is gone (orphan).</summary>
            public Object target;

#if UNITY_EDITOR
            /// <summary>The line the Editor's CachedTarget writes.</summary>
            public string cachedTarget;

            /// <summary>The target's hierarchy path and component type, written once at creation, for display only.</summary>
            public string label;
#endif
        }
    }
}
