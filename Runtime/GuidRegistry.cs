using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     The GUIDs of one scene. Each scene holds at most one registry, on a hidden root GameObject.
    ///     It registers its entries with the shared lookup when the scene loads.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(int.MinValue)]
    public sealed class GuidRegistry : MonoBehaviour
    {
        /// <summary>Sorted by <see cref="Entry.guid" />, ordinal.</summary>
        [SerializeField]
        internal List<Entry> entries = new List<Entry>();

        internal IReadOnlyList<Entry> Entries => entries;

        private void Awake()
        {
            GuidLookup.Register(this);
        }

        private void OnDestroy()
        {
            GuidLookup.Unregister(this);
        }

        [Serializable]
        internal struct Entry
        {
            /// <summary>The GUID as 32 lowercase hex characters (<see cref="GUID.ToString" />).</summary>
            public string guid;

            /// <summary>The GameObject or component. Null when the target is gone: the entry is then an orphan.</summary>
            public Object target;

#if UNITY_EDITOR
            /// <summary>The target's type, for display only.</summary>
            public string typeName;

            /// <summary>Human Readable label for debugging.</summary>
            public string label;

            /// <summary>Rebind hint: the prefab instance root the target belonged to.</summary>
            public Object hintInstanceRoot;

            /// <summary>Rebind hint: the target's corresponding object in the prefab asset.</summary>
            public Object hintSource;
#endif
        }
    }
}
