using System.Collections;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Components marked with <see cref="RequiresGuidAttribute" /> get GUIDs without a reference.</summary>
    public class RequiresGuidTests : GuidTestFixture
    {
        private class Subclass : RequiresGuidOnGameObject
        {
        }

        [Test]
        public void IsRequired_FollowsTheAttribute_AndItsSubclasses()
        {
            Assert.IsTrue(GuidRequirements.IsRequired(typeof(RequiresGuidComponent), out bool onGameObject));
            Assert.IsFalse(onGameObject);
            Assert.IsTrue(GuidRequirements.IsRequired(typeof(Subclass), out onGameObject));
            Assert.IsTrue(onGameObject);
            Assert.IsFalse(GuidRequirements.IsRequired(typeof(BoxCollider), out _));
            Assert.IsFalse(GuidRequirements.IsRequired(null, out _));
        }

        [UnityTest]
        public IEnumerator AddingAMarkedComponent_CreatesItsGuid_InTheSameUndoStep()
        {
            Scene scene = CreateScene();
            GameObject chest = CreateGameObject(scene, "Chest");
            Undo.IncrementCurrentGroup();
            var component = Undo.AddComponent<RequiresGuidComponent>(chest);
            yield return null;

            Assert.IsTrue(GuidUtility.HasGuid(component), "The component got no GUID.");
            Assert.IsFalse(GuidUtility.HasGuid(chest), "The GameObject got the component's GUID.");

            Undo.PerformUndo();
            Assert.IsFalse(chest.TryGetComponent(out RequiresGuidComponent _), "The undo didn't remove the component.");
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            Assert.IsTrue(!registry || registry.entries.Count == 0, "The undo left the GUID.");

            Undo.PerformRedo();
            Assert.IsTrue(GuidUtility.HasGuid(chest.GetComponent<RequiresGuidComponent>()), "The redo lost the GUID.");
        }

        /// <summary>The marked component gets the removed one's fileID, but not its GUID.</summary>
        [UnityTest]
        public IEnumerator AddingAMarkedComponent_InPlaceOfAnother_DoesNotTakeItsGuid()
        {
            Scene scene = CreateScene();
            GameObject chest = CreateGameObject(scene, "Chest");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            var removed = Undo.AddComponent<BoxCollider>(chest);
            GUID guid = CreateGuid(removed);
            Undo.DestroyObjectImmediate(removed);

            var component = Undo.AddComponent<RequiresGuidComponent>(chest);
            yield return null;

            Assert.AreEqual(guid, GuidUtility.ComputeHash(component, 0), "Unity gave the new component another fileID.");
            Assert.IsTrue(GuidUtility.TryGetMainGuid(component, out GUID created));
            Assert.AreNotEqual(guid, created);
            Assert.IsFalse(GuidManager.ResolveGuid(guid), "The removed component's GUID resolves.");
        }

        [UnityTest]
        public IEnumerator OnGameObject_GivesTheGameObjectTheGuid()
        {
            Scene scene = CreateScene();
            GameObject door = CreateGameObject(scene, "Door");
            var component = Undo.AddComponent<RequiresGuidOnGameObject>(door);
            Undo.AddComponent<RequiresGuidComponent>(door);
            yield return null;

            Assert.IsTrue(GuidUtility.HasGuid(door));
            Assert.IsFalse(GuidUtility.HasGuid(component));
            Assert.AreEqual(1, GuidUtility.GetGuids(door).Count, "Two marked components gave the GameObject two GUIDs.");
        }

        [UnityTest]
        public IEnumerator PrefabInstances_EachGetTheirOwnGuid()
        {
            Scene scene = CreateScene();
            var root = new GameObject("Crate");
            root.AddComponent<RequiresGuidComponent>();
            GameObject prefab = CreatePrefabAsset(root, "Crate");

            var first = InstantiatePrefab(prefab, scene).GetComponent<RequiresGuidComponent>();
            var second = InstantiatePrefab(prefab, scene).GetComponent<RequiresGuidComponent>();
            yield return null;

            Assert.IsTrue(GuidUtility.TryGetMainGuid(first, out GUID firstGuid));
            Assert.IsTrue(GuidUtility.TryGetMainGuid(second, out GUID secondGuid));
            Assert.AreNotEqual(firstGuid, secondGuid);
            Assert.IsFalse(GuidUtility.HasGuid(prefab.GetComponent<RequiresGuidComponent>()), "The prefab asset got a GUID.");
        }

        [UnityTest]
        public IEnumerator Saving_CreatesTheGuidsStillMissing()
        {
            Scene scene = CreateScene();
            var component = Undo.AddComponent<RequiresGuidComponent>(CreateGameObject(scene, "Chest"));
            yield return null;
            Assert.IsTrue(GuidUtility.TryGetMainGuid(component, out GUID guid));
            Assert.IsTrue(GuidUtility.RemoveGuid(component, guid));

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            Assert.IsTrue(GuidUtility.TryGetMainGuid(component, out GUID created), "Saving didn't create the GUID.");
            Assert.AreEqual(guid, created, "The GUID isn't the object's own hash.");
            Assert.IsFalse(scene.isDirty, "The GUID wasn't saved with the scene.");
        }

        [UnityTest]
        public IEnumerator UntitledScene_GetsTheGuids_OnItsFirstSave()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var component = Undo.AddComponent<RequiresGuidComponent>(CreateGameObject(scene, "Chest"));
            yield return null;
            Assert.IsFalse(GuidUtility.HasGuid(component), "An untitled scene has no asset GUID to hash from.");

            Assert.IsTrue(EditorSceneManager.SaveScene(scene, ScenePath("Untitled")));
            yield return null;
            yield return null;

            Assert.IsTrue(GuidUtility.HasGuid(component), "The first save didn't create the GUID.");
            Assert.IsFalse(scene.isDirty, "The GUID wasn't saved.");
        }
    }
}
