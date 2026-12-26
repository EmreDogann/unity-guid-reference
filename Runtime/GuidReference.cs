using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     References a scene object by its GUID, so that the object can also be in another scene. This is the base
    ///     class of <see cref="GuidReference" /> and <see cref="GuidReference{T}" />.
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
        /// <summary>This text describes the target, and is written by <c>CachedTarget</c> in the Editor.</summary>
        [SerializeField]
        private string cachedTarget;

        /// <summary>
        ///     This is the target's name as the Inspector last showed it, so that it can still be shown while the
        ///     target's scene isn't loaded.
        /// </summary>
        [SerializeField]
        private string cachedName;

        /// <summary>Returns the texts for <see cref="cachedTarget" /> and <see cref="cachedName" />.</summary>
        [NoAutoStaticsCleanup]
        internal static Func<GUID, Object, (string CachedTarget, string CachedName)> EditorDescribeTarget;
#else
        private const string cachedTarget = null;
#endif

        [NonSerialized]
        private string _parsedText;

        [NonSerialized]
        private GUID _guid;

        [NonSerialized]
        private Object _cached;

        // This is the value of GuidLookup.Version from when _cached was looked up, or 0 if it hasn't been looked up
        // yet.
        [NonSerialized]
        private int _version;

        private protected GuidReferenceBase()
        {
        }

        private protected GuidReferenceBase(GUID guid)
        {
            Guid = guid;
        }

        private protected GuidReferenceBase(Object target)
        {
            GUID main = GetMainGuidOrThrow(target);
            Guid = main;
#if UNITY_EDITOR
            if (EditorDescribeTarget != null)
            {
                (cachedTarget, cachedName) = EditorDescribeTarget(main, target);
            }
#endif
        }

        /// <summary>Gets or sets the referenced GUID, which is default when the reference is empty.</summary>
        public GUID Guid
        {
            get
            {
                ParseGuidIfChanged();
                return _guid;
            }
            set
            {
                string text = value == default ? string.Empty : value.ToString();
#if UNITY_EDITOR
                if (text != guid)
                {
                    // Both values describe the target of the old GUID, so they are no longer correct.
                    cachedTarget = string.Empty;
                    cachedName = string.Empty;
                }
#endif
                guid = text;
            }
        }

        /// <summary>
        ///     Gets whether the reference has a GUID, even if that GUID doesn't resolve to an object right now.
        /// </summary>
        public bool HasGuid => Guid != default;

        internal abstract Type TargetType { get; }

        /// <summary>
        ///     Returns the cached target, and looks it up again if the lookup has changed or the target was destroyed.
        /// </summary>
        private protected Object GetOrResolveTarget()
        {
            ParseGuidIfChanged();
            if (_guid == default)
            {
                return null;
            }

            // If nothing was found before, _cached is really null, and a scene that is still loading in the Editor may
            // have the target now. A destroyed target isn't really null and only compares equal to it.
            if (_version != GuidLookup.Version || (_cached is null ? GuidLookup.HasUntrackedScene() : !_cached))
            {
                _cached = GuidLookup.ResolveAs(_guid, TargetType, cachedTarget: cachedTarget);
                _version = GuidLookup.Version;
            }

            return _cached;
        }

        private void ParseGuidIfChanged()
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

        private static GUID GetMainGuidOrThrow(Object target)
        {
            if (target is null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            return GuidLookup.TryGetMainGuid(target, out GUID main)
                ? main
                : throw new ArgumentException($"'{target.name}' isn't registered as a target of cross scene references.", nameof(target));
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

        /// <summary>Creates a reference to <paramref name="target" /> by its main GUID.</summary>
        /// <exception cref="ArgumentException">The target has no GUID.</exception>
        public GuidReference(GameObject target) : base(target)
        {
        }

        /// <summary>Gets the referenced GameObject, or null if its scene isn't loaded.</summary>
        public GameObject GameObject => GetOrResolveTarget() as GameObject;

        internal override Type TargetType => typeof(GameObject);
    }

    /// <summary>References a component by GUID, in the same scene or another one.</summary>
    /// <typeparam name="T">
    ///     The type of the component. A Transform is referenced by the GUID of its GameObject.
    /// </typeparam>
    [Serializable]
    public class GuidReference<T> : GuidReferenceBase where T : Component
    {
        public GuidReference()
        {
        }

        public GuidReference(GUID guid) : base(guid)
        {
        }

        /// <summary>Creates a reference to <paramref name="target" /> by its main GUID.</summary>
        /// <exception cref="ArgumentException">The target has no GUID.</exception>
        public GuidReference(T target) : base(target)
        {
        }

        /// <summary>Gets the referenced component, or null if its scene isn't loaded.</summary>
        public T Component => GetOrResolveTarget() as T;

        internal override Type TargetType => typeof(T);
    }
}
