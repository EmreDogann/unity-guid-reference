using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>Only for Play Mode, so Edit Mode must not see them.</summary>
        private static readonly GUID PlayGuid = GuidTestFixture.ParseGuid("c0de0000000000000000000000000003");

        private static readonly GUID KeptGuid = GuidTestFixture.ParseGuid("c0de0000000000000000000000000004");

        /// <summary>
        ///     If two scenes share a GUID, the warning is shown when a scene is opened. A script reload opens no scene,
        ///     so it must not show the warning again.
        /// </summary>
        [UnityTest]
        public IEnumerator Lookup_IsFullAfterADomainReload_WithoutWarnings()
        {
            if (GetSavedState("stage") == "")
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

                // The test reads the Editor's log file, because no code can listen for log messages during the reload.
                SessionState.SetInt(Key + "logLength", (int)new System.IO.FileInfo(Application.consoleLogPath).Length);
                Debug.Log(ReloadMarker);
                SessionState.SetString(Key + "guid", guid.ToString());
                SessionState.SetString(Key + "stage", "reload");
                EditorUtility.RequestScriptReload();
                yield return new WaitForDomainReload();
            }

            // These values have to be read first, because CleanUp closes the scene.
            var target = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.ParseGuid(GetSavedState("guid")));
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

        /// <summary>
        ///     Reads the Editor's log file from a byte position to its end. In Latin-1, each byte is one character, so
        ///     the text can start at any byte.
        /// </summary>
        private static string ReadLog(int start)
        {
            using var stream = new System.IO.FileStream(Application.consoleLogPath, System.IO.FileMode.Open,
                System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
            stream.Position = start;
            using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.GetEncoding(28591));
            return reader.ReadToEnd();
        }

        [UnityTest]
        public IEnumerator Scan_StartsAgain_AfterADomainReload()
        {
            if (GetSavedState("stage") == "")
            {
                SetUpReferencedScene();
                System.IO.File.Delete("Library/GuidReferenceIndex.bin");
                GuidReferenceIndex.StartBackgroundScan(0);
                SessionState.SetString(Key + "stage", "scan");
                EditorUtility.RequestScriptReload();
                yield return new WaitForDomainReload();
            }

            // This loop never asks for the index itself, so only the background scan can create it.
            for (double end = EditorApplication.timeSinceStartup + 60; GuidReferenceIndex.Existing == null && EditorApplication.timeSinceStartup < end;)
            {
                yield return null;
            }

            GuidReferenceIndex index = GuidReferenceIndex.Existing;
            bool hasScene = index != null && index.Files.ContainsKey(ScenePath);
            int files = index?.Files.Count ?? 0;
            int expected = GuidReferenceIndex.BuildFromAllFiles().Files.Count;
            CleanUp();

            Assert.IsNotNull(index, "No scan ran after the reload.");
            Assert.IsTrue(hasScene);
            Assert.AreEqual(expected, files);
        }

        [UnityTest]
        public IEnumerator PlayMode_WithoutDomainReload_HoldsNoEditModeObjects()
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "play")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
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
                // After one frame, every object in the scene has run its Awake.
                yield return null;
                var cube = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.ParseGuid(GetSavedState("guid")));
                SessionState.SetBool(Key + "playCubeLive", cube);
                SessionState.SetBool(Key + "playCubeInPlayScene", cube && cube.scene.path == ScenePath);
                SessionState.SetInt(Key + "playCount", GuidLookup.Count);
                SessionState.SetString(Key + "stage", "exit");
                yield return new ExitPlayMode();
            }

            // These values have to be read first, because CleanUp closes the scene.
            bool editCubeLive = GuidManager.ResolveGuid<GameObject>(GuidTestFixture.ParseGuid(GetSavedState("guid")));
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
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "leave")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                GUID guid = SetUpScene();
                SessionState.SetString(Key + "guid", guid.ToString());
                SessionState.SetString(Key + "stage", "leave");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;

                // An object that moves to DontDestroyOnLoad outlives its scene, and keeps its GUID while playing.
                Scene departing = SceneManager.CreateScene("Departing");
                var kept = new GameObject("Kept");
                var root = new GameObject(GuidRegistry.ObjectName);
                SceneManager.MoveGameObjectToScene(kept, departing);
                SceneManager.MoveGameObjectToScene(root, departing);
                root.SetActive(false);
                root.AddComponent<GuidRegistry>().entries.Add(new GuidRegistry.Entry { guid = KeptGuid.ToString(), target = kept });
                root.SetActive(true);
                Object.DontDestroyOnLoad(kept);
                yield return SceneManager.UnloadSceneAsync(departing);
                SessionState.SetBool(Key + "keptInPlay", GuidManager.ResolveGuid(KeptGuid) == kept);
                GuidManager.Register(PlayGuid, new GameObject("Play"));

                GuidManager.RemoveUnregisteredCallback(GuidTestFixture.ParseGuid(GetSavedState("guid")),
                    () => SessionState.SetBool(Key + "callbackRan", true));
                yield return new ExitPlayMode();
            }

            bool keptInPlay = SessionState.GetBool(Key + "keptInPlay", false);
            bool keptGuid = GuidManager.IsRegistered(KeptGuid);
            bool playGuid = GuidManager.IsRegistered(PlayGuid);
            int count = GuidLookup.Count;
            bool callbackRan = SessionState.GetBool(Key + "callbackRan", false);

            // If a callback from Play Mode was still registered, removing the GUID in Edit Mode would call it.
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(SceneManager.GetActiveScene());
            GameObject cube = (GameObject)registry.entries[0].target;
            GuidUtility.RemoveGuid(cube, GuidTestFixture.ParseGuid(GetSavedState("guid")));
            bool callbackRanInEditMode = SessionState.GetBool(Key + "callbackRan", false) && !callbackRan;
            CleanUp();

            Assert.IsTrue(keptInPlay, "The DontDestroyOnLoad object lost its GUID with its scene.");
            var leaks = new List<string>();
            if (keptGuid) leaks.Add("the GUID of a DontDestroyOnLoad object");
            if (playGuid) leaks.Add("a GUID registered in Play Mode");
            if (count != 1) leaks.Add($"{count} GUIDs instead of its registry's one");
            if (callbackRan) leaks.Add("a Play Mode callback ran while leaving Play Mode");
            if (callbackRanInEditMode) leaks.Add("a Play Mode callback ran in Edit Mode");
            Assert.IsEmpty(leaks, "Edit Mode holds Play Mode state: " + string.Join("; ", leaks));
        }

        [UnityTest]
        public IEnumerator PlayMode_CreatesNoGuids_ButAssignsExistingOnes()
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "create")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                DisableDomainReload();
                SessionState.SetString(Key + "stage", "create");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                RunAndSaveFailure(() =>
                {
                    GUID guid = GuidTestFixture.ParseGuid(GetSavedState("guid"));
                    var cube = GuidManager.ResolveGuid<GameObject>(guid);
                    var collider = cube.GetComponent<BoxCollider>();
                    GuidRegistry registry = GuidRegistryUtility.FindRegistry(cube.scene);
                    string before = EditorJsonUtility.ToJson(registry);

                    Assert.IsFalse(GuidUtility.TryGetOrComputeGuid(collider, out _, out string reason));
                    Assert.AreEqual(GuidUtility.PlayModeMessage, reason);
                    Assert.IsTrue(GuidUtility.TryGetOrComputeGuid(cube, out GUID existing, out reason), reason);
                    Assert.AreEqual(guid, existing);

                    var holder = new GameObject("Holder").AddComponent<GuidReferenceHolder>();
                    using var serializedObject = new SerializedObject(holder);
                    Assert.IsFalse(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty(nameof(GuidReferenceHolder.colliderRef)), collider, out reason));
                    Assert.AreEqual(GuidUtility.PlayModeMessage, reason);
                    Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty(nameof(GuidReferenceHolder.gameObjectRef)), cube, out reason), reason);
                    Assert.AreEqual(guid, holder.gameObjectRef.Guid);
                    Assert.AreEqual(before, EditorJsonUtility.ToJson(registry), "Playing wrote to the scene's registry.");
                });
                yield return new ExitPlayMode();
            }

            string failure = GetSavedState("failure");
            bool sceneGuidResolves = GuidManager.ResolveGuid(GuidTestFixture.ParseGuid(GetSavedState("guid")));
            CleanUp();

            Assert.IsEmpty(failure);
            Assert.IsTrue(sceneGuidResolves, "The scene's own GUID is gone.");
        }

        [UnityTest]
        public IEnumerator PlayMode_SceneRegistriesAreReadOnly()
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "readonly")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                DisableDomainReload();
                SessionState.SetString(Key + "stage", "readonly");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                RunAndSaveFailure(() =>
                {
                    GUID guid = GuidTestFixture.ParseGuid(GetSavedState("guid"));
                    var cube = GuidManager.ResolveGuid<GameObject>(guid);
                    GuidRegistry registry = GuidRegistryUtility.FindRegistry(cube.scene);
                    string before = EditorJsonUtility.ToJson(registry);

                    Assert.IsFalse(GuidUtility.RemoveGuid(cube, guid));
                    CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(cube));

                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.AddEntry(registry, PlayGuid, cube));
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.RemoveEntry(registry, guid, cube));
                    Assert.Throws<InvalidOperationException>(GuidRegistryUtility.MoveStrayEntries);
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.GetOrCreateRegistry(cube.scene));
                    Assert.Throws<InvalidOperationException>(() => GuidLookup.RefreshRegistries(new[] { registry }));
                    Assert.AreEqual(before, EditorJsonUtility.ToJson(registry));
                    Assert.AreSame(cube, GuidManager.ResolveGuid(guid));
                });
                yield return new ExitPlayMode();
            }

            string failure = GetSavedState("failure");
            CleanUp();

            Assert.IsEmpty(failure);
        }

        /// <summary>
        ///     A copied scene that was never opened in the Editor has to be repaired when Play Mode loads it.
        /// </summary>
        [UnityTest]
        public IEnumerator PlayMode_LoadingAnUnopenedCopy_RegistersNoGuids()
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "copy")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                GUID guid = SetUpScene();
                new GameObject("Holder").AddComponent<GuidReferenceHolder>().gameObjectRef = new GuidReference(guid);
                Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene()));
                Assert.IsTrue(AssetDatabase.CopyAsset(ScenePath, CopyPath));
                SessionState.SetString(Key + "guid", guid.ToString());

                // Play Mode starts in an untitled scene, so the copy is only ever loaded by Play Mode.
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
                SessionState.SetBool(Key + "resolvedOld", GuidLookup.TryResolve(GuidTestFixture.ParseGuid(GetSavedState("guid")), out _));
                GameObject holder = Array.Find(copy.GetRootGameObjects(), g => g.name == "Holder");
                SessionState.SetBool(Key + "referenceCleared", holder && !holder.GetComponent<GuidReferenceHolder>().gameObjectRef.HasGuid);
                SessionState.SetInt(Key + "cubeGuids", cube ? GuidLookup.GetGuids(cube)?.Count ?? 0 : -1);
                SessionState.SetString(Key + "stage", "exit");
                yield return new ExitPlayMode();
            }

            string original = GetSavedState("guid");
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

        /// <summary>
        ///     The scene is saved without a registry, so its GUIDs are only known from the references to its objects.
        /// </summary>
        [UnityTest]
        public IEnumerator PlayMode_ResolvesReferencedObjects([Values(EnterPlayModeOptions.None, EnterPlayModeOptions.DisableDomainReload,
            EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload)] EnterPlayModeOptions options)
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "referenced")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                SetUpReferencedScene();
                SetPlayModeOptions(options);
                SessionState.SetString(Key + "stage", "referenced");

                // A scan with 0 threads doesn't read anything until something waits for it, so entering Play Mode has
                // to finish it.
                GuidReferenceIndex.StartBackgroundScan(0);
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                GameObject singleton = null;
                Scene scene = SceneManager.GetSceneByPath(ScenePath);
                RunAndSaveFailure(() =>
                {
                    Assert.IsNull(GuidReferenceIndex.BackgroundScan);
                    Assert.IsNotNull(GuidReferenceIndex.Existing);
                    GameObject cube = FindRootOrNull(scene, "Cube");
                    var asker = FindRootOrNull(scene, "Asker").GetComponent<AwakeReference>();
                    Assert.AreSame(cube, asker.Resolved, "The target's own scene can't resolve it in Awake.");
                    Assert.AreSame(cube, GuidManager.ResolveGuid(asker.reference.Guid));
                    Assert.IsTrue(GuidManager.TryGetGuid(cube, out GUID guid));
                    Assert.AreEqual(asker.reference.Guid, guid);

                    var kept = Object.FindAnyObjectByType<BoxCollider>().GetComponent<AwakeReference>();
                    singleton = kept.gameObject;
                    Assert.AreNotEqual(scene, singleton.scene);
                    Assert.AreSame(singleton, kept.Resolved, "An object that Awake moved to DontDestroyOnLoad doesn't resolve.");
                });

                SceneManager.CreateScene("Other");
                yield return SceneManager.UnloadSceneAsync(scene);
                RunAndSaveFailure(() =>
                {
                    Assert.AreSame(singleton, GuidManager.ResolveGuid(singleton.GetComponent<AwakeReference>().reference.Guid),
                        "The object lost its GUID with its scene.");
                    Assert.IsNull(GuidManager.ResolveGuid(GuidTestFixture.ParseGuid(GetSavedState("guid"))));
                });
                yield return new ExitPlayMode();
            }

            string failure = GetSavedState("failure");
            Scene edited = SceneManager.GetSceneByPath(ScenePath);
            bool unchanged = !edited.isDirty && !GuidRegistryUtility.FindRegistry(edited);
            bool resolves = GuidManager.ResolveGuid(GuidTestFixture.ParseGuid(GetSavedState("guid"))) == FindRootOrNull(edited, "Cube");
            CleanUp();

            Assert.IsEmpty(failure);
            Assert.IsTrue(unchanged, "Play Mode left a registry in the scene.");
            Assert.IsTrue(resolves, "Back in Edit Mode, the GUID doesn't resolve.");
        }

        [UnityTest]
        public IEnumerator PlayMode_LoadingAScene_ResolvesItsReferencedObjects()
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "load")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                GuidReference reference = SetUpReferencedScene();
                Scene owner = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                new GameObject("Holder").AddComponent<GuidReferenceHolder>().gameObjectRef = reference;
                Assert.IsTrue(EditorSceneManager.SaveScene(owner, CopyPath));
                SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload);
                SessionState.SetString(Key + "stage", "load");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                GuidReference reference = Object.FindAnyObjectByType<GuidReferenceHolder>().gameObjectRef;
                GameObject before = reference.GameObject;
                var inAwake = new List<GameObject>();
                Action onAwake = () => inAwake.Add(reference.GameObject);
                var load = new LoadSceneParameters(LoadSceneMode.Additive);

                AwakeReference.Awoken += onAwake;
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, load);
                AwakeReference.Awoken -= onAwake;
                Scene first = SceneManager.GetSceneAt(1);

                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("already registered by 'Reload'"));
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, load);
                Scene second = SceneManager.GetSceneAt(2);
                RunAndSaveFailure(() =>
                {
                    Assert.IsNull(before);
                    Assert.AreSame(FindRootOrNull(first, "Cube"), inAwake[0], "The loading scene's Awake still sees an unresolved reference.");
                    Assert.AreSame(FindRootOrNull(first, "Cube"), reference.GameObject);
                });

                yield return SceneManager.UnloadSceneAsync(first);
                RunAndSaveFailure(() => Assert.AreSame(FindRootOrNull(second, "Cube"), reference.GameObject, "The second copy doesn't take over."));
                yield return new ExitPlayMode();
            }

            string failure = GetSavedState("failure");
            CleanUp();
            Assert.IsEmpty(failure);
        }

        /// <summary>
        ///     When a scene unloads, its registry is destroyed before the other objects. A lookup at that moment must
        ///     not search the scene for them.
        /// </summary>
        [UnityTest]
        public IEnumerator PlayMode_UnloadingAScene_DoesntSearchIt()
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "unload")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                Scene scene = SceneManager.GetActiveScene();
                using var serializedObject = new SerializedObject(new GameObject("Asker").AddComponent<AwakeReference>());
                Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty("reference"), FindRootOrNull(scene, "Cube"), out string reason), reason);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload);
                SessionState.SetString(Key + "stage", "unload");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Additive));
                GUID guid = GuidTestFixture.ParseGuid(GetSavedState("guid"));
                int searches = ReferencedObjects.SceneSearchCount;
                var inCallback = new List<Object>();
                RunAndSaveFailure(() => Assert.IsNotNull(GuidManager.ResolveGuid(guid, () => inCallback.Add(GuidManager.ResolveGuid(guid)))));

                yield return SceneManager.UnloadSceneAsync(SceneManager.GetSceneByPath(ScenePath));
                RunAndSaveFailure(() =>
                {
                    CollectionAssert.AreEqual(new Object[] { null }, inCallback, "The callback runs once, when the GUID no longer resolves.");
                    Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
                });
                yield return new ExitPlayMode();
            }

            string failure = GetSavedState("failure");
            CleanUp();
            Assert.IsEmpty(failure);
        }

        /// <summary>
        ///     Opens a saved scene without a registry and returns the reference to its cube. In their Awake, one object
        ///     resolves this reference, and another one moves to DontDestroyOnLoad before it resolves a reference to
        ///     itself.
        /// </summary>
        private static GuidReference SetUpReferencedScene()
        {
            SessionState.SetString(Key + "guid", SetUpScene().ToString());
            Scene scene = SceneManager.GetActiveScene();
            GameObject cube = FindRootOrNull(scene, "Cube");
            Object.DestroyImmediate(cube.GetComponent<BoxCollider>());
            var asker = new GameObject("Asker").AddComponent<AwakeReference>();
            var singleton = new GameObject("Singleton", typeof(BoxCollider)).AddComponent<AwakeReference>();
            singleton.dontDestroyOnLoad = true;
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            foreach ((AwakeReference holder, GameObject target) in new[] { (asker, cube), (singleton, singleton.gameObject) })
            {
                using var serializedObject = new SerializedObject(holder);
                Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty("reference"), target, out string reason), reason);
            }

            // The references are in the same scene as their targets, so assigning them has added entries. Saving would add
            // them again if the registry was removed in another way.
            GuidRegistryRemover.RemoveAll(new List<string>());
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            return asker.reference;
        }

        /// <summary>
        ///     Objects that were found before a script reload are still known afterwards. Only a deleted object is
        ///     searched for once, and an undo can still bring it back.
        /// </summary>
        [UnityTest]
        public IEnumerator FoundObjects_ResolveAfterADomainReload_WithoutANewSearch([Values] bool deleteOne)
        {
            if (GetSavedState("stage") == "")
            {
                GuidReference saved = SetUpReferencedScene();
                Assert.IsNotNull(GuidReferenceIndex.Current);
                Scene scene = SceneManager.GetActiveScene();
                var holder = new GameObject("Holder").AddComponent<GuidReferenceHolder>();
                holder.array = new[] { new GuidReference() };
                var deleted = new GameObject("Deleted");
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                using (var serializedObject = new SerializedObject(holder))
                {
                    foreach ((string path, Object target) in new (string, Object)[]
                                 { ("colliderRef", FindRootOrNull(scene, "Singleton").GetComponent<BoxCollider>()), ("array.Array.data[0]", deleted) })
                    {
                        Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty(path), target, out string reason), reason);
                    }
                }

                // No saved file has these targets, so they are only known from being read here.
                Object.DestroyImmediate(GuidRegistryUtility.FindRegistry(scene).gameObject);
                var script = FindRootOrNull(scene, "Asker").GetComponent<AwakeReference>();
                string line = CachedTarget.FormatReferenceLine(PlayGuid, script);
                SessionState.SetString(Key + "created", line);
                Assert.AreSame(script, GuidLookup.ResolveAs(PlayGuid, typeof(AwakeReference), cachedTarget: line));
                Assert.IsTrue(saved.GameObject && holder.colliderRef.Component && holder.array[0].GameObject);
                if (deleteOne)
                {
                    // The dialog could appear before the reload, and would stop the test run.
                    GuidDeleteWarning.Ask = _ => false;
                    Undo.DestroyObjectImmediate(deleted);
                }

                SessionState.SetString(Key + "stage", "found");
                EditorUtility.RequestScriptReload();
                yield return new WaitForDomainReload();
            }

            Scene reloaded = SceneManager.GetActiveScene();
            var asker = FindRootOrNull(reloaded, "Asker").GetComponent<AwakeReference>();
            var unsaved = FindRootOrNull(reloaded, "Holder").GetComponent<GuidReferenceHolder>();
            Object foundScript = GuidLookup.ResolveAs(PlayGuid, typeof(AwakeReference), cachedTarget: GetSavedState("created"));
            Object[] found = { asker.reference.GameObject, unsaved.colliderRef.Component, foundScript };
            Object[] expected = { FindRootOrNull(reloaded, "Cube"), FindRootOrNull(reloaded, "Singleton").GetComponent<BoxCollider>(), asker };
            bool allFound = found.SequenceEqual(expected);
            bool missing = !unsaved.array[0].GameObject;
            int searches = ReferencedObjects.SceneSearchCount;

            if (deleteOne)
            {
                Undo.PerformUndo();
            }

            yield return null;
            yield return null;
            bool restored = unsaved.array[0].GameObject;
            int searchesAfterUndo = ReferencedObjects.SceneSearchCount;
            CleanUp();

            Assert.IsTrue(allFound);
            Assert.AreEqual(deleteOne, missing);
            Assert.AreEqual(deleteOne ? 1 : 0, searches);
            Assert.IsTrue(restored);
            Assert.AreEqual(searches, searchesAfterUndo);
        }

        /// <summary>
        ///     Nothing reads the unsaved reference after the reload or in Play Mode, so its target has to be remembered
        ///     until the object is moved.
        /// </summary>
        [UnityTest]
        public IEnumerator TargetOfAnUnsavedReference_IsFollowed_Afterwards([Values] bool playMode)
        {
            // An earlier run may have failed in Play Mode and left its state behind.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "unsaved")
            {
                CleanUp();
            }

            if (GetSavedState("stage") == "")
            {
                SetUpScene();
                var target = new GameObject("Target");
                Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene()));
                Scene owner = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                var holder = new GameObject("Holder").AddComponent<GuidReferenceHolder>();
                SceneManager.MoveGameObjectToScene(holder.gameObject, owner);
                Assert.IsTrue(EditorSceneManager.SaveScene(owner, CopyPath));
                SessionState.SetString(Key + "guid", GuidTestFixture.AssignReference(holder, "gameObjectRef", target).ToString());
                if (playMode)
                {
                    SetPlayModeOptions(EnterPlayModeOptions.None);
                    SessionState.SetString(Key + "stage", "unsaved");
                    yield return new EnterPlayMode();
                }
                else
                {
                    SessionState.SetString(Key + "stage", "reloaded");
                    EditorUtility.RequestScriptReload();
                    yield return new WaitForDomainReload();
                }
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                SessionState.SetString(Key + "stage", "reloaded");
                yield return new ExitPlayMode();
            }

            // The open scenes are searched on the first update.
            yield return null;
            yield return null;
            Scene destination = SceneManager.GetSceneByPath(CopyPath);
            GameObject moved = FindRootOrNull(SceneManager.GetSceneByPath(ScenePath), "Target");
            Undo.MoveGameObjectToScene(moved, destination, "Move");
            yield return null;
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(destination);
            string[] entries = registry ? registry.entries.Select(entry => entry.guid).ToArray() : Array.Empty<string>();
            bool resolves = FindRootOrNull(destination, "Holder").GetComponent<GuidReferenceHolder>().gameObjectRef.GameObject == moved;
            string guid = GetSavedState("guid");
            CleanUp();

            CollectionAssert.AreEqual(new[] { guid }, entries);
            Assert.IsTrue(resolves);
        }

        private static GameObject FindRootOrNull(Scene scene, string name)
        {
            return Array.Find(scene.GetRootGameObjects(), root => root.name == name);
        }

        [TearDown]
        public void TearDown()
        {
            // Unity also calls this around a domain reload or Play Mode, when the test isn't over yet.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && GetSavedState("stage") == "")
            {
                CleanUp();
            }
        }

        /// <summary>Opens a saved scene with a cube that has a GUID, and returns the GUID.</summary>
        private static GUID SetUpScene()
        {
            CleanUp();
            AssetDatabase.CreateFolder("Assets", "__GuidLookupReloadTests");
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, ScenePath));
            var cube = new GameObject("Cube", typeof(BoxCollider));
            SceneManager.MoveGameObjectToScene(cube, scene);
            Assert.IsTrue(GuidUtility.TryGetOrComputeGuid(cube, out GUID guid, out string reason), reason);
            GuidUtility.AddGuidToRegistry(cube, guid);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreSame(cube, GuidManager.ResolveGuid(guid), "The GUID doesn't resolve in Edit Mode.");
            return guid;
        }

        private static void DisableDomainReload()
        {
            SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload);
        }

        /// <summary>Changes the user's Play Mode setting until <see cref="CleanUp" /> restores it.</summary>
        private static void SetPlayModeOptions(EnterPlayModeOptions options)
        {
            SessionState.SetInt(Key + "options", (int)EditorSettings.enterPlayModeOptions);
            EditorSettings.enterPlayModeOptions = options;
        }

        /// <summary>
        ///     Runs checks in Play Mode and saves a failure for later, because the test must always leave Play Mode.
        /// </summary>
        private static void RunAndSaveFailure(Action checks)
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
            ReferencedObjects.ClearAll();
            if (SessionState.GetInt(Key + "options", -1) is var options and >= 0)
            {
                EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)options;
            }

            foreach (string name in new[] { "stage", "guid", "created", "failure" })
            {
                SessionState.EraseString(Key + name);
            }

            foreach (string name in new[] { "playCubeLive", "playCubeInPlayScene", "callbackRan", "resolvedOld", "referenceCleared", "keptInPlay" })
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

        private static string GetSavedState(string name)
        {
            return SessionState.GetString(Key + name, "");
        }

        /// <summary>
        ///     The target is listed in the registry of its scene, which Unity doesn't load again if only the objects'
        ///     state is kept.
        /// </summary>
        [UnityTest]
        public IEnumerator PlayMode_WithoutAnyReload_ResolvesRegisteredObjects()
        {
            if (GetSavedState("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                Scene edited = SceneManager.GetActiveScene();
                var holder = new GameObject("Asker").AddComponent<AwakeReference>();
                using (var serializedObject = new SerializedObject(holder))
                {
                    Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty("reference"),
                        FindRootOrNull(edited, "Cube"), out string reason), reason);
                }

                Assert.IsTrue(EditorSceneManager.SaveScene(edited));
                SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload);
                SessionState.SetString(Key + "stage", "registered");
                yield return new EnterPlayMode();
            }

            yield return null;
            RunAndSaveFailure(() =>
            {
                Scene scene = SceneManager.GetSceneByPath(ScenePath);
                GameObject cube = FindRootOrNull(scene, "Cube");
                Assert.AreEqual(1, GuidLookup.Registries.Count);
                Assert.AreSame(cube, GuidManager.ResolveGuid(GuidTestFixture.ParseGuid(GetSavedState("guid"))));
                Assert.AreSame(cube, FindRootOrNull(scene, "Asker").GetComponent<AwakeReference>().Resolved, "The target didn't resolve in Awake.");
            });
            yield return new ExitPlayMode();

            string failure = GetSavedState("failure");
            CleanUp();
            Assert.IsEmpty(failure);
        }

        /// <summary>
        ///     Unity destroys the root objects one after another when Play Mode stops, in no fixed order, so a reference
        ///     has to resolve for as long as its target exists.
        /// </summary>
        [UnityTest]
        public IEnumerator PlayMode_ReferencesResolve_UntilTheirTargetsAreDestroyed([Values] bool withRegistry, [Values] bool isChild)
        {
            if (GetSavedState("stage") == "")
            {
                SetUpScene();
                Scene scene = SceneManager.GetActiveScene();
                var holder = new GameObject("Holder").AddComponent<StopReference>();
                GameObject target = FindRootOrNull(scene, "Cube");
                target.transform.SetParent(isChild ? holder.transform : null);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                holder.direct = target;
                using (var serializedObject = new SerializedObject(holder))
                {
                    Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty("reference"), target, out string reason), reason);
                }

                if (!withRegistry)
                {
                    GuidRegistryRemover.RemoveAll(new List<string>());
                }

                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload);
                SessionState.SetString(Key + "stage", "stop");
                StopReference.Results.Clear();
                yield return new EnterPlayMode();
            }

            yield return null;
            yield return new ExitPlayMode();
            List<string> results = StopReference.Results.ToList();
            int count = GuidLookup.Count;
            CleanUp();

            CollectionAssert.AreEqual(new[] { "OnApplicationQuit", "OnDisable", "OnDestroy" }, results.Select(result => result.Split(' ')[0]));
            Assert.AreEqual("OnApplicationQuit True True", results[0]);
            Assert.IsTrue(results.TrueForAll(result => result.EndsWith("True True") || result.EndsWith("False False")), string.Join(", ", results));
            if (isChild)
            {
                Assert.AreEqual("OnDisable True True", results[1]);
            }

            Assert.AreEqual(withRegistry ? 1 : 0, count, "Play Mode left something in the lookup.");
        }
    }
}
