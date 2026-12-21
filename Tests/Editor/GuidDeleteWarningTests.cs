using System.Collections;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     The warning after a delete or Remove Component orphans GUIDs (design rule 12). Unity reports the change on
    ///     the next update and the warning shows on the one after, so these tests wait two frames.
    /// </summary>
    public class GuidDeleteWarningTests : GuidTestFixture
    {
        private static void Delete(Object target)
        {
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(target);
        }

        private static IEnumerator WaitForWarning()
        {
            yield return null;
            yield return null;
        }

        [Test]
        public void Message_CountsGuids()
        {
            Assert.AreEqual("1 GUID is now orphaned. References to it won't resolve.", GuidDeleteWarning.GetMessage(1));
            Assert.AreEqual("3 GUIDs are now orphaned. References to them won't resolve.", GuidDeleteWarning.GetMessage(3));
        }

        [UnityTest]
        public IEnumerator Delete_CountsEveryGuidInTheHierarchy()
        {
            Scene scene = CreateScene();
            GameObject parent = CreateGameObject(scene, "Parent");
            GameObject child = CreateGameObject(scene, "Child");
            child.transform.SetParent(parent.transform);
            GUID parentGuid = CreateGuid(parent);
            AddMergedGuid(scene, parent);
            CreateGuid(parent.AddComponent<BoxCollider>());
            CreateGuid(child);
            CreateGameObject(scene, "Bystander").AddComponent<GuidReferenceHolder>();
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            Delete(parent);
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 4 }, DeleteWarnings);
            Assert.IsFalse(GuidManager.IsRegistered(parentGuid), "The deleted object's GUID is still registered.");
            Assert.AreEqual(4, GuidRegistryUtility.TryGetRegistry(scene).entries.Count, "The entries should stay as orphans.");
        }

        [UnityTest]
        public IEnumerator RemoveComponent_WarnsOnlyForAComponentWithAGuid()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            var withGuid = go.AddComponent<BoxCollider>();
            var withoutGuid = go.AddComponent<SphereCollider>();
            CreateGuid(go);
            CreateGuid(withGuid);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            Delete(withoutGuid);
            yield return WaitForWarning();
            CollectionAssert.IsEmpty(DeleteWarnings, "A component with no GUID warned.");

            Delete(withGuid);
            yield return WaitForWarning();
            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
        }

        [UnityTest]
        public IEnumerator Delete_WithoutGuids_DoesntWarn()
        {
            Scene scene = CreateScene();
            CreateGuid(CreateGameObject(scene, "Kept"));
            GameObject doomed = CreateGameObject(scene, "Doomed");
            doomed.AddComponent<BoxCollider>();
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            Delete(doomed);
            yield return WaitForWarning();

            CollectionAssert.IsEmpty(DeleteWarnings);
        }

        /// <summary>The undo event refreshes the registries before the change event counts, so only the delete warns.</summary>
        [UnityTest]
        public IEnumerator RedoOfADelete_DoesntWarn()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GUID guid = CreateGuid(go);

            Delete(go);
            yield return WaitForWarning();
            Undo.PerformUndo();
            yield return WaitForWarning();
            Assert.IsTrue(GuidManager.ResolveGuid(guid), "The undo didn't bring the target back.");
            Undo.PerformRedo();
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            Assert.IsFalse(GuidManager.IsRegistered(guid));
        }

        [UnityTest]
        public IEnumerator UndoButton_BringsTheTargetBack()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            var script = go.AddComponent<GuidReferenceHolder>();
            GUID guid = CreateGuid(script);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            UndoOnDeleteWarning = true;

            Delete(script);
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            var restored = go.GetComponent<GuidReferenceHolder>();
            Assert.IsTrue(restored, "The Undo button didn't undo the delete.");
            Assert.AreSame(restored, GuidManager.ResolveGuid(guid));
            Assert.IsFalse(scene.isDirty, "The undo should leave the scene as saved.");
        }
    }
}
