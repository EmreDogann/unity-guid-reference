using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Delays Unity's check for references between scenes when objects are dropped into another scene in the
    ///     Hierarchy. Unity would otherwise warn about registry entries that
    ///     <see cref="GuidRegistryUtility.MoveStrayEntries" /> is about to move.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class GuidHierarchyDrop
    {
        private static readonly EditorDeferred DeferredCheck = new EditorDeferred(CheckScenes);

        // These are the objects of the last drop, with the scenes that they were in before it.
        private static (GameObject Object, Scene Scene)[] _dropped;

        static GuidHierarchyDrop()
        {
            DragAndDrop.AddDropHandlerV2(OnHierarchyDrop);
        }

        private static DragAndDropVisualMode OnHierarchyDrop(EntityId target, HierarchyDropFlags flags, Transform parent, bool perform)
        {
            if (perform && GuidRegistryUtility.IsEditing && EditorSceneManager.preventCrossSceneReferences)
            {
                _dropped = DragAndDrop.objectReferences.OfType<GameObject>().Select(go => (go, go.scene)).ToArray();
                EditorSceneManager.preventCrossSceneReferences = false;
                DeferredCheck.Request();
            }

            return DragAndDropVisualMode.None;
        }

        private static void CheckScenes()
        {
            EditorSceneManager.preventCrossSceneReferences = true;
            var changed = new HashSet<Scene>();
            foreach ((GameObject go, Scene scene) in _dropped)
            {
                if (go && go.scene != scene && scene.isLoaded)
                {
                    changed.Add(scene);
                    changed.Add(go.scene);
                }
            }

            _dropped = null;
            foreach (Scene scene in changed)
            {
                EditorSceneManager.DetectCrossSceneReferences(scene);
            }
        }
    }
}
