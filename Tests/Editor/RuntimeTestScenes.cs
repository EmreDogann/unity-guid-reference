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
    ///     Creates the scenes that the Play Mode tests load, and adds them to the build settings. Their contents are
    ///     described in <see cref="RuntimeTestData" />.
    /// </summary>
    public class RuntimeTestScenes : IPrebuildSetup, IPostBuildCleanup
    {
        private static readonly string[] ScenePaths = { RuntimeTestData.ScenePath, RuntimeTestData.ReferencedScenePath };

        public void Setup()
        {
            CreateScenes();
            AddToBuildSettings();
        }

        public void Cleanup()
        {
            RemoveFromBuildSettings();
            DeleteScenes();
        }

        internal static void CreateScenes()
        {
            DeleteScenes();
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

            var crateRoot = new GameObject(RuntimeTestData.CrateName);
            new GameObject(RuntimeTestData.LidName).transform.SetParent(crateRoot.transform);
            GameObject crateAsset = PrefabUtility.SaveAsPrefabAsset(crateRoot, RuntimeTestData.CratePrefabPath);
            Object.DestroyImmediate(crateRoot);

            var crate = (GameObject)PrefabUtility.InstantiatePrefab(crateAsset, scene);
            GameObject lid = crate.transform.GetChild(0).gameObject;
            var orphanTarget = new GameObject("Orphan");

            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GuidRegistryUtility.AddEntry(registry, RuntimeTestData.PlainGuid, plain);
            GuidRegistryUtility.AddEntry(registry, RuntimeTestData.ColliderGuid, collider);
            GuidRegistryUtility.AddEntry(registry, RuntimeTestData.InactiveGuid, inactive);
            GuidRegistryUtility.AddEntry(registry, RuntimeTestData.CrateGuid, crate);
            GuidRegistryUtility.AddEntry(registry, RuntimeTestData.LidGuid, lid);
            GuidRegistryUtility.AddEntry(registry, RuntimeTestData.OrphanGuid, orphanTarget);
            Object.DestroyImmediate(orphanTarget);

            var holder = new GameObject(RuntimeTestData.HolderName).AddComponent<GuidReferenceHolder>();
            holder.gameObjectRef = new GuidReference(RuntimeTestData.PlainGuid);
            holder.colliderRef = new GuidReference<BoxCollider>(RuntimeTestData.ColliderGuid);

            EditorSceneManager.SaveScene(scene, RuntimeTestData.ScenePath);
            CreateReferencedScene(holder, crateAsset);
            EditorSceneManager.SaveScene(scene);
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

        private static void CreateReferencedScene(GuidReferenceHolder holder, GameObject crateAsset)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var plain = new GameObject(RuntimeTestData.PlainName);
            SceneManager.MoveGameObjectToScene(plain, scene);
            var collider = plain.AddComponent<BoxCollider>();
            var crate = (GameObject)PrefabUtility.InstantiatePrefab(crateAsset, scene);
            EditorSceneManager.SaveScene(scene, RuntimeTestData.ReferencedScenePath);

            holder.array = new[] { new GuidReference(), new GuidReference() };
            holder.list = new List<GuidReference<BoxCollider>> { new GuidReference<BoxCollider>() };
            GuidTestFixture.AssignReference(holder, "array.Array.data[0]", plain);
            GuidTestFixture.AssignReference(holder, "array.Array.data[1]", crate.transform.GetChild(0).gameObject);
            GuidTestFixture.AssignReference(holder, "list.Array.data[0]", collider);
            GuidTestFixture.DestroyRegistry(scene);
        }

        internal static void DeleteScenes()
        {
            if (AssetDatabase.IsValidFolder(RuntimeTestData.Folder))
            {
                AssetDatabase.DeleteAsset(RuntimeTestData.Folder);
            }
        }

        private static void AddToBuildSettings()
        {
            RemoveFromBuildSettings();
            EditorBuildSettings.scenes = EditorBuildSettings.scenes
                .Concat(ScenePaths.Select(path => new EditorBuildSettingsScene(path, true))).ToArray();
        }

        private static void RemoveFromBuildSettings()
        {
            EditorBuildSettings.scenes =
                EditorBuildSettings.scenes.Where(s => !ScenePaths.Contains(s.path)).ToArray();
        }
    }
}
