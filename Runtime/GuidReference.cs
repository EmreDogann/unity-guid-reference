using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     A reference to a scene object by GUID, so it can point into another scene. Base of
    ///     <see cref="GuidReference" /> and <see cref="GuidReference{T}" />.
    /// </summary>
    [Serializable]
    public abstract class GuidReferenceBase
    {
        internal const string GuidField = nameof(guid);
#if UNITY_EDITOR
        internal const string CachedNameField = nameof(cachedName);
        internal const string CachedSceneField = nameof(cachedScene);
#endif

        [SerializeField]
        private string guid;

#if UNITY_EDITOR
        /// <summary>The target as the field last showed it, for display while its scene isn't loaded.</summary>
        [SerializeField]
        private string cachedName;

        [SerializeField]
        private UnityEditor.SceneAsset cachedScene;
#endif

        // The text that _guid was parsed from.
        [NonSerialized]
        private string _parsedText;

        [NonSerialized]
        private GUID _guid;

        [NonSerialized]
        private Object _cached;

        // One delegate per reference, so the lookup sees the same callback each time.
        [NonSerialized]
        private Action _onUnregistered;

        private protected GuidReferenceBase()
        {
        }

        private protected GuidReferenceBase(GUID guid)
        {
            Guid = guid;
        }

        /// <summary>The referenced GUID, or default when the reference is empty.</summary>
        public GUID Guid
        {
            get
            {
                Parse();
                return _guid;
            }
            set => guid = value == default ? string.Empty : value.ToString();
        }

        /// <summary>Whether the reference holds a GUID, resolved or not.</summary>
        public bool HasGuid => Guid != default;

        /// <summary>The type the reference resolves to.</summary>
        internal abstract Type TargetType { get; }

        /// <summary>
        ///     The cached target, resolved again when it's destroyed or its GUID stops resolving.
        /// </summary>
        private protected Object Resolve()
        {
            Parse();
            if (_cached || _guid == default)
            {
                return _cached;
            }

            _onUnregistered ??= () => _cached = null;
            _cached = GuidManager.ResolveGuid(_guid, TargetType, _onUnregistered);
            return _cached;
        }

        private void Parse()
        {
            if (ReferenceEquals(_parsedText, guid))
            {
                return;
            }

            _parsedText = guid;
            _cached = null;
            _guid = GUID.TryParse(guid, out GUID parsed) ? parsed : default;
        }

        /// <summary>The main GUID of <paramref name="target" />: the lowest that resolves to it.</summary>
        /// <exception cref="ArgumentException">The target has no GUID.</exception>
        private protected static GUID GetMainGuid(Object target)
        {
            if (target is null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            IReadOnlyList<GUID> guids = GuidManager.GetGuids(target);
            if (guids.Count == 0)
            {
                throw new ArgumentException($"'{target.name}' has no GUID.", nameof(target));
            }

            GUID main = guids[0];
            for (int i = 1; i < guids.Count; i++)
            {
                if (string.CompareOrdinal(guids[i].ToString(), main.ToString()) < 0)
                {
                    main = guids[i];
                }
            }

            return main;
        }
    }

    /// <summary>
    ///     References a GameObject by GUID, in the same scene or another one.
    /// </summary>
    [Serializable]
    public class GuidReference : GuidReferenceBase
    {
        public GuidReference()
        {
        }

        public GuidReference(GUID guid) : base(guid)
        {
        }

        /// <summary>References <paramref name="target" /> by its main GUID.</summary>
        /// <exception cref="ArgumentException">The target has no GUID.</exception>
        public GuidReference(GameObject target) : base(GetMainGuid(target))
        {
        }

        /// <summary>The referenced GameObject, or null if its scene isn't loaded.</summary>
        public GameObject GameObject => Resolve() as GameObject;

        internal override Type TargetType => typeof(GameObject);
    }

    /// <summary>
    ///     References a component by GUID, in the same scene or another one.
    /// </summary>
    /// <typeparam name="T">The component type. A Transform resolves through its GameObject's GUID.</typeparam>
    [Serializable]
    public class GuidReference<T> : GuidReferenceBase where T : Component
    {
        public GuidReference()
        {
        }

        public GuidReference(GUID guid) : base(guid)
        {
        }

        /// <summary>References <paramref name="target" /> by its main GUID.</summary>
        /// <exception cref="ArgumentException">The target has no GUID.</exception>
        public GuidReference(T target) : base(GetMainGuid(target))
        {
        }

        /// <summary>The referenced component, or null if its scene isn't loaded.</summary>
        public T Component => Resolve() as T;

        internal override Type TargetType => typeof(T);
    }
}
