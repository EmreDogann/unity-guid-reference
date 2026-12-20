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
    public sealed class GuidRegistry : MonoBehaviour
#if UNITY_EDITOR
        , ISerializationCallbackReceiver
#endif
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
        ///     Used in Play Mode to clear a copied scene's registry as the scene loads, before the lookup adds it.
        /// </summary>
        internal static Action<GuidRegistry> EditorRepair;

        /// <summary>
        ///     Set when Unity writes serialized data into the registry, as Undo and redo do, so the Editor can refresh
        ///     its registrations afterward.
        /// </summary>
        [NonSerialized]
        internal bool Deserialized;

        void ISerializationCallbackReceiver.OnBeforeSerialize()
        {
        }

        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            Deserialized = true;
        }
#endif

        internal IReadOnlyList<Entry> Entries => entries;

        /// <summary>
        ///     The GUIDs this registry resolves, built from <see cref="entries" /> when <see cref="GuidLookup" /> adds or
        ///     refreshes it.
        /// </summary>
        [NonSerialized]
        internal readonly GuidIndex Index = new GuidIndex();

        /// <summary>
        ///     At runtime, this registry's GUIDs that another live object already held, mapped to the new GUIDs their
        ///     objects got in the transient index.
        /// </summary>
        [NonSerialized]
        internal readonly Dictionary<GUID, GUID> Remapped = new Dictionary<GUID, GUID>();

        private void Awake()
        {
            if (!Application.isPlaying)
            {
                return;
            }

#if UNITY_EDITOR
            EditorRepair?.Invoke(this);
#endif
            GuidLookup.AddRegistry(this);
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

            GuidLookup.AddRegistry(this);
        }
#endif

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
            /// <summary>The target's type, for display only.</summary>
            public string typeName;

            /// <summary>The target's hierarchy path and component type, written once at creation, for display only.</summary>
            public string label;
#endif
        }
    }
}
