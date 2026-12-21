using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     Finds scene objects by GUID.
    /// </summary>
    public static class GuidManager
    {
        /// <summary>
        ///     The GameObject or component registered for <paramref name="guid" />, or null.
        /// </summary>
        public static Object ResolveGuid(GUID guid)
        {
            GuidLookup.TryResolve(guid, out Object target);
            return target;
        }

        /// <summary>
        ///     Resolves <paramref name="guid" /> like <see cref="ResolveGuid(GUID)" />. If it resolves,
        ///     <paramref name="onUnregistered" /> is called once when the GUID stops resolving to that object.
        /// </summary>
        /// <remarks>
        ///     Pass the same delegate each time, not a new lambda, and remove it with <see cref="RemoveUnregisteredCallback" />
        ///     when you're done.
        /// </remarks>
        public static Object ResolveGuid(GUID guid, Action onUnregistered)
        {
            return ResolveGuid<Object>(guid, onUnregistered);
        }

        /// <summary>
        ///     The object registered for <paramref name="guid" /> as a <typeparamref name="T" />, or null if it isn't
        ///     registered or is something else.
        /// </summary>
        public static T ResolveGuid<T>(GUID guid) where T : Object
        {
            return GuidLookup.TryResolve(guid, out Object target) ? As<T>(target) : null;
        }

        /// <summary>
        ///     Resolves <paramref name="guid" /> like <see cref="ResolveGuid{T}(GUID)" />. If it resolves to a
        ///     <typeparamref name="T" />, <paramref name="onUnregistered" /> is called once when the GUID stops resolving
        ///     to that object.
        /// </summary>
        /// <remarks>
        ///     Pass the same delegate each time, not a new lambda, and remove it with <see cref="RemoveUnregisteredCallback" />
        ///     when you're done.
        /// </remarks>
        public static T ResolveGuid<T>(GUID guid, Action onUnregistered) where T : Object
        {
            if (!GuidLookup.TryResolve(guid, out Object target))
            {
                return null;
            }

            T result = As<T>(target);
            if (result is not null && onUnregistered != null)
            {
                GuidLookup.AddUnregisteredCallback(guid, target, onUnregistered);
            }

            return result;
        }

        /// <summary>
        ///     The object registered for <paramref name="guid" /> if it is a <paramref name="type" />, otherwise null.
        /// </summary>
        public static Object ResolveGuid(GUID guid, Type type)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            return GuidLookup.TryResolve(guid, out Object target) ? As(target, type) : null;
        }

        /// <summary>
        ///     Resolves <paramref name="guid" /> like <see cref="ResolveGuid(GUID, Type)" />. If it resolves to a
        ///     <paramref name="type" />, <paramref name="onUnregistered" /> is triggered once when the GUID stops resolving.
        /// </summary>
        public static Object ResolveGuid(GUID guid, Type type, Action onUnregistered)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            if (!GuidLookup.TryResolve(guid, out Object target))
            {
                return null;
            }

            Object result = As(target, type);
            if (result is not null && onUnregistered != null)
            {
                GuidLookup.AddUnregisteredCallback(guid, target, onUnregistered);
            }

            return result;
        }

        /// <summary>
        ///     Stops <paramref name="onUnregistered" /> from being called.
        /// </summary>
        public static void RemoveUnregisteredCallback(GUID guid, Action onUnregistered)
        {
            GuidLookup.RemoveUnregisteredCallback(guid, onUnregistered);
        }

        /// <summary>
        ///     Whether <paramref name="guid" /> is registered.
        /// </summary>
        public static bool IsRegistered(GUID guid)
        {
            return GuidLookup.TryResolve(guid, out _);
        }

        /// <summary>
        ///     The GUIDs registered for a GameObject or component, in registration order.
        /// </summary>
        public static IReadOnlyList<GUID> GetGuids(Object target)
        {
            if (!SceneObjects.GetGuidTarget(target, out Object guidTarget, out _))
            {
                return Array.Empty<GUID>();
            }

            return (IReadOnlyList<GUID>)GuidLookup.GetGuids(guidTarget) ?? Array.Empty<GUID>();
        }

        /// <summary>
        ///     Registers <paramref name="target" /> for a known <paramref name="guid" />.
        ///     Play Mode and players only.
        /// </summary>
        /// <returns>
        ///     True if <paramref name="target" /> is now registered for <paramref name="guid" />; false if the GUID
        ///     already stands for another object.
        /// </returns>
        /// <exception cref="ArgumentException">
        ///     The GUID is empty, or the target isn't a compatible object (must be game object or component in the scene).
        /// </exception>
        public static bool Register(GUID guid, Object target)
        {
            if (guid == default)
            {
                throw new ArgumentException("The GUID is empty.", nameof(guid));
            }

            Object guidTarget = GetSceneGuidTarget(target);
            RequirePlayMode();
            return GuidLookup.TryRegister(guid, guidTarget);
        }

        /// <summary>
        ///     Gives <paramref name="target" /> a new random GUID and registers it.
        ///     A target that already has a GUID returns its first GUID.
        /// </summary>
        /// <exception cref="ArgumentException">The target isn't a GameObject or component in a scene.</exception>
        public static GUID Register(Object target)
        {
            Object guidTarget = GetSceneGuidTarget(target);
            RequirePlayMode();

            List<GUID> existing = GuidLookup.GetGuids(guidTarget);
            if (existing != null)
            {
                return existing[0];
            }

            GUID guid = GuidLookup.NewGuid();
            GuidLookup.TryRegister(guid, guidTarget);
            return guid;
        }

        /// <summary>
        ///     Unregisters a <paramref name="guid" /> and triggers its <c>onUnregistered</c> callbacks if it no longer
        ///     resolves to the same object. Can only unregister GUIDs that don't belong to a scene registry
        ///     (such as those created at runtime).
        ///     Play Mode and players only.
        /// </summary>
        /// <returns>False if the GUID wasn't registered from code or kept.</returns>
        public static bool Unregister(GUID guid)
        {
            RequirePlayMode();
            return GuidLookup.Unregister(guid);
        }

        /// <summary>
        ///     Code can only register GUIDs at runtime. In Edit Mode, GUIDs are created in the Editor and saved in registries.
        /// </summary>
        private static void RequirePlayMode()
        {
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException(
                    "GUIDs can be registered and unregistered from code only in Play Mode and in players.");
            }
        }

        private static Object GetSceneGuidTarget(Object target)
        {
            if (target is null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            if (!SceneObjects.GetGuidTarget(target, out Object guidTarget, out GameObject go))
            {
                throw new ArgumentException("Only live GameObjects and components can have GUIDs.", nameof(target));
            }

            if (!go.scene.IsValid())
            {
                throw new ArgumentException("Only objects in a scene can have GUIDs, not assets.", nameof(target));
            }

            return guidTarget;
        }

        private static T As<T>(Object target) where T : Object
        {
            if (target is T result)
            {
                return result;
            }

            return target is GameObject go && go ? go.transform as T : null;
        }

        private static Object As(Object target, Type type)
        {
            if (type.IsInstanceOfType(target))
            {
                return target;
            }

            return target is GameObject go && go && type.IsInstanceOfType(go.transform) ? go.transform : null;
        }
    }
}
