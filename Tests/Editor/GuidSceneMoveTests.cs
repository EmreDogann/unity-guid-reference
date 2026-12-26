using System.Collections;
using System.Reflection;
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
    ///     Tests that an object keeps its GUIDs when it is moved to another scene in the Editor. Unity reports the move
    ///     on the next update, so these tests wait for a frame after each move.
    /// </summary>
    public class GuidSceneMoveTests : GuidTestFixture
    {
        [UnityTest]
        public IEnumerator MovedTarget_TakesItsGuidsAlong_InTheMovesUndoStep()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject mover = CreateGameObject(first, "Mover");
            var collider = mover.AddComponent<BoxCollider>();
            GameObject child = CreateGameObject(first, "Child");
            child.transform.SetParent(mover.transform);
            GUID guid = CreateGuid(mover);
            GUID colliderGuid = CreateGuid(collider);
            GUID childGuid = CreateGuid(child);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            MoveToScene(mover, second);
            yield return null;

            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(first).entries);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover));
            CollectionAssert.AreEqual(new[] { colliderGuid }, GuidUtility.GetGuids(collider));
            CollectionAssert.AreEqual(new[] { childGuid }, GuidUtility.GetGuids(child));
            Assert.AreSame(mover, GuidManager.ResolveGuid(guid));

            Undo.PerformUndo();
            yield return null;
            Assert.AreEqual(first, mover.scene);
            Assert.AreEqual(3, GuidRegistryUtility.FindRegistry(first).entries.Count, "One Undo didn't undo both.");
            Assert.IsNull(GuidRegistryUtility.FindRegistry(second), "Undo kept the registry the move created.");

            Undo.PerformRedo();
            yield return null;
            Assert.AreEqual(3, GuidRegistryUtility.FindRegistry(second).entries.Count, "Redo didn't move the GUIDs.");

            // If the entry was still in the first scene's registry, saving would log a warning about a reference
            // between scenes.
            Scene reopened = SaveAndReopen(second);
            LogAssert.NoUnexpectedReceived();
            GameObject reopenedMover = FindRoot(reopened, "Mover");
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(reopenedMover));
            Assert.AreSame(reopenedMover, GuidManager.ResolveGuid(guid));
        }

        [UnityTest]
        public IEnumerator HierarchyDrop_AcrossScenes_LogsNoCrossSceneWarning_AndMovesTheGuids()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject mover = CreateGameObject(first, "Mover");
            GameObject child = CreateGameObject(first, "Child");
            child.transform.SetParent(mover.transform);
            GameObject anchor = CreateGameObject(second, "Anchor");
            GUID guid = CreateGuid(mover);
            GUID childGuid = CreateGuid(child);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            var warnings = 0;
            Application.LogCallback count = (message, _, _) => warnings += message.Contains("Cross scene reference") ? 1 : 0;
            Application.logMessageReceived += count;
            try
            {
                DropInHierarchy(mover, anchor);
                Assert.AreEqual(second, mover.scene, "The drop didn't move the object.");
                yield return null;
                yield return null;
            }
            finally
            {
                Application.logMessageReceived -= count;
            }

            Assert.AreEqual(0, warnings, "Unity found the registry referencing the dropped object.");
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(first).entries);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover));
            CollectionAssert.AreEqual(new[] { childGuid }, GuidUtility.GetGuids(child));

            Undo.PerformUndo();
            yield return null;
            Assert.AreEqual(first, mover.scene);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover), "Undo didn't bring back the entry.");
            CollectionAssert.AreEqual(new[] { childGuid }, GuidUtility.GetGuids(child));
        }

        [UnityTest]
        public IEnumerator HierarchyDrop_AcrossScenes_StillWarnsAboutOtherReferences([Values] bool withGuid)
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject mover = CreateGameObject(first, "Mover");
            GameObject anchor = CreateGameObject(second, "Anchor");
            CreateGameObject(first, "Joint").AddComponent<FixedJoint>().connectedBody = mover.AddComponent<Rigidbody>();
            if (withGuid)
            {
                CreateGuid(mover);
            }

            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            var warnings = 0;
            Application.LogCallback count = (message, _, _) => warnings += message.Contains("Cross scene reference") ? 1 : 0;
            Application.logMessageReceived += count;
            try
            {
                DropInHierarchy(mover, anchor);
                yield return null;
                yield return null;
            }
            finally
            {
                Application.logMessageReceived -= count;
            }

            Assert.AreEqual(second, mover.scene, "The drop didn't move the object.");
            Assert.AreEqual(1, warnings, "Only the joint's reference should be reported.");
            Assert.IsTrue(EditorSceneManager.preventCrossSceneReferences, "Unity's check is still off.");
        }

        [UnityTest]
        public IEnumerator HierarchyDrop_WithinAScene_LeavesTheEntriesAsTheyWere()
        {
            Scene scene = CreateScene("First");
            GameObject mover = CreateGameObject(scene, "Mover");
            GameObject anchor = CreateGameObject(scene, "Anchor");
            GUID guid = CreateGuid(mover);

            DropInHierarchy(mover, anchor);
            Assert.AreEqual(anchor.transform, mover.transform.parent, "The drop didn't reparent the object.");
            Assert.AreSame(mover, GuidRegistryUtility.FindRegistry(scene).entries[0].target, "The drop changed the entry.");
            yield return null;
            yield return null;

            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover));
            Assert.AreSame(mover, GuidRegistryUtility.FindRegistry(scene).entries[0].target);
        }

        /// <summary>Drops an object onto another one in the same way as the Hierarchy window.</summary>
        private static void DropInHierarchy(GameObject dragged, GameObject target)
        {
            MethodInfo drop = typeof(DragAndDrop).GetMethod("DropOnHierarchyWindow", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(drop, "DragAndDrop.DropOnHierarchyWindow is gone.");
            Undo.IncrementCurrentGroup();
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.objectReferences = new Object[] { dragged };
            drop.Invoke(null, new object[] { target.GetEntityId(), HierarchyDropFlags.DropUpon, null, true });
        }

        /// <summary>
        ///     No GUIDs can be created in an untitled scene. However, it can take the GUIDs of objects that are moved
        ///     into it, and keeps them when it is saved for the first time.
        /// </summary>
        [UnityTest]
        public IEnumerator ReparentedIntoAnUntitledScene_TakesItsGuids_AndKeepsThemWhenSaved()
        {
            Scene first = CreateScene("First");
            Scene untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            GameObject parent = CreateGameObject(untitled, "Parent");
            GameObject mover = CreateGameObject(first, "Mover");
            GUID guid = CreateGuid(mover);

            Undo.SetTransformParent(mover.transform, parent.transform, "Reparent Mover");
            yield return null;

            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(first).entries);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover));

            SaveSceneAs(untitled, "Second");
            Scene reopened = SaveAndReopen(untitled);
            GameObject reopenedMover = FindRoot(reopened, "Parent").transform.GetChild(0).gameObject;
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(reopenedMover));
        }

        [UnityTest]
        public IEnumerator MovedTarget_TakesAnOrphansPlace_ButNotAnotherObjectsGuid()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject freed = CreateGameObject(first, "Freed");
            GameObject blocked = CreateGameObject(first, "Blocked");
            GUID freedGuid = CreateGuid(freed);
            GUID blockedGuid = CreateGuid(blocked);
            GuidRegistry secondRegistry = GuidRegistryUtility.GetOrCreateRegistry(second);
            AddOrphanEntry(secondRegistry, freedGuid);
            GameObject holder = CreateGameObject(second, "Holder");
            GuidRegistryUtility.AddEntry(secondRegistry, blockedGuid, holder);

            MoveToScene(freed, second);
            MoveToScene(blocked, second);
            LogAssert.Expect(LogType.Warning,
                new Regex("'Blocked' moved to scene 'Second', where 'Holder' is already the target of the same references.* delete the other one, then save"));
            yield return null;

            Assert.AreEqual(2, secondRegistry.entries.Count, "The orphan wasn't replaced.");
            Assert.AreEqual(freed, GetEntry(second, freedGuid).target);
            Assert.AreEqual(holder, GetEntry(second, blockedGuid).target);
            Assert.AreEqual(blocked, GetEntry(first, blockedGuid).target, "The blocked GUID didn't stay behind.");

            Assert.AreSame(blocked, GuidManager.ResolveGuid(blockedGuid));
            Assert.IsFalse(GuidUtility.RemoveGuid(blocked, blockedGuid));
            Assert.AreEqual(holder, GetEntry(second, blockedGuid).target, "Removing the moved object's GUID removed the holder's.");

            // The warning tells the user to delete the object that already has the GUID.
            Undo.DestroyObjectImmediate(holder);
            yield return null;
            Scene reopened = SaveAndReopen(second);
            GameObject kept = FindRoot(reopened, "Blocked");
            Assert.AreEqual(kept, GetEntry(reopened, blockedGuid).target);
            Assert.AreSame(kept, GuidManager.ResolveGuid(blockedGuid));
        }

        /// <summary>
        ///     Unity doesn't report this move, so the GUID has to be moved when either of the two scenes is saved.
        /// </summary>
        [Test]
        public void MoveFromCodeWithoutUndo_TakesTheGuidAlong_WhenEitherSceneIsSaved([Values("First", "Second")] string saved)
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject mover = CreateGameObject(first, "Mover");
            GUID guid = CreateGuid(mover);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            SceneManager.MoveGameObjectToScene(mover, second);

            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetSceneByPath(ScenePath(saved))));

            Assert.AreEqual(mover, GetEntry(second, guid).target);
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(first).entries);
            Scene other = saved == "First" ? second : first;
            Assert.IsTrue(other.isDirty, "The other scene's file has the wrong entries, and nothing says it needs a save.");
            Scene reopened = SaveAndReopen(second);
            Assert.AreSame(FindRoot(reopened, "Mover"), GuidManager.ResolveGuid(guid));
        }
    }
}
