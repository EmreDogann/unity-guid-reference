using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     When a revert restores a child or component removed from a prefab instance, Unity creates a new object,
    ///     and its registry entry is left an orphan. The restored object hashes to the orphan's GUID, so Create GUID
    ///     takes the orphan back (design rule 2).
    /// </summary>
    public class RebindByHashTests : GuidTestFixture
    {
        /// <summary>
        ///     An instance of "Crate" (BoxCollider) with a child "Lid" (SphereCollider) and a nested instance of
        ///     "Handle" (CapsuleCollider), in a saved scene.
        /// </summary>
        private static GameObject CreateCrateInstance(out Scene scene)
        {
            scene = CreateScene();

            var handleRoot = new GameObject("Handle");
            SceneManager.MoveGameObjectToScene(handleRoot, scene);
            handleRoot.AddComponent<CapsuleCollider>();
            GameObject handleAsset = CreatePrefabAsset(handleRoot, "Handle");

            var crateRoot = new GameObject("Crate");
            SceneManager.MoveGameObjectToScene(crateRoot, scene);
            crateRoot.AddComponent<BoxCollider>();
            var lid = new GameObject("Lid");
            lid.transform.SetParent(crateRoot.transform);
            lid.AddComponent<SphereCollider>();
            var handle = (GameObject)PrefabUtility.InstantiatePrefab(handleAsset, scene);
            handle.transform.SetParent(crateRoot.transform);
            GameObject crateAsset = CreatePrefabAsset(crateRoot, "Crate");

            GameObject instance = InstantiatePrefab(crateAsset, scene);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            return instance;
        }

        private static void Remove(Object target)
        {
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(target);
        }

        private static void AssertRestoredHashesToOrphan(Scene scene, GUID orphanGuid, Object restored, string what)
        {
            Assert.IsTrue(restored, $"The revert didn't restore the {what}.");
            Assert.IsFalse(GetEntry(scene, orphanGuid).target, $"The {what}'s entry should be an orphan.");
            Assert.AreEqual(orphanGuid, GuidUtility.ComputeHash(restored, 0),
                $"The restored {what} doesn't hash to its orphan's GUID.");
        }

        [Test]
        public void RevertedRemovedNestedPrefabComponent_HashesToItsOrphansGuid()
        {
            GameObject instance = CreateCrateInstance(out Scene scene);
            GameObject handle = instance.transform.Find("Handle").gameObject;
            GUID guid = CreateGuid(handle.GetComponent<CapsuleCollider>());

            Remove(handle.GetComponent<CapsuleCollider>());
            PrefabUtility.GetRemovedComponents(instance).Single().Revert();

            AssertRestoredHashesToOrphan(scene, guid, handle.GetComponent<CapsuleCollider>(), "nested component");
        }

        [Test]
        public void WholeInstanceRevert_RestoresObjectsThatHashToTheirOrphansGuids()
        {
            GameObject instance = CreateCrateInstance(out Scene scene);
            GUID colliderGuid = CreateGuid(instance.GetComponent<BoxCollider>());
            GUID lidGuid = CreateGuid(instance.transform.Find("Lid").gameObject);

            Remove(instance.GetComponent<BoxCollider>());
            Remove(instance.transform.Find("Lid").gameObject);
            RevertInstance(instance);

            AssertRestoredHashesToOrphan(scene, colliderGuid, instance.GetComponent<BoxCollider>(), "component");
            AssertRestoredHashesToOrphan(scene, lidGuid, instance.transform.Find("Lid").gameObject, "child");
        }

        /// <summary>
        ///     The orphan doesn't come back by itself once the scene is saved and reopened after the revert, so the
        ///     restored object needs Create GUID.
        /// </summary>
        [Test]
        public void RemovalSavedAndReopened_ThenReverted_HashesToItsOrphansGuid_AndStaysAnOrphan()
        {
            GameObject instance = CreateCrateInstance(out Scene scene);
            GUID guid = CreateGuid(instance.GetComponent<BoxCollider>());

            Remove(instance.GetComponent<BoxCollider>());
            scene = SaveAndReopen(scene);
            instance = FindRoot(scene, "Crate");
            PrefabUtility.GetRemovedComponents(instance).Single().Revert();

            AssertRestoredHashesToOrphan(scene, guid, instance.GetComponent<BoxCollider>(), "component");

            scene = SaveAndReopen(scene);
            Object target = GetEntry(scene, guid).target;
            Assert.IsFalse(target, $"The entry rebound by itself after save and reopen, to {target}.");
        }

        [Test]
        public void CreateGuid_OnARevertedRemovedComponent_TakesItsOrphanBack()
        {
            GameObject instance = CreateCrateInstance(out Scene scene);
            GUID guid = CreateGuid(instance.GetComponent<BoxCollider>());
            int count = GuidRegistryUtility.TryGetRegistry(scene).entries.Count;
            Remove(instance.GetComponent<BoxCollider>());
            PrefabUtility.GetRemovedComponents(instance).Single().Revert();
            BoxCollider restored = instance.GetComponent<BoxCollider>();
            AssertRestoredHashesToOrphan(scene, guid, restored, "component");

            Assert.AreEqual(guid, CreateGuid(restored));

            Assert.AreEqual(restored, GetEntry(scene, guid).target);
            Assert.AreEqual(count, GuidRegistryUtility.TryGetRegistry(scene).entries.Count, "No entry was added.");
            Assert.AreSame(restored, GuidManager.ResolveGuid(guid));
        }

        [Test]
        public void CreateGuid_OnARevertedRemovedChild_TakesBackOnlyItsOwnOrphan()
        {
            GameObject instance = CreateCrateInstance(out Scene scene);
            GameObject lid = instance.transform.Find("Lid").gameObject;
            GUID lidGuid = CreateGuid(lid);
            GUID colliderGuid = CreateGuid(lid.GetComponent<SphereCollider>());
            Remove(lid);
            PrefabUtility.GetRemovedGameObjects(instance).Single().Revert();
            Transform restoredTransform = instance.transform.Find("Lid");
            Assert.IsNotNull(restoredTransform, "The revert didn't restore the child.");
            GameObject restored = restoredTransform.gameObject;
            AssertRestoredHashesToOrphan(scene, lidGuid, restored, "child");
            AssertRestoredHashesToOrphan(scene, colliderGuid, restored.GetComponent<SphereCollider>(), "child's component");

            Assert.AreEqual(lidGuid, CreateGuid(restored));

            Assert.AreEqual(restored, GetEntry(scene, lidGuid).target);
            Assert.IsFalse(GetEntry(scene, colliderGuid).target, "The child's component isn't bound by its GameObject.");
            Assert.AreEqual(colliderGuid, CreateGuid(restored.GetComponent<SphereCollider>()));
        }
    }
}
