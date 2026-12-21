using System.Collections;
using System.Collections.Generic;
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
    ///     The Editor's lookup across a domain reload and across Play Mode, and scenes that only Play Mode loads. A
    ///     domain reload starts each test over, so the tests keep their state in <see cref="SessionState" /> and don't
    ///     use <see cref="GuidTestFixture" />, whose set-up would run again after the reload.
    /// </summary>
    public class GuidLookupReloadTests
    {
        private const string Folder = "Assets/__GuidLookupReloadTests";
        private const string ScenePath = Folder + "/Reload.unity";
        private const string CopyPath = Folder + "/Copy.unity";
        private const string Key = "GuidLookupReloadTests.";

        /// <summary>Registered from code in Play Mode, so Edit Mode must not see them.</summary>
        private static readonly GUID PlayGuid = GuidTestFixture.Parse("c0de0000000000000000000000000003");

        private static readonly GUID KeptGuid = GuidTestFixture.Parse("c0de0000000000000000000000000004");

        [UnityTest]
        public IEnumerator Lookup_IsFullAfterADomainReload()
        {
            if (Get("stage") == "")
            {
                GUID guid = SetUpScene();
                SessionState.SetString(Key + "guid", guid.ToString());
                SessionState.SetString(Key + "stage", "reload");
                EditorUtility.RequestScriptReload();
                yield return new WaitForDomainReload();
            }

            // Read before CleanUp, which closes the scene.
            var target = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.Parse(Get("guid")));
            bool resolved = target;
            string name = resolved ? target.name : null;
            CleanUp();

            Assert.IsTrue(resolved, "The GUID doesn't resolve after the domain reload.");
            Assert.AreEqual("Cube", name);
        }

        [UnityTest]
        public IEnumerator PlayMode_WithoutDomainReload_HoldsNoEditModeObjects()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "play")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                GUID guid = SetUpScene();
                Assert.AreEqual(1, GuidLookup.Count, "The Edit Mode lookup holds the registry's GUID.");

                SessionState.SetString(Key + "guid", guid.ToString());
                SessionState.SetInt(Key + "options", (int)EditorSettings.enterPlayModeOptions);
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                SessionState.SetString(Key + "stage", "play");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                // One frame, so every Awake of the scene has run.
                yield return null;
                var cube = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.Parse(Get("guid")));
                SessionState.SetBool(Key + "playCubeLive", cube);
                SessionState.SetBool(Key + "playCubeInPlayScene", cube && cube.scene.path == ScenePath);
                SessionState.SetInt(Key + "playCount", GuidLookup.Count);
                SessionState.SetString(Key + "stage", "exit");
                yield return new ExitPlayMode();
            }

            // Read before CleanUp, which closes the scene.
            bool editCubeLive = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.Parse(Get("guid")));
            bool playCubeLive = SessionState.GetBool(Key + "playCubeLive", false);
            bool playCubeInPlayScene = SessionState.GetBool(Key + "playCubeInPlayScene", false);
            int playCount = SessionState.GetInt(Key + "playCount", -1);
            CleanUp();

            Assert.IsTrue(playCubeLive, "In Play Mode, the registry's GUID doesn't resolve to a live object.");
            Assert.IsTrue(playCubeInPlayScene, "In Play Mode, the GUID resolves outside the loaded scene.");
            Assert.AreEqual(1, playCount, "Play Mode holds GUIDs other than its registry's.");
            Assert.IsTrue(editCubeLive, "Back in Edit Mode, the lookup wasn't filled again.");
        }

        [UnityTest]
        public IEnumerator EditMode_HoldsNothingFromPlayMode()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "leave")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                GUID guid = SetUpScene();
                SessionState.SetString(Key + "guid", guid.ToString());
                SessionState.SetString(Key + "stage", "leave");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                var sceneObject = new GameObject("Play");
                var kept = new GameObject("Kept");
                Object.DontDestroyOnLoad(kept);
                Assert.IsTrue(GuidManager.Register(PlayGuid, sceneObject));
                Assert.IsTrue(GuidManager.Register(KeptGuid, kept));
                GuidManager.RemoveUnregisteredCallback(GuidTestFixture.Parse(Get("guid")),
                    () => SessionState.SetBool(Key + "callbackRan", true));
                yield return new ExitPlayMode();
            }

            bool playGuid = GuidManager.IsRegistered(PlayGuid);
            bool keptGuid = GuidManager.IsRegistered(KeptGuid);
            int count = GuidLookup.Count;
            bool callbackRan = SessionState.GetBool(Key + "callbackRan", false);

            // A callback kept from Play Mode would run on the next Edit Mode removal.
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(SceneManager.GetActiveScene());
            GameObject cube = (GameObject)registry.entries[0].target;
            GuidUtility.RemoveGuid(cube, GuidTestFixture.Parse(Get("guid")));
            bool callbackRanInEditMode = SessionState.GetBool(Key + "callbackRan", false) && !callbackRan;
            CleanUp();

            var leaks = new List<string>();
            if (playGuid) leaks.Add("a GUID registered in Play Mode");
            if (keptGuid) leaks.Add("a GUID registered in Play Mode on a DontDestroyOnLoad object");
            if (count != 1) leaks.Add($"{count} GUIDs instead of its registry's one");
            if (callbackRan) leaks.Add("a Play Mode callback ran while leaving Play Mode");
            if (callbackRanInEditMode) leaks.Add("a Play Mode callback ran in Edit Mode");
            Assert.IsEmpty(leaks, "Edit Mode holds Play Mode state: " + string.Join("; ", leaks));
        }

        /// <summary>Scenes that Play Mode loads without the Editor ever opening them are repaired as they load.</summary>
        [UnityTest]
        public IEnumerator PlayMode_LoadingAnUnopenedCopy_RegistersNoGuids()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "copy")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                GUID guid = SetUpScene();
                Assert.IsTrue(AssetDatabase.CopyAsset(ScenePath, CopyPath));
                SessionState.SetString(Key + "guid", guid.ToString());

                // Play Mode starts from an untitled scene, so only Play Mode ever loads the copy.
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetString(Key + "stage", "copy");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                AsyncOperation load = EditorSceneManager.LoadSceneAsyncInPlayMode(CopyPath,
                    new LoadSceneParameters(LoadSceneMode.Additive));
                while (!load.isDone)
                {
                    yield return null;
                }

                yield return null;
                Scene copy = SceneManager.GetSceneByPath(CopyPath);
                GameObject cube = System.Array.Find(copy.GetRootGameObjects(), g => g.name == "Cube");
                SessionState.SetBool(Key + "resolvedOld", GuidLookup.TryResolve(GuidTestFixture.Parse(Get("guid")), out _));
                SessionState.SetInt(Key + "cubeGuids", cube ? GuidLookup.GetGuids(cube)?.Count ?? 0 : -1);
                SessionState.SetString(Key + "stage", "exit");
                yield return new ExitPlayMode();
            }

            string original = Get("guid");
            bool resolvedOld = SessionState.GetBool(Key + "resolvedOld", true);
            int cubeGuids = SessionState.GetInt(Key + "cubeGuids", -1);
            string file = System.IO.File.ReadAllText(CopyPath);
            CleanUp();

            Assert.IsFalse(resolvedOld, "The original's GUID resolves in the copy.");
            Assert.AreEqual(0, cubeGuids, "The copy's cube has GUIDs registered (-1: the cube wasn't found).");
            StringAssert.Contains(original, file, "Play Mode must not change the file.");
        }

        [TearDown]
        public void TearDown()
        {
            // Only once the test is over: a domain reload or Play Mode doesn't end it.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "")
            {
                CleanUp();
            }
        }

        /// <summary>
        ///     Opens a saved scene with a cube that has a GUID, which already resolves.
        /// </summary>
        private static GUID SetUpScene()
        {
            CleanUp();
            AssetDatabase.CreateFolder("Assets", "__GuidLookupReloadTests");
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, ScenePath));
            var cube = new GameObject("Cube");
            SceneManager.MoveGameObjectToScene(cube, scene);
            Assert.IsTrue(GuidUtility.TryCreateGuid(cube, out GUID guid, out string reason), reason);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreSame(cube, GuidManager.ResolveGuid(guid), "The GUID doesn't resolve in Edit Mode.");
            return guid;
        }

        private static void CleanUp()
        {
            if (SessionState.GetInt(Key + "options", -1) is var options and >= 0)
            {
                EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)options;
            }

            foreach (string name in new[] { "stage", "guid" })
            {
                SessionState.EraseString(Key + name);
            }

            foreach (string name in new[] { "playCubeLive", "playCubeInPlayScene", "callbackRan", "resolvedOld" })
            {
                SessionState.EraseBool(Key + name);
            }

            foreach (string name in new[] { "options", "playCount", "cubeGuids" })
            {
                SessionState.EraseInt(Key + name);
            }

            if (AssetDatabase.IsValidFolder(Folder))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Folder);
            }
        }

        private static string Get(string name)
        {
            return SessionState.GetString(Key + name, "");
        }
    }
}
