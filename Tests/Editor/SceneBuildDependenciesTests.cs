using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
    /// <summary>The list of targets that each scene's import depends on, and the entries that a build's scenes get.</summary>
    public class SceneBuildDependenciesTests : GuidTestFixture
    {
        private Scene _owner;
        private Scene _targets;
        private GameObject _cube;
        private GUID _targetsGuid;

        [SetUp]
        public void SetUpScenes()
        {
            _owner = CreateScene("Owner");

            // Unity gives a new scene the GUID of an earlier one at the same path, and its list would still be declared.
            _targets = CreateScene("Targets" + GUID.Generate(), true);
            _cube = CreateGameObject(_targets, "Cube");
            _cube.AddComponent<BoxCollider>();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            _targetsGuid = AssetDatabase.GUIDFromAssetPath(_targets.path);
        }

        private static IEnumerator WaitForUpdate()
        {
            for (int frame = 0; frame < 5; frame++)
            {
                yield return null;
            }
        }

        /// <summary>Unity crashes if a scene is imported while the last open one closes.</summary>
        [UnityTest]
        public IEnumerator OpenScene_IsImportedAgain_OnceItCloses([Values] bool closeAll)
        {
            string path = _targets.path;
            string ownerPath = _owner.path;
            SaveReference("A", _cube);
            yield return WaitForUpdate();
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDeclared(_targetsGuid), "An open scene was imported again.");
            Hash128 before = AssetDatabase.GetAssetDependencyHash(path);
            Hash128 ownerBefore = AssetDatabase.GetAssetDependencyHash(ownerPath);
            string file = File.ReadAllText(path);

            if (closeAll)
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
            else
            {
                CloseScene(_targets);
            }

            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDeclared(_targetsGuid), "Imported while the scene closed.");
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));
            Assert.AreNotEqual(before, AssetDatabase.GetAssetDependencyHash(path));
            Assert.AreEqual(file, File.ReadAllText(path), "The scene's file was changed.");
            Assert.AreEqual(ownerBefore, AssetDatabase.GetAssetDependencyHash(ownerPath), "A scene that nothing references was imported again.");
        }

        [UnityTest]
        public IEnumerator ClosedScene_FollowsItsReferences()
        {
            string path = _targets.path;
            SaveReference("A", _cube);
            SaveReference("B", _cube);
            Hash128 unreferenced = AssetDatabase.GetAssetDependencyHash(path);
            CloseScene(_targets);
            yield return WaitForUpdate();
            Hash128 withCube = SceneBuildDependencies.GetDeclared(_targetsGuid);
            Assert.AreNotEqual(default(Hash128), withCube);

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetPath("B")));
            yield return WaitForUpdate();
            Assert.AreEqual(withCube, SceneBuildDependencies.GetDeclared(_targetsGuid), "Another file still has the same reference.");

            // As version control brings a file.
            File.WriteAllText(AssetPath("C"), File.ReadAllText(AssetPath("A")).Replace("/UnityEngine.GameObject/", "/UnityEngine.Light/"));
            AssetDatabase.Refresh();
            yield return WaitForUpdate();
            Assert.AreNotEqual(withCube, SceneBuildDependencies.GetDeclared(_targetsGuid));
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetPath("C")));
            yield return WaitForUpdate();
            Assert.AreEqual(withCube, SceneBuildDependencies.GetDeclared(_targetsGuid));

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetPath("A")));
            yield return WaitForUpdate();
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDeclared(_targetsGuid));
            Assert.IsFalse(SceneBuildDependencies.DependsOnList(_targetsGuid));
            Assert.AreEqual(unreferenced, AssetDatabase.GetAssetDependencyHash(path), "The scene still differs from an unreferenced one.");
        }

        [UnityTest]
        public IEnumerator SceneWithOnlyItsOwnReferences_IsntImportedAgain()
        {
            Assign(CreateGameObject(_targets, "Holder").AddComponent<GuidReferenceHolder>(), "gameObjectRef", _cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CollectionAssert.Contains(GuidReferenceIndex.Current.References.Select(target => target.Scene), _targetsGuid);
            CloseScene(_targets);
            yield return WaitForUpdate();
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDeclared(_targetsGuid));
            Assert.IsFalse(SceneBuildDependencies.DependsOnList(_targetsGuid));
        }

        /// <summary>So that every machine gives a scene the same import hash.</summary>
        [Test]
        public void List_DoesntDependOnTheFilesOrTheirOrder()
        {
            GUID cube = SaveReference("A", _cube);
            GUID collider = SaveReference("B", _cube.GetComponent<BoxCollider>());
            Assert.AreNotEqual(cube, collider);
            SceneBuildDependencies.OnBuildStarts();
            Hash128 inOrder = SceneBuildDependencies.GetDeclared(_targetsGuid);

            Assert.IsEmpty(AssetDatabase.MoveAsset(AssetPath("A"), AssetPath("Z")));
            Assert.IsTrue(AssetDatabase.CopyAsset(AssetPath("B"), AssetPath("Copy")));
            SceneBuildDependencies.OnBuildStarts();
            Assert.AreEqual(inOrder, SceneBuildDependencies.GetDeclared(_targetsGuid));
        }

        /// <summary>Unity takes back an old result when a branch switch brings back an old file.</summary>
        [UnityTest]
        public IEnumerator ImportResultFromBeforeTheList_IsMadeAgain()
        {
            string path = _targets.path;
            byte[] old = File.ReadAllBytes(path);
            SaveReference("A", _cube);
            CreateGameObject(_targets, "New");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CloseScene(_targets);
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));

            File.WriteAllBytes(path, old);
            AssetDatabase.Refresh();
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));
        }

        /// <summary>The cache misses files that Unity imported without this package.</summary>
        [Test]
        public void ABuild_DoesntWaitForOpenScenes_OrTrustTheCache()
        {
            const string cache = "Library/GuidReferenceIndex.bin";
            SaveReference("A", _cube);
            GuidReferenceIndex.Current.Update(new string[0], new[] { AssetPath("A") });
            GuidReferenceIndex.Current.Save(cache);
            typeof(GuidReferenceIndex).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
            CollectionAssert.DoesNotContain(GuidReferenceIndex.Current.Files.Keys, AssetPath("A"));

            SceneBuildDependencies.OnBuildStarts();
            CollectionAssert.Contains(GuidReferenceIndex.Current.Files.Keys, AssetPath("A"));
            CollectionAssert.Contains(GuidReferenceIndex.Load(cache).Files.Keys, AssetPath("A"));
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));
            Assert.IsTrue(_targets.isLoaded && !_targets.isDirty && _cube, "The open scene was loaded again.");
        }

        [Test]
        public void LaterBuilds_DontReadTheFilesAgain()
        {
            SceneBuildDependencies.OnBuildStarts();
            GuidReferenceIndex index = GuidReferenceIndex.Current;
            SaveReference("A", _cube);

            SceneBuildDependencies.OnBuildStarts();
            Assert.AreSame(index, GuidReferenceIndex.Current);
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid), "A reference saved in between was missed.");
        }

        [Test]
        public void ABuild_DuringTheBackgroundScan_EndsIt()
        {
            SaveReference("A", _cube);
            GuidReferenceIndex.StartScan(0);
            GuidFileScan scan = GuidReferenceIndex.Scan;

            SceneBuildDependencies.OnBuildStarts();
            Assert.IsNull(GuidReferenceIndex.Scan);
            Assert.AreSame(scan.Index, GuidReferenceIndex.Existing, "The files were read twice.");
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));
        }

        [UnityTest]
        public IEnumerator EndOfTheBackgroundScan_ImportsClosedScenes_OnTheNextUpdate()
        {
            GuidReferenceIndex.StartScan(0);
            SaveReference("A", _cube);
            CloseScene(_targets);
            Assert.IsNotNull(GuidReferenceIndex.Current);
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDeclared(_targetsGuid), "An import could run in the middle of a lookup.");
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.DependsOnList(_targetsGuid));
        }

        [Test]
        public void ScenesOfABuild_GetAnEntryForEachSavedReference()
        {
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            GameObject lid = InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets).transform.GetChild(0).gameObject;
            GameObject listed = CreateGameObject(_targets, "Listed");
            GameObject unsaved = CreateGameObject(_targets, "Unsaved");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            var collider = _cube.GetComponent<BoxCollider>();
            var expected = new Dictionary<GUID, Object>
            {
                { SaveReference("Cube", _cube), _cube },
                { SaveReference("Collider", collider), collider },
                { SaveReference("Lid", lid), lid }
            };

            GUID listedGuid = AddMergedGuid(_targets, listed);
            expected.Add(listedGuid, listed);
            var holder = CreateGameObject(_owner, "Holder").AddComponent<GuidReferenceHolder>();
            GUID unsavedGuid = Assign(holder, "gameObjectRef", unsaved);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(_targets);
            GuidRegistryUtility.Remove(registry, unsavedGuid, unsaved);

            new GuidSceneRepair.SceneProcessor().OnProcessScene(_targets, default);
            Assert.AreSame(registry, GuidRegistryUtility.FindRegistry(_targets));
            CollectionAssert.AreEqual(expected.Keys.Select(guid => guid.ToString()).OrderBy(guid => guid, System.StringComparer.Ordinal),
                registry.entries.Select(entry => entry.guid));
            foreach (GuidRegistry.Entry entry in registry.entries)
            {
                Assert.AreSame(expected[Parse(entry.guid)], entry.target);
            }
        }

        [Test]
        public void ScenesOfABuild_GetNoRegistry_IfNoReferencePointsToAnObjectTheyHave()
        {
            new GuidSceneRepair.SceneProcessor().OnProcessScene(_targets, default);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets), "Nothing references the scene.");

            // The new collider takes over the fileID.
            Object.DestroyImmediate(_cube.GetComponent<BoxCollider>());
            var collider = Undo.AddComponent<BoxCollider>(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReference("A", collider);
            Object.DestroyImmediate(collider);
            _cube.AddComponent<SphereCollider>();
            EditorSceneManager.MarkSceneDirty(_targets);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));

            new GuidSceneRepair.SceneProcessor().OnProcessScene(_targets, default);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets), "Another component got the GUID.");
        }
    }
}
