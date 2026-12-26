using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public class GuidRegistryRemoverTests : GuidTestFixture
    {
        /// <summary>
        ///     Removes the registries from the test scenes only, because the project that runs the tests can have scenes
        ///     with registries too.
        /// </summary>
        private static void RemoveFromTestScenes()
        {
            GuidRegistryRemover.RemoveAll(FindClosedTestScenes());
        }

        private static List<string> FindClosedTestScenes()
        {
            return GuidRegistryRemover.FindClosedScenes().Where(path => path.StartsWith(TempFolder)).ToList();
        }

        /// <summary>
        ///     Creates and closes a scene whose registry has one entry, and returns the text that the scene file had
        ///     before it got the registry.
        /// </summary>
        private static string CreateClosedScene(string name)
        {
            Scene scene = CreateScene(name);
            GameObject target = CreateGameObject(scene, "Target");
            EditorSceneManager.SaveScene(scene);
            string text = File.ReadAllText(scene.path);
            CreateGuid(target);
            EditorSceneManager.SaveScene(scene);
            Assert.AreNotEqual(text, File.ReadAllText(ScenePath(name)));
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            return text;
        }

        [Test]
        public void ClosedScenes_AreSavedWithoutTheirRegistry_AndNothingElseChanges()
        {
            string first = CreateClosedScene("First");
            string second = CreateClosedScene("Second");
            CreateScene("Without");
            Scene open = CreateScene("Open");

            CollectionAssert.AreEquivalent(new[] { ScenePath("First"), ScenePath("Second") }, FindClosedTestScenes());
            RemoveFromTestScenes();

            Assert.AreEqual(first, File.ReadAllText(ScenePath("First")));
            Assert.AreEqual(second, File.ReadAllText(ScenePath("Second")));
            CollectionAssert.IsEmpty(FindClosedTestScenes());
            Assert.AreEqual(1, SceneManager.sceneCount);
            Assert.IsTrue(open.isLoaded);
            Assert.IsFalse(open.isDirty);
        }

        [Test]
        public void ClosedScene_WithTwoRegistriesOrNoEntries_LosesThemToo()
        {
            Scene merged = CreateScene("Merged");
            CreateGuid(CreateGameObject(merged, "Target"));
            AddUnrepairedRegistry(merged, ParseGuid(MergedGuidText), CreateGameObject(merged, "Other"));
            EditorSceneManager.SaveScene(merged);
            Scene empty = CreateScene("Empty");
            GuidRegistryUtility.GetOrCreateRegistry(empty);
            EditorSceneManager.SaveScene(empty);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            Assert.AreEqual(2, FindClosedTestScenes().Count);
            RemoveFromTestScenes();

            CollectionAssert.IsEmpty(FindClosedTestScenes());
        }

        [Test]
        public void OpenScene_LosesItsRegistryWithoutBeingSaved_AndUndoBringsItBack()
        {
            Scene scene = CreateScene();
            GameObject target = CreateGameObject(scene, "Target");
            GUID guid = CreateGuid(target);
            EditorSceneManager.SaveScene(scene);
            string saved = File.ReadAllText(scene.path);
            Undo.IncrementCurrentGroup();

            RemoveFromTestScenes();

            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene));
            Assert.IsFalse(GuidLookup.TryResolveRegistered(guid, out _));
            Assert.IsTrue(scene.isDirty);
            Assert.AreEqual(saved, File.ReadAllText(scene.path));

            Undo.PerformUndo();

            Assert.IsNotNull(GuidRegistryUtility.FindRegistry(scene));
            Assert.IsTrue(GuidLookup.TryResolveRegistered(guid, out Object resolved));
            Assert.AreEqual(target, resolved);
        }

        [Test]
        public void SavingAfterwards_DoesNotCreateARegistryAgain()
        {
            Scene source = CreateScene("Source");
            Scene destination = CreateScene("Destination", additive: true);
            GameObject target = CreateGameObject(source, "Target");
            EditorSceneManager.SaveScene(source);
            GUID guid = SaveReferenceAsset("Reference", target);
            Assert.AreEqual(target, GuidManager.ResolveGuid<GameObject>(guid));

            // The moved object can only be found through the registry of its new scene.
            SceneManager.MoveGameObjectToScene(target, destination);
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();
            Assert.IsNotNull(GuidRegistryUtility.FindRegistry(destination));

            RemoveFromTestScenes();
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();

            Assert.IsNull(GuidRegistryUtility.FindRegistry(source));
            Assert.IsNull(GuidRegistryUtility.FindRegistry(destination));
        }

        [Test]
        public void ReferencesToObjectsThatWereNotMoved_StillResolve()
        {
            Scene scene = CreateScene();
            GameObject target = CreateGameObject(scene, "Target");
            EditorSceneManager.SaveScene(scene);
            SaveReferenceAsset("Reference", target);
            CreateGuid(target);
            EditorSceneManager.SaveScene(scene);

            RemoveFromTestScenes();

            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene));
            Assert.AreEqual(target, AssetDatabase.LoadAssetAtPath<GuidReferenceAsset>(AssetPath("Reference")).reference.GameObject);
        }

        [Test]
        public void ReadOnlyFile_IsNotChanged_AndAWarningNamesIt()
        {
            CreateClosedScene("ReadOnly");
            string path = ScenePath("ReadOnly");
            string text = File.ReadAllText(path);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex($"1 scene.*read-only.*\n{path}"));
                RemoveFromTestScenes();
                Assert.AreEqual(text, File.ReadAllText(path));
                Assert.AreEqual(1, SceneManager.sceneCount);
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        [Test]
        public void UnloadedSceneInTheHierarchy_StaysThere()
        {
            CreateClosedScene("Unloaded");
            CreateScene("Open");
            EditorSceneManager.OpenScene(ScenePath("Unloaded"), OpenSceneMode.AdditiveWithoutLoading);

            RemoveFromTestScenes();

            Scene unloaded = SceneManager.GetSceneByPath(ScenePath("Unloaded"));
            Assert.IsTrue(unloaded.IsValid());
            Assert.IsFalse(unloaded.isLoaded);
            CollectionAssert.IsEmpty(FindClosedTestScenes());
        }

        /// <summary>Saving usually adds the entries that references within a scene need.</summary>
        [Test]
        public void SavingASceneWithReferencesToItsOwnObjects_DoesNotCreateARegistryAgain()
        {
            string[] paths = { ScenePath("Closed"), ScenePath("Open") };
            foreach (string name in new[] { "Closed", "Open" })
            {
                Scene scene = CreateScene(name);
                var holder = CreateGameObject(scene, "Holder").AddComponent<GuidReferenceHolder>();
                GameObject target = CreateGameObject(scene, "Target");
                EditorSceneManager.SaveScene(scene);
                AssignReference(holder, "gameObjectRef", target);
                EditorSceneManager.SaveScene(scene);
            }

            RemoveFromTestScenes();
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();

            foreach (string path in paths)
            {
                StringAssert.DoesNotContain(GuidRegistry.ObjectName, File.ReadAllText(path));
            }

            Scene open = SceneManager.GetSceneByPath(ScenePath("Open"));
            Assert.AreSame(FindRoot(open, "Target"), FindRoot(open, "Holder").GetComponent<GuidReferenceHolder>().gameObjectRef.GameObject);
        }
    }
}
