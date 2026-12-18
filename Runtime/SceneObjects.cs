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
        ///     The GameObject of a GameObject or component. Null for anything else, or for a destroyed object.
        /// </summary>
        internal static GameObject GetGameObject(Object target)
        {
            switch (target)
            {
                case GameObject go when go:
                    return go;
                case Component component when component:
                    return component.gameObject;
                default:
                    return null;
            }
        }

        /// <summary>The scene of a GameObject or component. False for anything else, or for a destroyed object.</summary>
        internal static bool TryGetScene(Object target, out Scene scene)
        {
            GameObject go = GetGameObject(target);
            scene = go ? go.scene : default;
            return go;
        }
    }
}
