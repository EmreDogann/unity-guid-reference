using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     GameObjects and components: the scene objects a GUID can belong to.
    /// </summary>
    internal static class SceneObjects
    {
        /// <summary>
        ///     <paramref name="target" /> is the object its GUID belongs to.
        ///     <paramref name="go" /> is the GameObject that holds the target.
        /// </summary>
        internal static bool GetGuidTarget(Object obj, out Object target, out GameObject go)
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
            if (!GetGuidTarget(target, out _, out GameObject go))
            {
                scene = default;
                return false;
            }

            scene = go.scene;
            return true;
        }

        /// <summary>
        ///     <paramref name="target" /> as a <paramref name="type" />, or its Transform if it's a GameObject and a
        ///     Transform is asked for, otherwise null.
        /// </summary>
        internal static Object As(Object target, Type type)
        {
            if (type.IsInstanceOfType(target))
            {
                return target;
            }

            return target is GameObject go && go && type.IsInstanceOfType(go.transform) ? go.transform : null;
        }
    }
}
