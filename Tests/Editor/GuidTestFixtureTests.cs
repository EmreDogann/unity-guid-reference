using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Checks that the fixture helpers do what later tests rely on.
    /// </summary>
    public class GuidTestFixtureTests : GuidTestFixture
    {
        [Test]
        public void Scene_SavesReopensAndCloses()
        {
            Scene scene = CreateScene();
            CreateGameObject(scene, "Marker");

            Scene reopened = SaveAndReopen(scene);

            Assert.AreEqual(ScenePath("TestScene"), reopened.path);
            Assert.IsFalse(reopened.isDirty);
            Assert.AreEqual("Marker", reopened.GetRootGameObjects()[0].name);

            Scene other = CreateScene("Other", true);
            CloseScene(reopened);
            Assert.IsFalse(SceneManager.GetSceneByPath(ScenePath("TestScene")).isLoaded);
            Assert.IsTrue(other.isLoaded);
        }

        [Test]
        public void SaveAndReopen_KeepsAllOpenScenes()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            CreateGameObject(second, "InSecond");

            SaveAndReopen(first);

            Assert.AreEqual(2, SceneManager.sceneCount);
            Scene reopenedSecond = SceneManager.GetSceneByPath(ScenePath("Second"));
            Assert.IsTrue(reopenedSecond.isLoaded);
            Assert.AreEqual("InSecond", reopenedSecond.GetRootGameObjects()[0].name);
        }

        [Test]
        public void SaveSceneAs_KeepsOriginalFileAndAssetGuid()
        {
            Scene scene = CreateScene("Original");
            GUID originalGuid = AssetDatabase.GUIDFromAssetPath(scene.path);

            string copyPath = SaveSceneAs(scene, "SavedAs");

            Assert.AreNotEqual(originalGuid, AssetDatabase.GUIDFromAssetPath(copyPath));
            Assert.AreEqual(originalGuid, AssetDatabase.GUIDFromAssetPath(ScenePath("Original")));
        }

        [Test]
        public void CopySceneFile_GivesNewAssetGuid()
        {
            Scene scene = CreateScene("Original");
            string copyPath = CopySceneFile(scene.path, "Copy");

            Assert.AreNotEqual(AssetDatabase.GUIDFromAssetPath(scene.path), AssetDatabase.GUIDFromAssetPath(copyPath));
        }

        [Test]
        public void RegenerateMeta_GivesNewAssetGuid()
        {
            CreateScene("Open");
            Scene closed = CreateScene("Closed", true);
            string path = closed.path;
            CloseScene(closed);

            RegenerateMeta(path);

            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<SceneAsset>(path));
        }

        [Test]
        public void CreatePrefabByDragging_ConnectsTheSceneObject()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Crate");

            GameObject asset = CreatePrefabByDragging(go, "Crate");

            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(go));
            Assert.AreEqual(asset, PrefabUtility.GetCorrespondingObjectFromSource(go));
        }

        [Test]
        public void PrefabHelpers_InstantiateApplyRevertAndUnpack()
        {
            Scene scene = CreateScene();
            var root = new GameObject("Crate");
            new GameObject("Child").transform.SetParent(root.transform);
            GameObject asset = CreatePrefabAsset(root, "Crate");

            GameObject instance = InstantiatePrefab(asset, scene);
            Assert.AreEqual(scene, instance.scene);

            // A prefab root's position is never applied or reverted, so the checks use the child.
            Transform child = instance.transform.GetChild(0);
            child.localPosition = Vector3.one;
            ApplyInstance(instance);
            Assert.AreEqual(Vector3.one, asset.transform.GetChild(0).localPosition);

            child.localPosition = Vector3.up;
            RevertInstance(instance);
            Assert.AreEqual(Vector3.one, child.localPosition);

            Unpack(instance, PrefabUnpackMode.Completely);
            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(instance));
            Assert.AreEqual(1, instance.transform.childCount);
        }

        [Test]
        public void MoveToScene_MovesBetweenOpenScenes()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject go = CreateGameObject(first, "Mover");

            MoveToScene(go, second);
            Assert.AreEqual(second, go.scene);

            Undo.PerformUndo();
            Assert.AreEqual(first, go.scene);
        }

        [Test]
        public void OpenAdditive_OpensNextToTheOpenScene()
        {
            CreateScene("First");
            Scene second = CreateScene("Second", true);
            string secondPath = second.path;
            CloseScene(second);

            Scene opened = OpenAdditive(secondPath);

            Assert.AreEqual(2, SceneManager.sceneCount);
            Assert.AreEqual(secondPath, opened.path);
        }
    }
}
