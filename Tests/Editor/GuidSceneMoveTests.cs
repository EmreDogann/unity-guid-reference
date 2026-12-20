using System.Collections;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     A GUID target moved to another scene in the Editor takes its GUIDs to that scene's registry. Unity reports the
    ///     move on the next update, so these tests wait a frame after each move.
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

            CollectionAssert.IsEmpty(GuidRegistryUtility.TryGetRegistry(first).Entries);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover));
            CollectionAssert.AreEqual(new[] { colliderGuid }, GuidUtility.GetGuids(collider));
            CollectionAssert.AreEqual(new[] { childGuid }, GuidUtility.GetGuids(child));
            Assert.AreSame(mover, GuidManager.ResolveGuid(guid));

            Undo.PerformUndo();
            yield return null;
            Assert.AreEqual(first, mover.scene);
            Assert.AreEqual(3, GuidRegistryUtility.TryGetRegistry(first).Entries.Count, "One Undo didn't undo both.");
            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(second), "Undo kept the registry the move created.");

            Undo.PerformRedo();
            yield return null;
            Assert.AreEqual(3, GuidRegistryUtility.TryGetRegistry(second).Entries.Count, "Redo didn't move the GUIDs.");

            // Saving warns about any cross-scene reference left in the first scene's registry.
            Scene reopened = SaveAndReopen(second);
            LogAssert.NoUnexpectedReceived();
            GameObject reopenedMover = FindRoot(reopened, "Mover");
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(reopenedMover));
            Assert.AreSame(reopenedMover, GuidManager.ResolveGuid(guid));
        }

        /// <summary>An untitled scene can't create GUIDs, but it can take moved ones and keep them when first saved.</summary>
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

            CollectionAssert.IsEmpty(GuidRegistryUtility.TryGetRegistry(first).Entries);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(mover));
            Assert.AreEqual("Parent/Mover", GetEntry(untitled, guid).label, "The label has the new hierarchy path.");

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
            AddOrphan(secondRegistry, freedGuid);
            GameObject holder = CreateGameObject(second, "Holder");
            GuidRegistryUtility.AddEntry(secondRegistry, blockedGuid, holder);

            MoveToScene(freed, second);
            MoveToScene(blocked, second);
            LogAssert.Expect(LogType.Warning,
                new Regex(@"'Blocked' moved to scene 'Second', which already uses its GUID .* stays in scene 'First'"));
            yield return null;

            Assert.AreEqual(2, secondRegistry.Entries.Count, "The orphan wasn't replaced.");
            Assert.AreEqual(freed, GetEntry(second, freedGuid).target);
            Assert.AreEqual(holder, GetEntry(second, blockedGuid).target);
            Assert.AreEqual(blocked, GetEntry(first, blockedGuid).target, "The blocked GUID didn't stay behind.");
        }
    }
}
