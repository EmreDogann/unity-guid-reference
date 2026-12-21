using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Design rule 7: copied scenes lose their GUIDs, scenes with a regenerated .meta keep them.</summary>
    public class GuidSceneRepairTests : GuidTestFixture
    {
        private static string SceneGuidOf(Scene scene)
        {
            return AssetDatabase.AssetPathToGUID(scene.path);
        }

        /// <summary>Scene A with a GameObject "Cube" and its BoxCollider, both with GUIDs, saved.</summary>
        private static Scene CreateOriginal(out GUID cubeGuid, out GUID colliderGuid)
        {
            Scene scene = CreateScene("A");
            GameObject cube = CreateGameObject(scene, "Cube");
            BoxCollider collider = cube.AddComponent<BoxCollider>();
            cubeGuid = CreateGuid(cube);
            colliderGuid = CreateGuid(collider);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            return scene;
        }

        [Test]
        public void CopiedFile_OnOpen_LosesEveryGuid_AndLeavesTheOriginalAlone()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            GUID merged = AddMergedGuid(original, FindRoot(original, "Cube"));
            AddOrphan(GuidRegistryUtility.FindRegistry(original), Parse("60000000000000000000000000000001"));
            Assert.IsTrue(EditorSceneManager.SaveScene(original));

            Scene copy = OpenAdditive(CopySceneFile(original.path, "B"));

            GameObject cube = FindRoot(copy, "Cube");
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(cube));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(cube.GetComponent<BoxCollider>()));
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(copy);
            CollectionAssert.IsEmpty(registry.entries, "The copy kept orphans or merged GUIDs.");
            Assert.AreEqual(SceneGuidOf(copy), registry.sceneGuid);

            CollectionAssert.AreEquivalent(new[] { cubeGuid, merged }, GuidUtility.GetGuids(FindRoot(original, "Cube")));
            Assert.IsFalse(original.isDirty, "The original was changed.");
            LogAssert.NoUnexpectedReceived();

            GUID created = CreateGuid(cube);
            Assert.AreEqual(GuidUtility.ComputeHash(cube, 0), created, "A GUID created in the copy hashes from the copy.");
            Assert.AreNotEqual(cubeGuid, created);
        }

        /// <summary>Without calling the save directly: the Editor's own update saves the copy, focused or not.</summary>
        [UnityTest]
        public IEnumerator CopiedFile_OnOpen_IsSavedOnTheNextUpdate_AndStaysAsSaved()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string copyPath = CopySceneFile(original.path, "B");
            Scene copy = OpenAdditive(copyPath);
            StringAssert.Contains(cubeGuid.ToString(), File.ReadAllText(copyPath), "The save should wait for the next Editor update.");

            for (int frame = 0; frame < 10 && File.ReadAllText(copyPath).Contains(cubeGuid.ToString()); frame++)
            {
                yield return null;
            }

            StringAssert.DoesNotContain(cubeGuid.ToString(), File.ReadAllText(copyPath), "The copy wasn't saved within 10 Editor updates.");
            Assert.IsFalse(copy.isDirty);
            Assert.IsFalse(original.isDirty, "The original was saved too.");

            copy = SaveAndReopen(copy);
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(copy).entries);
            Assert.IsFalse(copy.isDirty, "The saved copy was repaired again.");
        }

        /// <summary>Restoring a scene setup sends no sceneOpened, as when the Editor reopens its last scenes.</summary>
        [UnityTest]
        public IEnumerator CopiedFile_OpenedByRestoringASceneSetup_IsRepaired()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string copyPath = CopySceneFile(original.path, "B");

            EditorSceneManager.RestoreSceneManagerSetup(new[] { new SceneSetup { path = copyPath, isLoaded = true, isActive = true } });
            Scene copy = SceneManager.GetSceneByPath(copyPath);
            Assert.IsFalse(GuidManager.IsRegistered(cubeGuid), "The copy registered the original's GUIDs.");
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(copy).entries);
            yield return null;
            yield return null;

            StringAssert.DoesNotContain(cubeGuid.ToString(), File.ReadAllText(copyPath));
            Assert.IsFalse(copy.isDirty);
        }

        /// <summary>As a merge leaves a scene where both branches created the first GUID.</summary>
        [UnityTest]
        public IEnumerator SecondRegistry_IsFoldedIntoTheFirst()
        {
            Scene scene = CreateScene("A");
            GameObject inFirst = CreateGameObject(scene, "InFirst");
            GameObject inSecond = CreateGameObject(scene, "InSecond");
            GameObject neither = CreateGameObject(scene, "Neither");
            GUID firstGuid = CreateGuid(inFirst);
            GUID secondGuid = Parse(MergedGuidText);
            AddUnrepairedRegistry(scene, secondGuid, inSecond);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreEqual(2, CountRegistries(scene));

            scene = SaveAndReopen(scene);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            CollectionAssert.AreEquivalent(new[] { firstGuid.ToString(), secondGuid.ToString() }, registry.entries.Select(e => e.guid));
            Assert.AreEqual(FindRoot(scene, "InFirst"), GuidManager.ResolveGuid(firstGuid));
            Assert.AreEqual(FindRoot(scene, "InSecond"), GuidManager.ResolveGuid(secondGuid));
            yield return null;
            yield return null;

            Assert.AreEqual(1, CountRegistries(scene), "The second registry is still there.");
            Assert.IsFalse(scene.isDirty, "Folding the registries dirtied the scene.");
            Assert.AreEqual(FindRoot(scene, "InSecond"), GuidManager.ResolveGuid(secondGuid), "The GUID went with its registry.");

            CreateGuid(FindRoot(scene, "Neither"));
            Assert.AreEqual(1, CountRegistries(scene), "Create GUID added a registry.");
            scene = SaveAndReopen(scene);
            Assert.AreEqual(1, CountRegistries(scene), "The saved file has another registry.");
            Assert.AreEqual(3, GuidRegistryUtility.FindRegistry(scene).entries.Count);
        }

        /// <summary>Adds a registry without the repair that would fold it into the scene's first.</summary>
        private static void AddUnrepairedRegistry(Scene scene, GUID guid, GameObject target)
        {
            System.Func<GuidRegistry, bool> repair = GuidRegistry.EditorRepair;
            GuidRegistry.EditorRepair = _ => false;
            try
            {
                var go = new GameObject(GuidRegistry.ObjectName);
                SceneManager.MoveGameObjectToScene(go, scene);
                var registry = go.AddComponent<GuidRegistry>();
                registry.sceneGuid = SceneGuidOf(scene);
                AddRaw(registry, guid, target);
            }
            finally
            {
                GuidRegistry.EditorRepair = repair;
            }
        }

        private static int CountRegistries(Scene scene)
        {
            return scene.GetRootGameObjects().Count(root => root.TryGetComponent(out GuidRegistry _));
        }

        [Test]
        public void SaveAs_ClearsTheNewFilesGuids()
        {
            Scene scene = CreateOriginal(out GUID cubeGuid, out _);
            string originalPath = scene.path;

            string copyPath = SaveSceneAs(scene, "B");

            CollectionAssert.IsEmpty(GuidUtility.GetGuids(FindRoot(scene, "Cube")));
            Assert.IsFalse(scene.isDirty, "Save As should write the repair itself.");
            StringAssert.DoesNotContain(cubeGuid.ToString(), File.ReadAllText(copyPath));

            Scene original = OpenAdditive(originalPath);
            CollectionAssert.AreEqual(new[] { cubeGuid }, GuidUtility.GetGuids(FindRoot(original, "Cube")));
        }

        [Test]
        public void RegeneratedMeta_KeepsEveryGuid()
        {
            Scene scene = CreateOriginal(out GUID cubeGuid, out GUID colliderGuid);
            string path = scene.path;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GUID newSceneGuid = RegenerateMeta(path);

            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

            GameObject cube = FindRoot(scene, "Cube");
            CollectionAssert.AreEqual(new[] { cubeGuid }, GuidUtility.GetGuids(cube));
            CollectionAssert.AreEqual(new[] { colliderGuid }, GuidUtility.GetGuids(cube.GetComponent<BoxCollider>()));
            Assert.AreEqual(newSceneGuid.ToString(), GuidRegistryUtility.FindRegistry(scene).sceneGuid);
            Assert.IsFalse(scene.isDirty);
        }

        [Test]
        public void CopiedFile_WithTheOriginalDeleted_KeepsEveryGuid()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string originalPath = original.path;
            string copyPath = CopySceneFile(originalPath, "B");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(AssetDatabase.DeleteAsset(originalPath));

            Scene copy = EditorSceneManager.OpenScene(copyPath, OpenSceneMode.Single);

            CollectionAssert.AreEqual(new[] { cubeGuid }, GuidUtility.GetGuids(FindRoot(copy, "Cube")));
            Assert.AreEqual(SceneGuidOf(copy), GuidRegistryUtility.FindRegistry(copy).sceneGuid);
        }

        [Test]
        [Explicit]
        [Category("PlayerBuild")]
        [Timeout(1800000)]
        public void PlayerBuild_OfAnUnopenedCopy_HasNoGuids_AndLeavesTheFile()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string copyPath = CopySceneFile(original.path, "B");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            const string buildFolder = "Temp/GuidSceneCopyPlayerBuild";

            BuildRegistryRecorder.Recorded = new List<string>();
            BuildReport report;
            try
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { copyPath },
                    locationPathName = $"{buildFolder}/Player.exe",
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone
                });
            }
            finally
            {
                if (Directory.Exists(buildFolder))
                {
                    Directory.Delete(buildFolder, true);
                }
            }

            List<string> built = BuildRegistryRecorder.Recorded;
            BuildRegistryRecorder.Recorded = null;
            Assert.AreEqual(BuildResult.Succeeded, report.summary.result);
            StringAssert.Contains(cubeGuid.ToString(), File.ReadAllText(copyPath), "The build must not change the file.");

            CollectionAssert.IsEmpty(built, "The build kept the original's GUIDs.");
        }

        /// <summary>Records the registry GUIDs a player build ends up with, after the copy check has run.</summary>
        internal sealed class BuildRegistryRecorder : IProcessSceneWithReport
        {
            internal static List<string> Recorded;

            public int callbackOrder => 1;

            public void OnProcessScene(Scene scene, BuildReport report)
            {
                GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
                if (Recorded != null && report != null && registry)
                {
                    Recorded.AddRange(registry.entries.Select(e => e.guid));
                }
            }
        }
    }
}
