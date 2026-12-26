using System.Collections.Generic;
using System.IO;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build.Content;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Builds AssetBundles from a scene that was saved without registry entries.
    ///     <see cref="GuidReferencePlayModeTests" /> checks that such references resolve in a player.
    /// </summary>
    [Explicit]
    [Category("PlayerBuild")]
    public class AssetBundleBuildTests : GuidTestFixture
    {
        private const string BuildFolder = "Temp/AssetBundleBuildTests";

        [NoAutoStaticsCleanup]
        private static List<string> _processed;

        private Scene _targets;
        private Scene _unreferenced;

        [SetUp]
        public void SetUpScenes()
        {
            _targets = CreateScene("Targets");
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets);
            CreateGameObject(_targets, "Cube");
            _unreferenced = CreateScene("Unreferenced", true);
            CreateGameObject(_unreferenced, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
        }

        [TearDown]
        public void DeleteBuild()
        {
            _processed = null;
            if (Directory.Exists(BuildFolder))
            {
                Directory.Delete(BuildFolder, true);
            }
        }

        /// <summary>Returns each scene that the build processed, with the objects that its registry lists.</summary>
        private static string[] BuildAndGetProcessedScenes()
        {
            _processed = new List<string>();
            Directory.CreateDirectory(BuildFolder);
            AssetBundleBuild[] bundles = new[] { "Targets", "Unreferenced" }
                .Select(name => new AssetBundleBuild { assetBundleName = name, assetNames = new[] { ScenePath(name) } }).ToArray();
            Assert.IsTrue(BuildPipeline.BuildAssetBundles(BuildFolder, bundles, BuildAssetBundleOptions.None, BuildTarget.StandaloneWindows64));
            return _processed.OrderBy(scene => scene).ToArray();
        }

        [Test]
        [Timeout(1800000)]
        public void NewReferences_ReachTheNextBuild_WithoutAChangeToTheScene([Values] bool isOpen)
        {
            string path = _targets.path;
            SaveReferenceAsset("Cube", FindRoot(_targets, "Cube"));
            SaveReferenceAsset("Lid", FindRoot(_targets, "Crate").transform.GetChild(0).gameObject);
            string lid = AssetPath("Lid");
            string lidContent = File.ReadAllText(lid);
            Assert.IsTrue(AssetDatabase.DeleteAsset(lid));
            byte[] scene = File.ReadAllBytes(path);
            if (!isOpen)
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }

            // Some version control systems make files read-only until they are checked out.
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                CollectionAssert.AreEqual(new[] { "Targets: Cube", "Unreferenced: " }, BuildAndGetProcessedScenes());
                CollectionAssert.IsEmpty(BuildAndGetProcessedScenes(), "Nothing changed.");

                File.WriteAllText(lid, lidContent);
                AssetDatabase.Refresh();
                CollectionAssert.AreEqual(new[] { "Targets: Cube, Lid" }, BuildAndGetProcessedScenes());
                CollectionAssert.IsEmpty(BuildAndGetProcessedScenes(), "Nothing changed.");

                Assert.IsTrue(AssetDatabase.DeleteAsset(lid));
                CollectionAssert.AreEqual(new[] { "Targets: Cube" }, BuildAndGetProcessedScenes());

                CollectionAssert.AreEqual(scene, File.ReadAllBytes(path), "The build wrote to the scene.");
                Assert.AreEqual(isOpen, _targets.isLoaded);
                Assert.IsFalse(_targets.isDirty);
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        /// <summary>Records each scene after the package has processed it.</summary>
        private sealed class Recorder : AssetPostprocessor
        {
            public override int GetPostprocessOrder()
            {
                return 1;
            }

            private void OnProcessScene(Scene scene, SceneImportContext sceneContext)
            {
                if (_processed != null && sceneContext.loadingReason == ProcessSceneMode.PlayerBuild)
                {
                    GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
                    IEnumerable<string> names = registry ? registry.entries.Select(entry => entry.target.name).OrderBy(name => name) : new string[0];
                    _processed.Add($"{scene.name}: {string.Join(", ", names)}");
                }
            }
        }
    }
}
