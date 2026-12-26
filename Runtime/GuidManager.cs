using System;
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
        ///     Returns the GameObject or component that is registered for <paramref name="guid" />, or null if there is
        ///     none.
        /// </summary>
        public static Object ResolveGuid(GUID guid)
        {
            return GuidLookup.ResolveAs(guid, typeof(Object));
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
            return GuidLookup.ResolveAs(guid, typeof(Object), onUnregistered);
        }

        /// <summary>
        ///     Returns the object that is registered for <paramref name="guid" /> as a <typeparamref name="T" />, or
        ///     null if there is none or if it has another type.
        /// </summary>
        public static T ResolveGuid<T>(GUID guid) where T : Object
        {
            return (T)GuidLookup.ResolveAs(guid, typeof(T));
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
            return (T)GuidLookup.ResolveAs(guid, typeof(T), onUnregistered);
        }

        /// <summary>
        ///     Returns the object that is registered for <paramref name="guid" /> if it is a <paramref name="type" />,
        ///     and null otherwise.
        /// </summary>
        public static Object ResolveGuid(GUID guid, Type type)
        {
            return GuidLookup.ResolveAs(guid, type);
        }

        /// <summary>
        ///     Resolves <paramref name="guid" /> like <see cref="ResolveGuid(GUID, Type)" />. If it resolves to a
        ///     <paramref name="type" />, <paramref name="onUnregistered" /> is triggered once when the GUID stops resolving.
        /// </summary>
        public static Object ResolveGuid(GUID guid, Type type, Action onUnregistered)
        {
            return GuidLookup.ResolveAs(guid, type, onUnregistered);
        }

        /// <summary>
        ///     Stops <paramref name="onUnregistered" /> from being called.
        /// </summary>
        public static void RemoveUnregisteredCallback(GUID guid, Action onUnregistered)
        {
            GuidLookup.RemoveUnregisteredCallback(guid, onUnregistered);
        }

        /// <summary>Checks whether <paramref name="guid" /> is registered.</summary>
        public static bool IsRegistered(GUID guid)
        {
            return GuidLookup.TryResolve(guid, out _);
        }

        /// <summary>
        ///     Finds the main GUID of a GameObject or component. A Transform shares the GUID of its GameObject.
        /// </summary>
        /// <returns>
        ///     False if no GUID resolves to <paramref name="target" />, for example because nothing references it.
        /// </returns>
        public static bool TryGetGuid(Object target, out GUID guid)
        {
            return GuidLookup.TryGetMainGuid(target, out guid);
        }

        /// <summary>
        ///     Registers <paramref name="target" /> for a known <paramref name="guid" />, such as one that was read
        ///     from a save file. The GUID stays registered until a scene unloads after the target was destroyed.
        /// </summary>
        /// <returns>False if the GUID already belongs to another live object.</returns>
        /// <exception cref="ArgumentException">
        ///     The GUID is empty, or the target isn't a GameObject or component in a scene.
        /// </exception>
        /// <exception cref="InvalidOperationException">The method was called in Edit Mode.</exception>
        public static bool Register(GUID guid, Object target)
        {
            if (guid == default)
            {
                throw new ArgumentException("The value is empty.", nameof(guid));
            }

            Object guidTarget = GetGuidTargetOrThrow(target);
            ThrowIfNotPlaying();
            return GuidLookup.TryRegisterRuntimeGuid(guid, guidTarget);
        }

        /// <summary>
        ///     Registers <paramref name="target" />, such as a spawned object, for a new random GUID and returns that
        ///     GUID. If the target already has a GUID, its main GUID is returned instead.
        /// </summary>
        /// <exception cref="ArgumentException">The target isn't a GameObject or component in a scene.</exception>
        /// <exception cref="InvalidOperationException">The method was called in Edit Mode.</exception>
        public static GUID Register(Object target)
        {
            Object guidTarget = GetGuidTargetOrThrow(target);
            ThrowIfNotPlaying();
            if (GuidLookup.TryGetMainGuid(guidTarget, out GUID guid))
            {
                return guid;
            }

            guid = GuidLookup.GenerateUnusedGuid();
            GuidLookup.TryRegisterRuntimeGuid(guid, guidTarget);
            return guid;
        }

        /// <summary>
        ///     Removes a GUID that <see cref="Register(GUID, Object)" /> added, or that an object kept when its scene
        ///     was unloaded. The GUIDs in the registry of a loaded scene can't be removed this way.
        /// </summary>
        /// <returns>False if the GUID wasn't registered from code or kept by an object.</returns>
        /// <exception cref="InvalidOperationException">The method was called in Edit Mode.</exception>
        public static bool Unregister(GUID guid)
        {
            ThrowIfNotPlaying();
            return GuidLookup.UnregisterRuntimeGuid(guid);
        }

        /// <summary>
        ///     In Edit Mode, the Editor creates the GUIDs and saves them with the references, so code must not register
        ///     its own.
        /// </summary>
        private static void ThrowIfNotPlaying()
        {
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException(
                    "Targets of cross scene references can be registered and unregistered from code only in Play Mode and in players.");
            }
        }

        private static Object GetGuidTargetOrThrow(Object target)
        {
            if (target is null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            if (!SceneObjects.TryGetGuidTarget(target, out Object guidTarget, out GameObject go))
            {
                throw new ArgumentException("Cross scene references can only point to live GameObjects and components.", nameof(target));
            }

            if (!go.scene.IsValid())
            {
                throw new ArgumentException("Cross scene references can't point to assets, only to objects in scenes.", nameof(target));
            }

            return guidTarget;
        }
    }
}
