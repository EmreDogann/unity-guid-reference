using System.Collections;
using System.Text.RegularExpressions;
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
    ///     Tests the warning after deleting an object or a component leaves orphans. Unity reports the change on the
    ///     next update and the warning is shown on the one after, so these tests wait for two frames.
    /// </summary>
    public class GuidDeleteWarningTests : GuidTestFixture
    {
        private static void DeleteWithUndo(Object target)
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
        public void Message_CountsDeletedObjects()
        {
            Assert.AreEqual("1 deleted object may still be used by cross scene references. They won't work any more.", GuidDeleteWarning.GetOrphanedMessage(1));
            Assert.AreEqual("3 deleted objects may still be used by cross scene references. They won't work any more.", GuidDeleteWarning.GetOrphanedMessage(3));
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

            DeleteWithUndo(parent);
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 4 }, DeleteWarnings);
            Assert.IsFalse(GuidManager.IsRegistered(parentGuid), "The deleted object's GUID is still registered.");
            Assert.AreEqual(4, GuidRegistryUtility.FindRegistry(scene).entries.Count, "The entries should stay as orphans.");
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

            DeleteWithUndo(withoutGuid);
            yield return WaitForWarning();
            CollectionAssert.IsEmpty(DeleteWarnings, "A component with no GUID warned.");

            DeleteWithUndo(withGuid);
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

            DeleteWithUndo(doomed);
            yield return WaitForWarning();

            CollectionAssert.IsEmpty(DeleteWarnings);
        }

        /// <summary>
        ///     This deletes the object in the same way as the Hierarchy window, because that decides which Undo group
        ///     the deletion is in.
        /// </summary>
        [UnityTest]
        public IEnumerator UndoButton_UndoesAHierarchyDelete()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GUID guid = CreateGuid(go);
            Undo.IncrementCurrentGroup();
            UndoOnDeleteWarning = true;

            Selection.activeGameObject = go;
            Unsupported.DeleteGameObjectSelection();
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            Assert.AreEqual(FindRoot(scene, "Target"), GuidManager.ResolveGuid(guid));
        }

        [UnityTest]
        public IEnumerator UndoButton_LeavesALaterActionAlone()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GameObject other = CreateGameObject(scene, "Other");
            CreateGuid(go);
            UndoOnDeleteWarning = true;

            // The orphans are counted on this update, but the warning is only shown on the next one.
            DeleteWithUndo(go);
            GuidDeleteWarning.QueueWarning(GuidRegistryUtility.RebuildOutdatedIndexes());
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(other.transform, "Move");
            other.transform.position = Vector3.one;
            Undo.FlushUndoRecordObjects();
            LogAssert.Expect(LogType.Log, new Regex("no longer the last action"));
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            Assert.AreEqual(Vector3.one, other.transform.position, "The dialog undid the later action.");
            Assert.IsFalse(go);
        }

        /// <summary>
        ///     A redo updates the registries before Unity reports the deletion, so there is nothing left to warn about.
        /// </summary>
        [UnityTest]
        public IEnumerator RedoOfADelete_DoesntWarn()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GUID guid = CreateGuid(go);

            DeleteWithUndo(go);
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

            DeleteWithUndo(script);
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            var restored = go.GetComponent<GuidReferenceHolder>();
            Assert.IsTrue(restored, "The Undo button didn't undo the delete.");
            Assert.AreSame(restored, GuidManager.ResolveGuid(guid));
            Assert.IsFalse(scene.isDirty, "The undo should leave the scene as saved.");
        }
    }
}
