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
    ///     Tests the warning after deleting an object or a component that references still need. Unity reports the
    ///     change on the next update and the warning is shown on the one after, so these tests wait for two frames.
    /// </summary>
    public class GuidDeleteWarningTests : GuidTestFixture
    {
        public enum Holder
        {
            Script,
            Asset,
            Prefab
        }

        public enum Removal
        {
            Change,
            Undo,
            DeleteHolder
        }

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
            const string rest = " still used by cross scene references, which won't work any more. You can undo the delete now, " +
                                "or find the references later in Project Auditor and assign them again.";
            Assert.AreEqual("1 deleted object is" + rest, GuidDeleteWarning.GetMessage(1));
            Assert.AreEqual("3 deleted objects are" + rest, GuidDeleteWarning.GetMessage(3));
        }

        /// <summary>
        ///     The registry lists two referenced GUIDs of the parent, its collider is only known from a reference, and
        ///     nothing references the child.
        /// </summary>
        [UnityTest]
        public IEnumerator Delete_CountsEachReferencedObjectOnce()
        {
            Scene scene = CreateScene();
            GameObject parent = CreateGameObject(scene, "Parent");
            GameObject child = CreateGameObject(scene, "Child");
            child.transform.SetParent(parent.transform);
            CreateGuid(child);
            CreateGuid(parent);
            GUID colliderGuid = SaveReferenceAsset("A", parent.AddComponent<BoxCollider>());
            GUID parentGuid = SaveReferenceAsset("B", parent);
            Assert.AreEqual(AddMergedGuid(scene, parent), SaveReferenceAsset("C", parent));
            scene = SaveAndReopen(scene);
            ReferencedObjects.ClearAll();
            yield return WaitForWarning();

            DeleteWithUndo(FindRoot(scene, "Parent"));
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 2 }, DeleteWarnings);
            Assert.IsFalse(GuidManager.ResolveGuid(parentGuid), "The deleted object still resolves.");
            Assert.IsFalse(GuidManager.ResolveGuid(colliderGuid), "The deleted collider still resolves.");
            Assert.AreEqual(3, GuidRegistryUtility.FindRegistry(scene).entries.Count, "The entries should stay as orphans.");
        }

        [UnityTest]
        public IEnumerator RemoveComponent_WarnsOnlyForAReferencedComponent([Values] bool isRegistered)
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            var referenced = go.AddComponent<BoxCollider>();
            var unreferenced = go.AddComponent<SphereCollider>();
            if (isRegistered)
            {
                CreateGuid(referenced);
                CreateGuid(unreferenced);
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            SaveReferenceAsset("A", go);
            SaveReferenceAsset("B", referenced);

            DeleteWithUndo(unreferenced);
            yield return WaitForWarning();
            CollectionAssert.IsEmpty(DeleteWarnings, "A component that nothing references warned.");

            DeleteWithUndo(referenced);
            yield return WaitForWarning();
            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
        }

        /// <summary>
        ///     The files still have the reference if it was saved, so only the objects in memory show that it's gone.
        /// </summary>
        [UnityTest]
        public IEnumerator ReferenceThatIsGone_DoesntWarn([Values] Removal removal, [Values] bool saveReference)
        {
            Scene owner = CreateScene("Owner");
            var holder = CreateGameObject(owner, "Holder").AddComponent<GuidReferenceHolder>();
            Scene targets = CreateScene("Targets", true);
            GameObject target = CreateGameObject(targets, "Target");
            GameObject other = CreateGameObject(targets, "Other");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            Undo.IncrementCurrentGroup();
            AssignReference(holder, "gameObjectRef", target);
            if (saveReference)
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(owner));
            }

            Undo.IncrementCurrentGroup();
            switch (removal)
            {
                case Removal.Change:
                    AssignReference(holder, "gameObjectRef", other);
                    break;
                case Removal.Undo:
                    Undo.PerformUndo();
                    break;
                case Removal.DeleteHolder:
                    Undo.DestroyObjectImmediate(holder);
                    break;
            }

            DeleteWithUndo(target);
            yield return WaitForWarning();
            Assert.IsFalse(target);
            CollectionAssert.IsEmpty(DeleteWarnings);
        }

        /// <summary>
        ///     The reference is changed to another object and back, and neither the scene nor the asset with it is saved.
        /// </summary>
        [UnityTest]
        public IEnumerator UnsavedReference_IsReadFromMemory([Values] Holder kind, [Values] bool saveFirst)
        {
            Scene scene = CreateScene();
            GameObject first = CreateGameObject(scene, "First");
            GameObject second = CreateGameObject(scene, "Second");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Object holder = null;
            switch (kind)
            {
                case Holder.Script:
                    holder = CreateGameObject(CreateScene("Owner", true), "Holder").AddComponent<GuidReferenceHolder>();
                    break;
                case Holder.Asset:
                    holder = ScriptableObject.CreateInstance<GuidReferenceAsset>();
                    AssetDatabase.CreateAsset(holder, AssetPath("A"));
                    break;
                case Holder.Prefab:
                    holder = CreatePrefabAsset(new GameObject("P", typeof(GuidReferenceHolder)), "P").GetComponent<GuidReferenceHolder>();
                    break;
            }

            string path = kind == Holder.Asset ? "reference" : "gameObjectRef";
            AssignReference(holder, path, first);
            if (saveFirst)
            {
                Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
                AssetDatabase.SaveAssets();
            }

            AssignReference(holder, path, second);
            DeleteWithUndo(first);
            yield return WaitForWarning();
            CollectionAssert.IsEmpty(DeleteWarnings, "Nothing references the first object any more.");

            DeleteWithUndo(second);
            yield return WaitForWarning();
            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
        }

        /// <summary>
        ///     Unity deletes the child from the instance when the prefab is saved. The undo wouldn't bring it back, so
        ///     neither this nor the next delete shows a warning.
        /// </summary>
        [UnityTest]
        public IEnumerator ChildDeletedFromThePrefab_DoesntWarn([Values] bool isRegistered)
        {
            Scene scene = CreateScene();
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            GameObject lid = InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), scene).transform.GetChild(0).gameObject;
            GameObject other = CreateGameObject(scene, "Other");
            if (isRegistered)
            {
                CreateGuid(lid);
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            SaveReferenceAsset("A", lid);
            using (var prefab = new PrefabUtility.EditPrefabContentsScope(PrefabPath("Crate")))
            {
                Object.DestroyImmediate(prefab.prefabContentsRoot.transform.GetChild(0).gameObject);
            }

            yield return WaitForWarning();
            Assert.IsFalse(lid);
            DeleteWithUndo(other);
            yield return WaitForWarning();
            CollectionAssert.IsEmpty(DeleteWarnings);
        }

        [UnityTest]
        public IEnumerator RevertThatDeletesAnAddedObject_Warns()
        {
            Scene scene = CreateScene();
            GameObject crate = InstantiatePrefab(CreatePrefabAsset(new GameObject("Crate"), "Crate"), scene);
            GameObject added = CreateGameObject(scene, "Added");
            added.transform.SetParent(crate.transform);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            SaveReferenceAsset("A", added);

            RevertInstance(crate);
            yield return WaitForWarning();
            Assert.IsFalse(added);
            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
        }

        /// <summary>The revert creates a new child with the same fileID, so the reference finds it.</summary>
        [UnityTest]
        public IEnumerator DeleteAndRevertAtOnce_DoesntWarn()
        {
            Scene scene = CreateScene();
            var root = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(root.transform);
            GameObject crate = InstantiatePrefab(CreatePrefabAsset(root, "Crate"), scene);
            GameObject lid = crate.transform.GetChild(0).gameObject;
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GUID guid = SaveReferenceAsset("A", lid);

            DeleteWithUndo(lid);
            RevertInstance(crate);
            yield return WaitForWarning();
            Assert.IsFalse(lid);
            CollectionAssert.IsEmpty(DeleteWarnings);
            Assert.AreEqual(crate.transform.GetChild(0).gameObject, GuidManager.ResolveGuid(guid));
        }

        [UnityTest]
        public IEnumerator ClosedScene_DoesntWarn()
        {
            Scene scene = CreateScene();
            Scene targets = CreateScene("Targets", true);
            SaveReferenceAsset("A", CreateGameObject(targets, "Target"));
            Assert.IsTrue(EditorSceneManager.SaveScene(targets));

            CloseScene(targets);
            DeleteWithUndo(CreateGameObject(scene, "Other"));
            yield return WaitForWarning();
            CollectionAssert.IsEmpty(DeleteWarnings);
        }

        /// <summary>The scan has no threads here, so it only finishes if something waits for it.</summary>
        [UnityTest]
        public IEnumerator Delete_DuringTheScan_CountsTheKnownReferences_WithoutWaiting()
        {
            Scene scene = CreateScene();
            GameObject saved = CreateGameObject(scene, "Saved");
            GameObject unsaved = CreateGameObject(scene, "Unsaved");
            var holder = CreateGameObject(scene, "Holder").AddComponent<GuidReferenceHolder>();
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            SaveReferenceAsset("A", saved);
            AssignReference(holder, "gameObjectRef", unsaved);
            GuidReferenceIndex.StartBackgroundScan(0);
            ReferencedObjects.ClearSavedTargets();

            DeleteWithUndo(saved);
            DeleteWithUndo(unsaved);
            yield return WaitForWarning();

            Assert.IsNotNull(GuidReferenceIndex.BackgroundScan, "The delete waited for the scan.");
            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            Assert.IsNotNull(GuidReferenceIndex.Current);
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
            GUID guid = SaveReferenceAsset("A", go);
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
            SaveReferenceAsset("A", go);
            UndoOnDeleteWarning = true;

            // The deleted objects are counted on this update, but the warning is only shown on the next one.
            DeleteWithUndo(go);
            GuidRegistryUtility.RemoveDeletedObjects();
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
        ///     A redo updates the lookup before Unity reports the deletion, so there is nothing left to warn about.
        /// </summary>
        [UnityTest]
        public IEnumerator RedoOfADelete_DoesntWarn([Values] bool isRegistered)
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GUID guid = SaveReferenceAsset("A", go);
            if (isRegistered)
            {
                CreateGuid(go);
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            DeleteWithUndo(go);
            yield return WaitForWarning();
            Undo.PerformUndo();
            yield return WaitForWarning();
            Assert.IsTrue(GuidManager.ResolveGuid(guid), "The undo didn't bring the target back.");
            Undo.PerformRedo();
            yield return WaitForWarning();

            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings);
            Assert.IsFalse(GuidManager.ResolveGuid(guid));
        }

        [UnityTest]
        public IEnumerator UndoButton_BringsTheTargetBack()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            var script = go.AddComponent<GuidReferenceHolder>();
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GUID guid = SaveReferenceAsset("A", script);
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
