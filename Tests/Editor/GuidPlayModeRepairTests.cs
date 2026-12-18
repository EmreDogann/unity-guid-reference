using System.Collections;
using System.IO;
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
    ///     Scenes that Play Mode loads without the Editor ever opening them are repaired as they load. The test
    ///     enters and leaves Play Mode, which reloads the domain, so it keeps its state in <see cref="SessionState" />
    ///     and doesn't use <see cref="GuidTestFixture" />, whose set-up would run again after the reload.
    /// </summary>
    public class GuidPlayModeRepairTests
    {
        private const string Folder = "Assets/__GuidPlayModeRepairTests";
        private const string Key = "GuidPlayModeRepairTests.";

        [UnityTest]
        public IEnumerator PlayMode_LoadingAnUnopenedCopy_RegistersNoGuids()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "play")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                SetUpCopy();
                SessionState.SetString(Key + "stage", "play");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                AsyncOperation load = EditorSceneManager.LoadSceneAsyncInPlayMode(Get("path"),
                    new LoadSceneParameters(LoadSceneMode.Additive));
                while (!load.isDone)
                {
                    yield return null;
                }

                yield return null;
                Scene copy = SceneManager.GetSceneByPath(Get("path"));
                GameObject cube = System.Array.Find(copy.GetRootGameObjects(), g => g.name == "Cube");
                SessionState.SetBool(Key + "resolvedOld", GuidLookup.TryResolve(GuidTestFixture.Parse(Get("original")), out _));
                SessionState.SetInt(Key + "cubeGuids", cube ? GuidLookup.GetGuids(cube).Count : -1);
                SessionState.SetString(Key + "stage", "exit");
                yield return new ExitPlayMode();
            }

            string original = Get("original");
            bool resolvedOld = SessionState.GetBool(Key + "resolvedOld", true);
            int cubeGuids = SessionState.GetInt(Key + "cubeGuids", -1);
            string file = File.ReadAllText(Get("path"));
            CleanUp();

            Assert.IsFalse(resolvedOld, "The original's GUID resolves in the copy.");
            Assert.AreEqual(0, cubeGuids, "The copy's cube has GUIDs registered (-1: the cube wasn't found).");
            StringAssert.Contains(original, file, "Play Mode must not change the file.");
        }

        [TearDown]
        public void TearDown()
        {
            // Only once the test is over: a domain reload doesn't end it.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && SessionState.GetString(Key + "stage", "") == "")
            {
                CleanUp();
            }
        }

        private static void SetUpCopy()
        {
            CleanUp();
            AssetDatabase.CreateFolder("Assets", "__GuidPlayModeRepairTests");
            Scene original = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(original, $"{Folder}/A.unity"));
            var cube = new GameObject("Cube");
            SceneManager.MoveGameObjectToScene(cube, original);
            Assert.IsTrue(GuidUtility.TryCreateGuid(cube, out GUID originalGuid, out string reason), reason);
            Assert.IsTrue(EditorSceneManager.SaveScene(original));

            string copyPath = $"{Folder}/B.unity";
            Assert.IsTrue(AssetDatabase.CopyAsset(original.path, copyPath));
            SessionState.SetString(Key + "path", copyPath);
            SessionState.SetString(Key + "original", originalGuid.ToString());

            // Play Mode starts from an untitled scene, so only Play Mode ever loads the copy.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        private static void CleanUp()
        {
            foreach (string name in new[] { "stage", "path", "original" })
            {
                SessionState.EraseString(Key + name);
            }

            SessionState.EraseBool(Key + "resolvedOld");
            SessionState.EraseInt(Key + "cubeGuids");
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
