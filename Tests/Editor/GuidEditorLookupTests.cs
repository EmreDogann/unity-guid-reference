using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     The Editor fills the shared lookup from the loaded scenes, so <see cref="GuidManager" /> resolves outside
    ///     Play Mode as soon as a registry changes.
    /// </summary>
    public class GuidEditorLookupTests : GuidTestFixture
    {
        private static readonly GUID SharedGuid = Parse("c0de0000000000000000000000000001");

        /// <summary>Undo removes the registry only when Create GUID made it.</summary>
        [Test]
        public void CreateGuid_UndoAndRedo_AreFollowed([Values] bool registryExists)
        {
            Scene scene = CreateScene();
            if (registryExists)
            {
                CreateGuid(CreateGameObject(scene, "First"));
            }

            GameObject go = CreateGameObject(scene, "Target");
            Undo.IncrementCurrentGroup();

            GUID guid = CreateGuid(go);
            Assert.AreSame(go, GuidManager.ResolveGuid(guid));

            Undo.PerformUndo();
            Assert.IsFalse(GuidManager.IsRegistered(guid), "Undo didn't unregister the GUID.");
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(go));
            Assert.AreEqual(registryExists, GuidRegistryUtility.FindRegistry(scene) != null, "Registry after undo");

            Undo.PerformRedo();
            Assert.AreSame(go, GuidManager.ResolveGuid(guid), "Redo didn't register the GUID again.");
            Assert.AreEqual(scene, GuidRegistryUtility.FindRegistry(scene).gameObject.scene);
        }

        [Test]
        public void RemoveGuid_UndoAndRedo_AreFollowed()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);
            Undo.IncrementCurrentGroup();

            Assert.IsTrue(GuidUtility.RemoveGuid(go, guid));
            Assert.IsFalse(GuidManager.IsRegistered(guid));
            CollectionAssert.IsEmpty(GuidManager.GetGuids(go));

            Undo.PerformUndo();
            Assert.AreSame(go, GuidManager.ResolveGuid(guid), "Undo of the removal didn't register the GUID again.");
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));

            Undo.PerformRedo();
            Assert.IsFalse(GuidManager.IsRegistered(guid), "Redo of the removal didn't unregister it.");

            Assert.AreEqual(guid, CreateGuid(go), "Creating the GUID again gave a different one.");
        }

        [Test]
        public void ClosingAndOpeningAScene_UnregistersAndRegistersItsGuids()
        {
            CreateScene("Main");
            Scene other = CreateScene("Other", true);
            GUID guid = CreateGuid(CreateGameObject(other, "Target"));
            Assert.IsTrue(EditorSceneManager.SaveScene(other));
            string otherPath = other.path;

            int unregistered = 0;
            Assert.IsTrue(GuidManager.ResolveGuid(guid, () => unregistered++));

            CloseScene(other);
            Assert.IsFalse(GuidManager.IsRegistered(guid), "Closing the scene unregistered its GUID.");
            Assert.AreEqual(1, unregistered, "onUnregistered was called once.");

            other = OpenAdditive(otherPath);
            var target = GuidManager.ResolveGuid<GameObject>(guid);
            Assert.IsTrue(target);
            Assert.AreEqual(other, target.scene);
            Assert.AreEqual(1, unregistered);
        }

        [Test]
        public void NewSingleScene_EmptiesTheLookup()
        {
            Scene scene = CreateScene();
            GUID guid = CreateGuid(CreateGameObject(scene));
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            Assert.IsFalse(GuidManager.IsRegistered(guid));
            Assert.AreEqual(0, GuidLookup.Count);
        }

        [Test]
        public void SameGuidInTwoScenes_FirstSceneWins_WithoutAWarning()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject inFirst = CreateGameObject(first, "InFirst");
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(first), SharedGuid, inFirst);
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(second), SharedGuid,
                CreateGameObject(second, "InSecond"));

            Assert.AreSame(inFirst, GuidManager.ResolveGuid(SharedGuid));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>An entry whose GUID resolves to another object gives its own object no GUID, wherever the Editor asks.</summary>
        [Test]
        public void SameGuidInTwoScenes_TheSecondObjectHasNoGuid_UntilOneIsCreated()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(first), SharedGuid,
                CreateGameObject(first, "InFirst"));
            var holder = CreateGameObject(first, "Holder").AddComponent<GuidReferenceHolder>();
            GameObject inSecond = CreateGameObject(second, "InSecond");
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(second), SharedGuid, inSecond);

            Assert.IsFalse(GuidUtility.HasGuid(inSecond));
            CollectionAssert.IsEmpty(GuidManager.GetGuids(inSecond));
            Assert.IsTrue(GuidHeaderBadge.TryGetState(new Object[] { inSecond.transform }, out bool hasGuid, out string refusal));
            Assert.IsFalse(hasGuid, "The badge shows a GUID.");
            Assert.IsNull(refusal);
            VisualElement popup = new GuidBadgePopup(new Object[] { inSecond.transform }).CreateGUI();
            Assert.IsNull(popup.Q<Label>(className: "guid-popup__guid"), "The popup lists the GUID.");
            Assert.AreEqual("No GUID", popup.Q<Label>(className: "guid-popup__placeholder").text);

            SerializedProperty property = new SerializedObject(holder).FindProperty(nameof(GuidReferenceHolder.gameObjectRef));
            Assert.IsFalse(GuidReferenceUtility.TryAssign(property, inSecond, out _, out bool needsGuid));
            Assert.IsTrue(needsGuid, "The field doesn't ask to create a GUID.");

            Assert.IsFalse(GuidUtility.RemoveGuid(inSecond, SharedGuid));
            GUID created = CreateGuid(inSecond);
            Assert.AreNotEqual(SharedGuid, created);
            Assert.AreSame(inSecond, GuidManager.ResolveGuid(created));
            Assert.AreEqual(inSecond, GetEntry(second, SharedGuid).target, "The entry that doesn't resolve was removed.");
        }

        [Test]
        public void UnrelatedUndo_DoesntRefreshTheRegistries([Values] bool afterReopening)
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            CreateGuid(go);
            if (afterReopening)
            {
                go = FindRoot(SaveAndReopen(scene), "Target");
            }

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(go.transform, "Move");
            go.transform.position = Vector3.one;

            int version = GuidLookup.Version;
            Undo.PerformUndo();

            Assert.AreEqual(Vector3.zero, go.transform.position, "The move was undone.");
            Assert.AreEqual(version, GuidLookup.Version);
        }

        [Test]
        public void DestroyingARegistry_UnregistersWhatItRegistered_AfterAnEdit()
        {
            Scene scene = CreateScene();
            GameObject firstObject = CreateGameObject(scene, "First");
            GUID first = CreateGuid(firstObject);
            GUID second = CreateGuid(CreateGameObject(scene, "Second"));
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            GuidRegistryUtility.Remove(registry, first, firstObject);

            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(registry.gameObject);
            Assert.IsFalse(GuidManager.IsRegistered(second));
            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene));

            Undo.PerformUndo();
            Assert.IsFalse(GuidManager.IsRegistered(first));
            Assert.IsTrue(GuidManager.IsRegistered(second));
        }
    }
}
