using System;
using System.Collections;
using System.Collections.Generic;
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
        private const string ReloadMarker = Key + "Reloading";

        /// <summary>Registered from code in Play Mode, so Edit Mode must not see them.</summary>
        private static readonly GUID PlayGuid = GuidTestFixture.Parse("c0de0000000000000000000000000003");

        private static readonly GUID KeptGuid = GuidTestFixture.Parse("c0de0000000000000000000000000004");

        /// <summary>A reload opens no scene, so it doesn't warn again about a GUID that two scenes share.</summary>
        [UnityTest]
        public IEnumerator Lookup_IsFullAfterADomainReload_WithoutWarnings()
        {
            if (Get("stage") == "")
            {
                GUID guid = SetUpScene();
                Scene second = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                Assert.IsTrue(EditorSceneManager.SaveScene(second, CopyPath));
                var other = new GameObject("Other");
                SceneManager.MoveGameObjectToScene(other, second);
                GuidRegistryUtility.AddEntry(GuidRegistryUtility.GetOrCreateRegistry(second), KeptGuid, other);
                var cube = GuidManager.ResolveGuid<GameObject>(guid);
                GuidRegistryUtility.AddEntry(GuidRegistryUtility.FindRegistry(cube.scene), KeptGuid, cube);
                Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

                // The log file, because nothing can listen for logs during the reload.
                SessionState.SetInt(Key + "logLength", (int)new System.IO.FileInfo(Application.consoleLogPath).Length);
                Debug.Log(ReloadMarker);
                SessionState.SetString(Key + "guid", guid.ToString());
                SessionState.SetString(Key + "stage", "reload");
                EditorUtility.RequestScriptReload();
                yield return new WaitForDomainReload();
            }

            // Read before CleanUp, which closes the scene.
            var target = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.Parse(Get("guid")));
            bool resolved = target;
            string name = resolved ? target.name : null;
            string sharedName = GuidManager.ResolveGuid(KeptGuid) ? GuidManager.ResolveGuid(KeptGuid).name : null;
            string log = ReadLog(SessionState.GetInt(Key + "logLength", 0));
            CleanUp();

            Assert.IsTrue(resolved, "The GUID doesn't resolve after the domain reload.");
            Assert.AreEqual("Cube", name);
            Assert.AreEqual("Cube", sharedName, "The reload changed which scene has the shared GUID.");
            StringAssert.Contains(ReloadMarker, log, "The Editor's log can't be read.");
            StringAssert.DoesNotContain("are already registered by", log);
        }

        /// <summary>The Editor's log file from character <paramref name="start" /> on; Latin-1, so a character is a byte.</summary>
        private static string ReadLog(int start)
        {
            using var stream = new System.IO.FileStream(Application.consoleLogPath, System.IO.FileMode.Open,
                System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
            stream.Position = start;
            using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.GetEncoding(28591));
            return reader.ReadToEnd();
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
                DisableDomainReload();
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
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(SceneManager.GetActiveScene());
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

        [UnityTest]
        public IEnumerator PlayMode_CreateGuid_LeavesTheRegistryAlone_AndEndsWithPlayMode()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "create")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                DisableDomainReload();
                SessionState.SetString(Key + "stage", "create");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                Check(() =>
                {
                    var cube = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.Parse(Get("guid")));
                    var collider = cube.GetComponent<BoxCollider>();
                    GuidRegistry registry = GuidRegistryUtility.FindRegistry(cube.scene);
                    string before = EditorJsonUtility.ToJson(registry);

                    Assert.IsTrue(GuidUtility.TryCreateGuid(collider, out GUID created, out string reason), reason);
                    SessionState.SetString(Key + "created", created.ToString());
                    Assert.AreSame(collider, GuidManager.ResolveGuid(created));
                    Assert.IsTrue(GuidUtility.TryCreateGuid(collider, out GUID again, out reason), reason);
                    Assert.AreEqual(created, again, "Create GUID gave a second GUID.");
                    Assert.AreEqual(before, EditorJsonUtility.ToJson(registry), "Create GUID wrote to the scene's registry.");

                    VisualElement popup = new GuidBadgePopup(new Object[] { collider }).CreateGUI();
                    Assert.AreEqual("play mode", popup.Q<Label>(className: "guid-popup__tag")?.text);
                    Assert.IsTrue(popup.Q<Button>(className: "guid-popup__remove").enabledSelf);

                    // Edit Mode refuses an object that isn't saved.
                    var unsaved = new GameObject("Unsaved") { hideFlags = HideFlags.DontSave };
                    bool createdForUnsaved = GuidUtility.TryCreateGuid(unsaved, out GUID unsavedGuid, out reason);
                    bool removed = GuidUtility.RemoveGuid(unsaved, unsavedGuid);
                    Object.DestroyImmediate(unsaved);
                    Assert.IsTrue(createdForUnsaved, reason);
                    Assert.IsTrue(removed, "A GUID created while playing can't be removed.");
                    Assert.IsFalse(GuidManager.IsRegistered(unsavedGuid));
                });
                yield return new ExitPlayMode();
            }

            string failure = Get("failure");
            bool createdResolves = GuidManager.IsRegistered(GuidTestFixture.Parse(Get("created")));
            bool sceneGuidResolves = GuidManager.ResolveGuid(GuidTestFixture.Parse(Get("guid")));
            CleanUp();

            Assert.IsEmpty(failure);
            Assert.IsFalse(createdResolves, "The GUID outlived Play Mode.");
            Assert.IsTrue(sceneGuidResolves, "The scene's own GUID is gone.");
        }

        [UnityTest]
        public IEnumerator PlayMode_SceneRegistriesAreReadOnly()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "readonly")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                DisableDomainReload();
                SessionState.SetString(Key + "stage", "readonly");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                Check(() =>
                {
                    GUID guid = GuidTestFixture.Parse(Get("guid"));
                    var cube = GuidManager.ResolveGuid<GameObject>(guid);
                    GuidRegistry registry = GuidRegistryUtility.FindRegistry(cube.scene);
                    string before = EditorJsonUtility.ToJson(registry);

                    Assert.IsFalse(GuidUtility.RemoveGuid(cube, guid));
                    Assert.IsTrue(GuidManager.Register(PlayGuid, cube));
                    Assert.AreEqual(1, GuidUtility.RemoveAllGuids(cube), "Only the GUID registered from code can go.");
                    CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(cube));

                    VisualElement popup = new GuidBadgePopup(new Object[] { cube.transform }).CreateGUI();
                    Assert.IsNull(popup.Q<Label>(className: "guid-popup__tag"), "A scene GUID has a tag.");
                    Assert.IsFalse(popup.Q<Button>(className: "guid-popup__remove").enabledSelf);

                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.AddEntry(registry, PlayGuid, cube));
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.RemoveEntry(registry, guid));
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.Reclaim(registry, guid, cube));
                    Assert.Throws<InvalidOperationException>(GuidRegistryUtility.MoveStrayEntries);
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.GetOrCreateRegistry(cube.scene));
                    Assert.Throws<InvalidOperationException>(() => GuidLookup.Refresh(registry));
                    Assert.AreEqual(before, EditorJsonUtility.ToJson(registry));
                    Assert.AreSame(cube, GuidManager.ResolveGuid(guid));
                });
                yield return new ExitPlayMode();
            }

            string failure = Get("failure");
            CleanUp();

            Assert.IsEmpty(failure);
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
                new GameObject("Holder").AddComponent<GuidReferenceHolder>().gameObjectRef = new GuidReference(guid);
                Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene()));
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
                GameObject holder = Array.Find(copy.GetRootGameObjects(), g => g.name == "Holder");
                SessionState.SetBool(Key + "referenceCleared", holder && !holder.GetComponent<GuidReferenceHolder>().gameObjectRef.HasGuid);
                SessionState.SetInt(Key + "cubeGuids", cube ? GuidLookup.GetGuids(cube)?.Count ?? 0 : -1);
                SessionState.SetString(Key + "stage", "exit");
                yield return new ExitPlayMode();
            }

            string original = Get("guid");
            bool resolvedOld = SessionState.GetBool(Key + "resolvedOld", true);
            bool referenceCleared = SessionState.GetBool(Key + "referenceCleared", false);
            int cubeGuids = SessionState.GetInt(Key + "cubeGuids", -1);
            string file = System.IO.File.ReadAllText(CopyPath);
            CleanUp();

            Assert.IsFalse(resolvedOld, "The original's GUID resolves in the copy.");
            Assert.IsTrue(referenceCleared, "The copy still references the original's GUID.");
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
            var cube = new GameObject("Cube", typeof(BoxCollider));
            SceneManager.MoveGameObjectToScene(cube, scene);
            Assert.IsTrue(GuidUtility.TryCreateGuid(cube, out GUID guid, out string reason), reason);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreSame(cube, GuidManager.ResolveGuid(guid), "The GUID doesn't resolve in Edit Mode.");
            return guid;
        }

        /// <summary>Until <see cref="CleanUp" />, which puts the user's setting back.</summary>
        private static void DisableDomainReload()
        {
            SessionState.SetInt(Key + "options", (int)EditorSettings.enterPlayModeOptions);
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        }

        /// <summary>Runs checks in Play Mode and keeps a failure for later, so the test always leaves Play Mode.</summary>
        private static void Check(Action checks)
        {
            try
            {
                checks();
            }
            catch (Exception e)
            {
                SessionState.SetString(Key + "failure", e.ToString());
            }
        }

        private static void CleanUp()
        {
            if (SessionState.GetInt(Key + "options", -1) is var options and >= 0)
            {
                EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)options;
            }

            foreach (string name in new[] { "stage", "guid", "created", "failure" })
            {
                SessionState.EraseString(Key + name);
            }

            foreach (string name in new[] { "playCubeLive", "playCubeInPlayScene", "callbackRan", "resolvedOld", "referenceCleared" })
            {
                SessionState.EraseBool(Key + name);
            }

            foreach (string name in new[] { "options", "playCount", "cubeGuids", "logLength" })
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
