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
        public void SceneHelpers_SaveReopenCloseAndOpen()
        {
            Scene first = CreateScene("First");
            CreateGameObject(first, "Marker");
            Scene second = CreateScene("Second", true);
            CreateGameObject(second, "InSecond");

            Scene reopened = SaveAndReopen(first);

            Assert.AreEqual(ScenePath("First"), reopened.path);
            Assert.IsFalse(reopened.isDirty);
            Assert.AreEqual("Marker", reopened.GetRootGameObjects()[0].name);
            Assert.AreEqual(2, SceneManager.sceneCount, "SaveAndReopen didn't keep every open scene.");
            Scene reopenedSecond = SceneManager.GetSceneByPath(ScenePath("Second"));
            Assert.IsTrue(reopenedSecond.isLoaded);
            Assert.AreEqual("InSecond", reopenedSecond.GetRootGameObjects()[0].name);

            CloseScene(reopenedSecond);
            Assert.IsFalse(SceneManager.GetSceneByPath(ScenePath("Second")).isLoaded);
            Assert.IsTrue(reopened.isLoaded);

            Scene opened = OpenAdditive(ScenePath("Second"));
            Assert.AreEqual(2, SceneManager.sceneCount);
            Assert.AreEqual(ScenePath("Second"), opened.path);
        }

        [Test]
        public void AssetGuidHelpers_GiveNewAssetGuids()
        {
            Scene scene = CreateScene("Original");
            GUID originalGuid = AssetDatabase.GUIDFromAssetPath(scene.path);

            string copyPath = CopySceneFile(scene.path, "Copy");
            Assert.AreNotEqual(originalGuid, AssetDatabase.GUIDFromAssetPath(copyPath), "The copy kept the asset GUID.");

            string savedAsPath = SaveSceneAs(scene, "SavedAs");
            Assert.AreNotEqual(originalGuid, AssetDatabase.GUIDFromAssetPath(savedAsPath), "Save As kept the asset GUID.");
            Assert.AreEqual(originalGuid, AssetDatabase.GUIDFromAssetPath(ScenePath("Original")), "Save As changed the original.");

            // RegenerateMeta checks the new asset GUID itself.
            RegenerateMeta(copyPath);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<SceneAsset>(copyPath));
        }

        [Test]
        public void PrefabHelpers_CreateInstantiateApplyRevertAndUnpack()
        {
            Scene scene = CreateScene();
            GameObject dragged = CreateGameObject(scene, "Dragged");
            GameObject draggedAsset = CreatePrefabByDragging(dragged, "Dragged");
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(dragged));
            Assert.AreEqual(draggedAsset, PrefabUtility.GetCorrespondingObjectFromSource(dragged));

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
    }
}
