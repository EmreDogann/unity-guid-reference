using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>Contains helpers for the objects that can have a GUID, which are GameObjects and components.</summary>
    internal static class SceneObjects
    {
        /// <summary>
        ///     Finds the object that has the GUID of <paramref name="obj" />, and the GameObject that it belongs to. A
        ///     Transform has no GUID of its own and shares the one of its GameObject.
        /// </summary>
        internal static bool TryGetGuidTarget(Object obj, out Object target, out GameObject go)
        {
            switch (obj)
            {
                case Transform transform when transform:
                    go = transform.gameObject;
                    target = go;
                    return true;
                case GameObject gameObject when gameObject:
                    go = gameObject;
                    target = go;
                    return true;
                case Component component when component:
                    go = component.gameObject;
                    target = component;
                    return true;
                default:
                    go = null;
                    target = null;
                    return false;
            }
        }

        internal static bool TryGetScene(Object target, out Scene scene)
        {
            if (!TryGetGuidTarget(target, out _, out GameObject go))
            {
                scene = default;
                return false;
            }

            scene = go.scene;
            return true;
        }

        /// <summary>
        ///     Returns <paramref name="target" /> as a <paramref name="type" />, or null if it has another type. A
        ///     GameObject can also be returned as its Transform, because the two share a GUID.
        /// </summary>
        internal static Object CastTarget(Object target, Type type)
        {
            if (type.IsInstanceOfType(target))
            {
                return target;
            }

            return target is GameObject go && go && type.IsInstanceOfType(go.transform) ? go.transform : null;
        }
    }
}
