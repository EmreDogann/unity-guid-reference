using System.Collections.Generic;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Builds the scene the PlayMode tests load (see <see cref="RuntimeTestData" />) and adds it to the build
    ///     settings.
    /// </summary>
    public class RuntimeTestScenes : IPrebuildSetup, IPostBuildCleanup
    {
        public void Setup()
        {
            Create();
            AddToBuildSettings();
        }

        public void Cleanup()
        {
            RemoveFromBuildSettings();
            Delete();
        }

        internal static void Create()
        {
            Delete();
            AssetDatabase.CreateFolder("Assets", RuntimeTestData.Folder.Substring("Assets/".Length));

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                throw new System.OperationCanceledException("The open scenes have unsaved changes.");
            }

            SceneSetup[] previousSetup = EditorSceneManager.GetSceneManagerSetup();
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var plain = new GameObject(RuntimeTestData.PlainName);
            var collider = plain.AddComponent<BoxCollider>();
            var inactive = new GameObject(RuntimeTestData.InactiveName);
            inactive.SetActive(false);
            var controlMaterial = new Material(Shader.Find("Hidden/InternalErrorShader"));
            AssetDatabase.CreateAsset(controlMaterial, RuntimeTestData.ControlMaterialPath);
            plain.AddComponent<MeshRenderer>().sharedMaterial = controlMaterial;

            var crateRoot = new GameObject(RuntimeTestData.CrateName);
            new GameObject(RuntimeTestData.LidName).transform.SetParent(crateRoot.transform);
            GameObject crateAsset = PrefabUtility.SaveAsPrefabAsset(crateRoot, RuntimeTestData.CratePrefabPath);
            Object.DestroyImmediate(crateRoot);
            var hintRoot = new GameObject("HintOnly");
            GameObject hintAsset = PrefabUtility.SaveAsPrefabAsset(hintRoot, RuntimeTestData.HintPrefabPath);
            Object.DestroyImmediate(hintRoot);

            var crate = (GameObject)PrefabUtility.InstantiatePrefab(crateAsset, scene);
            GameObject lid = crate.transform.GetChild(0).gameObject;
            var orphanTarget = new GameObject("Orphan");

            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GuidRegistryUtility.AddEntry(registry, Parse(RuntimeTestData.PlainGuid), plain);
            GuidRegistryUtility.AddEntry(registry, Parse(RuntimeTestData.ColliderGuid), collider);
            GuidRegistryUtility.AddEntry(registry, Parse(RuntimeTestData.InactiveGuid), inactive);
            GuidRegistryUtility.AddEntry(registry, Parse(RuntimeTestData.CrateGuid), crate);
            GuidRegistryUtility.AddEntry(registry, Parse(RuntimeTestData.LidGuid), lid);
            GuidRegistryUtility.AddEntry(registry, Parse(RuntimeTestData.OrphanGuid), orphanTarget);
            GuidRegistryUtility.SetRebindHint(registry, Parse(RuntimeTestData.CrateGuid), crate, hintAsset);
            Object.DestroyImmediate(orphanTarget);

            EditorSceneManager.SaveScene(scene, RuntimeTestData.ScenePath);
            Undo.ClearAll();

            if (previousSetup.Length > 0 && previousSetup.All(s => !string.IsNullOrEmpty(s.path)))
            {
                EditorSceneManager.RestoreSceneManagerSetup(previousSetup);
            }
            else
            {
                EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            }
        }

        internal static void Delete()
        {
            if (AssetDatabase.IsValidFolder(RuntimeTestData.Folder))
            {
                AssetDatabase.DeleteAsset(RuntimeTestData.Folder);
            }
        }

        private static void AddToBuildSettings()
        {
            List<EditorBuildSettingsScene> scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.All(s => s.path != RuntimeTestData.ScenePath))
            {
                scenes.Add(new EditorBuildSettingsScene(RuntimeTestData.ScenePath, true));
                EditorBuildSettings.scenes = scenes.ToArray();
            }
        }

        private static void RemoveFromBuildSettings()
        {
            EditorBuildSettings.scenes =
                EditorBuildSettings.scenes.Where(s => s.path != RuntimeTestData.ScenePath).ToArray();
        }

        private static GUID Parse(string guid)
        {
            if (!GUID.TryParse(guid, out GUID parsed))
            {
                throw new System.ArgumentException($"{guid} is not a GUID.");
            }

            return parsed;
        }
    }
}
