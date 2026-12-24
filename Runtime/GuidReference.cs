using System;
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
        internal const string CachedTargetField = nameof(cachedTarget);
        internal const string CachedNameField = nameof(cachedName);
#endif

        [SerializeField]
        private string guid;

#if UNITY_EDITOR
        /// <summary>The line the Editor's CachedTarget writes.</summary>
        [SerializeField]
        private string cachedTarget;

        /// <summary>The target as the field last showed it, for display while its scene isn't loaded.</summary>
        [SerializeField]
        private string cachedName;
#else
        private const string cachedTarget = null;
#endif

        // The text that _guid was parsed from.
        [NonSerialized]
        private string _parsedText;

        [NonSerialized]
        private GUID _guid;

        [NonSerialized]
        private Object _cached;

        // GuidLookup.Version when _cached was looked up, or 0 if it wasn't.
        [NonSerialized]
        private int _version;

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
            set
            {
                string text = value == default ? string.Empty : value.ToString();
#if UNITY_EDITOR
                if (text != guid)
                {
                    // They describe the old GUID's target.
                    cachedTarget = string.Empty;
                    cachedName = string.Empty;
                }
#endif
                guid = text;
            }
        }

        /// <summary>Whether the reference holds a GUID, resolved or not.</summary>
        public bool HasGuid => Guid != default;

        /// <summary>The type the reference resolves to.</summary>
        internal abstract Type TargetType { get; }

        /// <summary>
        ///     The cached target, looked up again after any change in the lookup and while it's destroyed.
        /// </summary>
        private protected Object Resolve()
        {
            Parse();
            if (_guid == default)
            {
                return null;
            }

            // Null means nothing was found, but a scene that's still loading in the Editor may have it now.
            // A destroyed target only compares equal to null.
            if (_version != GuidLookup.Version || (_cached is null ? GuidLookup.HasNewScene() : !_cached))
            {
                _cached = GuidLookup.Resolve(_guid, TargetType, cachedTarget: cachedTarget);
                _version = GuidLookup.Version;
            }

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
            _version = 0;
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

            return GuidLookup.TryGetMainGuid(target, out GUID main)
                ? main
                : throw new ArgumentException($"'{target.name}' has no GUID.", nameof(target));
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
