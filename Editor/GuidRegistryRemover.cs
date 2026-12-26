using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Removes the registries from all scenes. Otherwise, each of these scenes would have a hidden object with a
    ///     missing script after the package is removed from the project.
    /// </summary>
    internal static class GuidRegistryRemover
    {
        private const string Title = "Remove All Registries";
        private const string MenuPath = "Tools/Cross Scene References/" + Title + "...";
        private const string RemovedKey = "GuidRegistryRemover.";

        /// <summary>
        ///     This is the asset GUID of GuidRegistry.cs. Every scene file with a registry depends on this script, even
        ///     if the registry has no entries.
        /// </summary>
        private const string RegistryScript = "1a759b4581450a74bbcc63696f5eb91a";

        [MenuItem(MenuPath, true)]
        private static bool CanRemove()
        {
            return GuidRegistryUtility.IsEditing;
        }

        [MenuItem(MenuPath)]
        private static void AskAndRemoveAll()
        {
            List<string> closedScenes = FindClosedScenes();
            int count = closedScenes.Count + GetOpenScenes().Count(scene => FindRegistries(scene).Any());
            if (count == 0)
            {
                EditorUtility.DisplayDialog(Title, "There are no registries in this project.", "OK");
                return;
            }

            string message = $"{count} scene(s) have a registry. Only remove them if you want to remove the package, because cross scene references " +
                             "to objects that were moved to another scene or became part of a prefab can stop working.\n\n" +
                             "Open scenes aren't saved. The changes to all other scenes can't be undone.";
            if (EditorUtility.DisplayDialog(Title, message, "Remove", "Cancel"))
            {
                RemoveAll(closedScenes);
            }
        }

        /// <summary>Returns the paths of all scenes with a registry that aren't open.</summary>
        internal static List<string> FindClosedScenes()
        {
            string script = AssetDatabase.GUIDToAssetPath(RegistryScript);
            return AssetDatabase.FindAssetGUIDs("t:Scene").Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !SceneManager.GetSceneByPath(path).isLoaded && AssetDatabase.GetDependencies(path, false).Contains(script))
                .ToList();
        }

        /// <summary>
        ///     Removes the registries from the open scenes, which can be undone, and from the given closed scenes, which
        ///     are saved.
        /// </summary>
        internal static void RemoveAll(List<string> closedScenes)
        {
            int removed = RemoveFromOpenScenes();
            string hint = removed > 0 ? " Save the open scenes to keep the change." : "";
            var failed = new List<string>();
            AssetDatabase.MakeEditable(closedScenes.ToArray());
            try
            {
                for (int i = 0; i < closedScenes.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(Title, closedScenes[i], (float)i / closedScenes.Count))
                    {
                        hint += " The other scenes were skipped.";
                        break;
                    }

                    if (TryRemoveFromFile(closedScenes[i]))
                    {
                        removed++;
                    }
                    else
                    {
                        failed.Add(closedScenes[i]);
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Debug.Log($"[Cross Scene References] Removed the registries from {removed} scene(s).{hint}");
            if (failed.Count > 0)
            {
                Debug.LogWarning($"[Cross Scene References] {failed.Count} scene(s) still have a registry, because their files are read-only or " +
                                 $"couldn't be saved:\n{string.Join("\n", failed)}");
            }
        }

        /// <summary>
        ///     Checks whether the scene's registry was removed since the scene was opened, so that saving the scene doesn't
        ///     create it again.
        /// </summary>
        internal static bool HasRemovedRegistry(Scene scene)
        {
            return SessionState.GetBool(RemovedKey + scene.handle, false) && !GuidRegistryUtility.FindRegistry(scene);
        }

        private static int RemoveFromOpenScenes()
        {
            int count = 0;
            foreach (Scene scene in GetOpenScenes())
            {
                List<GuidRegistry> registries = FindRegistries(scene);
                foreach (GuidRegistry registry in registries)
                {
                    Undo.DestroyObjectImmediate(registry.gameObject);
                }

                SessionState.SetBool(RemovedKey + scene.handle, true);
                count += registries.Count > 0 ? 1 : 0;
            }

            Undo.SetCurrentGroupName(Title);

            // Saving a scene would otherwise create a registry again for objects that were moved since they were found.
            ReferencedObjects.ClearFoundObjects();
            return count;
        }

        private static bool TryRemoveFromFile(string path)
        {
            if (!AssetDatabase.IsOpenForEdit(path) || File.GetAttributes(FileUtil.GetPhysicalPath(path)).HasFlag(FileAttributes.ReadOnly))
            {
                return false;
            }

            // The Hierarchy also lists scenes that are unloaded, and they have to stay there.
            bool isListed = SceneManager.GetSceneByPath(path).IsValid();
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            foreach (GuidRegistry registry in FindRegistries(scene))
            {
                Object.DestroyImmediate(registry.gameObject);
            }

            SessionState.SetBool(RemovedKey + scene.handle, true);
            bool saved = EditorSceneManager.SaveScene(scene);
            EditorSceneManager.CloseScene(scene, !isListed);
            return saved;
        }

        private static IEnumerable<Scene> GetOpenScenes()
        {
            return Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(scene => scene.isLoaded);
        }

        /// <summary>Returns all registries in the scene, because a version control merge can leave more than one.</summary>
        private static List<GuidRegistry> FindRegistries(Scene scene)
        {
            return scene.GetRootGameObjects().Select(root => root.GetComponent<GuidRegistry>()).Where(registry => registry).ToList();
        }
    }
}
