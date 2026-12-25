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
    /// <summary>
    ///     Tests that a scene is imported again when the references to its objects change, and that its registry
    ///     entries are added in a build.
    /// </summary>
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

            // Unity gives a new scene the same asset GUID as an earlier one at the same path. A new path makes sure
            // that the scene has no dependency yet.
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

        /// <summary>
        ///     Unity crashes if a scene is imported while the last open scene closes, so the import has to wait for the
        ///     next update.
        /// </summary>
        [UnityTest]
        public IEnumerator OpenScene_IsImportedAgain_OnceItCloses([Values] bool closeAll)
        {
            Assume.That(Application.isBatchMode, Is.False, "In batch mode, open scenes don't have to wait.");
            string path = _targets.path;
            string ownerPath = _owner.path;
            SaveReferenceAsset("A", _cube);
            yield return WaitForUpdate();
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid), "An open scene was imported again.");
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

            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid), "Imported while the scene closed.");
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
            Assert.AreNotEqual(before, AssetDatabase.GetAssetDependencyHash(path));
            Assert.AreEqual(file, File.ReadAllText(path), "The scene's file was changed.");
            Assert.AreEqual(ownerBefore, AssetDatabase.GetAssetDependencyHash(ownerPath), "A scene that nothing references was imported again.");
        }

        [UnityTest]
        public IEnumerator ClosedScene_FollowsItsReferences()
        {
            string path = _targets.path;
            Hash128 unreferenced = AssetDatabase.GetAssetDependencyHash(path);
            SaveReferenceAsset("A", _cube);
            SaveReferenceAsset("B", _cube);
            CloseScene(_targets);
            yield return WaitForUpdate();
            Hash128 withCube = SceneBuildDependencies.GetDependencyHash(_targetsGuid);
            Assert.AreNotEqual(default(Hash128), withCube);

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetPath("B")));
            yield return WaitForUpdate();
            Assert.AreEqual(withCube, SceneBuildDependencies.GetDependencyHash(_targetsGuid), "Another file still has the same reference.");

            // The new file is written outside of Unity, just like version control does.
            File.WriteAllText(AssetPath("C"), File.ReadAllText(AssetPath("A")).Replace("/UnityEngine.GameObject/", "/UnityEngine.Light/"));
            AssetDatabase.Refresh();
            yield return WaitForUpdate();
            Assert.AreNotEqual(withCube, SceneBuildDependencies.GetDependencyHash(_targetsGuid));
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetPath("C")));
            yield return WaitForUpdate();
            Assert.AreEqual(withCube, SceneBuildDependencies.GetDependencyHash(_targetsGuid));

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetPath("A")));
            yield return WaitForUpdate();
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid));
            Assert.IsFalse(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
            Assert.AreEqual(unreferenced, AssetDatabase.GetAssetDependencyHash(path), "The scene still differs from an unreferenced one.");
        }

        [UnityTest]
        public IEnumerator SceneWithOnlyItsOwnReferences_IsntImportedAgain()
        {
            AssignReference(CreateGameObject(_targets, "Holder").AddComponent<GuidReferenceHolder>(), "gameObjectRef", _cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CollectionAssert.Contains(GuidReferenceIndex.Current.References.Select(target => target.Scene), _targetsGuid);
            CloseScene(_targets);
            yield return WaitForUpdate();
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid));
            Assert.IsFalse(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
        }

        /// <summary>
        ///     Every machine has to compute the same hash for a scene, so the hash must not depend on which files have
        ///     the references.
        /// </summary>
        [Test]
        public void TargetsHash_DoesntDependOnTheFilesOrTheirOrder()
        {
            GUID cube = SaveReferenceAsset("A", _cube);
            GUID collider = SaveReferenceAsset("B", _cube.GetComponent<BoxCollider>());
            Assert.AreNotEqual(cube, collider);
            SceneBuildDependencies.PrepareForBuild();
            Hash128 inOrder = SceneBuildDependencies.GetDependencyHash(_targetsGuid);

            Assert.IsEmpty(AssetDatabase.MoveAsset(AssetPath("A"), AssetPath("Z")));
            Assert.IsTrue(AssetDatabase.CopyAsset(AssetPath("B"), AssetPath("Copy")));
            SceneBuildDependencies.PrepareForBuild();
            Assert.AreEqual(inOrder, SceneBuildDependencies.GetDependencyHash(_targetsGuid));
        }

        /// <summary>
        ///     After a branch switch restores an older scene file, Unity can reuse the import result that it still has
        ///     for that file.
        /// </summary>
        [UnityTest]
        public IEnumerator ImportResultFromBeforeTheDependency_IsMadeAgain()
        {
            string path = _targets.path;
            byte[] old = File.ReadAllBytes(path);
            SaveReferenceAsset("A", _cube);
            CreateGameObject(_targets, "New");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CloseScene(_targets);
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));

            File.WriteAllBytes(path, old);
            AssetDatabase.Refresh();
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
        }

        /// <summary>
        ///     A cached index can be incomplete, because files that were imported while the package wasn't installed
        ///     are missing from it.
        /// </summary>
        [Test]
        public void ABuild_DoesntWaitForOpenScenes_OrTrustTheCache()
        {
            const string cache = "Library/GuidReferenceIndex.bin";
            SaveReferenceAsset("A", _cube);
            GuidReferenceIndex.Current.UpdateFiles(new string[0], new[] { AssetPath("A") });
            GuidReferenceIndex.Current.SaveCache(cache);
            typeof(GuidReferenceIndex).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
            CollectionAssert.DoesNotContain(GuidReferenceIndex.Current.Files.Keys, AssetPath("A"));

            SceneBuildDependencies.PrepareForBuild();
            CollectionAssert.Contains(GuidReferenceIndex.Current.Files.Keys, AssetPath("A"));
            CollectionAssert.Contains(GuidReferenceIndex.LoadCache(cache).Files.Keys, AssetPath("A"));
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
            Assert.IsTrue(_targets.isLoaded && !_targets.isDirty && _cube, "The open scene was loaded again.");
        }

        [Test]
        public void LaterBuilds_DontReadTheFilesAgain()
        {
            SceneBuildDependencies.PrepareForBuild();
            GuidReferenceIndex index = GuidReferenceIndex.Current;
            SaveReferenceAsset("A", _cube);

            SceneBuildDependencies.PrepareForBuild();
            Assert.AreSame(index, GuidReferenceIndex.Current);
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid), "A reference saved in between was missed.");
        }

        [Test]
        public void ABuild_DuringTheBackgroundScan_EndsIt()
        {
            SaveReferenceAsset("A", _cube);
            GuidReferenceIndex.StartBackgroundScan(0);
            GuidFileScan scan = GuidReferenceIndex.BackgroundScan;

            SceneBuildDependencies.PrepareForBuild();
            Assert.IsNull(GuidReferenceIndex.BackgroundScan);
            Assert.AreSame(scan.Index, GuidReferenceIndex.Existing, "The files were read twice.");
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
        }

        [UnityTest]
        public IEnumerator EndOfTheBackgroundScan_ImportsClosedScenes_OnTheNextUpdate()
        {
            GuidReferenceIndex.StartBackgroundScan(0);
            SaveReferenceAsset("A", _cube);
            CloseScene(_targets);
            Assert.IsNotNull(GuidReferenceIndex.Current);
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid), "An import could run in the middle of a lookup.");
            yield return WaitForUpdate();
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
        }

        /// <summary>
        ///     A script that runs as soon as the Editor starts needs the new hashes before the next Editor update. An
        ///     open scene still has to wait, because Unity would ask the user to reload it.
        /// </summary>
        [Test]
        public void ScriptReload_ImportsClosedScenes_WithoutWaitingForAnUpdate()
        {
            Assume.That(Application.isBatchMode, Is.False, "In batch mode, open scenes don't have to wait.");
            SaveReferenceAsset("A", _cube);
            Hash128 before = AssetDatabase.GetAssetDependencyHash(_targetsGuid);
            SceneBuildDependencies.OnAssetsImported(new string[0], true, false);
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid), "An open scene was imported again.");

            CloseScene(_targets);
            SceneBuildDependencies.OnAssetsImported(new string[0], false, false);
            Assert.AreEqual(default(Hash128), SceneBuildDependencies.GetDependencyHash(_targetsGuid), "Any other import should leave it to the next update.");

            SceneBuildDependencies.OnAssetsImported(new string[0], true, false);
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
            Assert.AreNotEqual(before, AssetDatabase.GetAssetDependencyHash(_targetsGuid));
        }

        [Test]
        public void ImportInBatchMode_BuildsAMissingIndex_AndImportsOpenScenesToo()
        {
            SaveReferenceAsset("A", _cube);
            SceneBuildDependencies.RequestDependencyUpdate();
            File.Delete("Library/GuidReferenceIndex.bin");
            typeof(GuidReferenceIndex).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
            Assert.IsNull(GuidReferenceIndex.Existing);

            SceneBuildDependencies.OnAssetsImported(new string[0], false, true);
            Assert.IsNotNull(GuidReferenceIndex.Existing);
            Assert.IsTrue(SceneBuildDependencies.WasImportedWithDependency(_targetsGuid));
            Assert.IsTrue(_targets.isLoaded && !_targets.isDirty && _cube, "The open scene was loaded again.");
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
                { SaveReferenceAsset("Cube", _cube), _cube },
                { SaveReferenceAsset("Collider", collider), collider },
                { SaveReferenceAsset("Lid", lid), lid }
            };

            GUID listedGuid = AddMergedGuid(_targets, listed);
            expected.Add(listedGuid, listed);
            var holder = CreateGameObject(_owner, "Holder").AddComponent<GuidReferenceHolder>();
            GUID unsavedGuid = AssignReference(holder, "gameObjectRef", unsaved);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(_targets);
            GuidRegistryUtility.RemoveEntry(registry, unsavedGuid, unsaved);

            new GuidSceneRepair.SceneProcessor().OnProcessScene(_targets, default);
            Assert.AreSame(registry, GuidRegistryUtility.FindRegistry(_targets));
            CollectionAssert.AreEqual(expected.Keys.Select(guid => guid.ToString()).OrderBy(guid => guid, System.StringComparer.Ordinal),
                registry.entries.Select(entry => entry.guid));
            foreach (GuidRegistry.Entry entry in registry.entries)
            {
                Assert.AreSame(expected[ParseGuid(entry.guid)], entry.target);
            }
        }

        [Test]
        public void ScenesOfABuild_GetNoRegistry_IfNoReferencePointsToAnObjectTheyHave()
        {
            new GuidSceneRepair.SceneProcessor().OnProcessScene(_targets, default);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets), "Nothing references the scene.");

            // The SphereCollider gets the fileID of the BoxCollider that was removed.
            Object.DestroyImmediate(_cube.GetComponent<BoxCollider>());
            var collider = Undo.AddComponent<BoxCollider>(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReferenceAsset("A", collider);
            Object.DestroyImmediate(collider);
            _cube.AddComponent<SphereCollider>();
            EditorSceneManager.MarkSceneDirty(_targets);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));

            new GuidSceneRepair.SceneProcessor().OnProcessScene(_targets, default);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets), "Another component got the GUID.");
        }
    }
}
