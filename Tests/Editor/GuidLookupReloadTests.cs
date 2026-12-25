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

        /// <summary>Only for Play Mode, so Edit Mode must not see them.</summary>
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
                GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(second), KeptGuid, other);
                var cube = GuidManager.ResolveGuid<GameObject>(guid);
                GuidRegistryUtility.Put(GuidRegistryUtility.FindRegistry(cube.scene), KeptGuid, cube);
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
        public IEnumerator Scan_StartsAgain_AfterADomainReload()
        {
            if (Get("stage") == "")
            {
                SetUpReferencedScene();
                System.IO.File.Delete("Library/GuidReferenceIndex.bin");
                GuidReferenceIndex.StartScan(0);
                SessionState.SetString(Key + "stage", "scan");
                EditorUtility.RequestScriptReload();
                yield return new WaitForDomainReload();
            }

            // Nothing here asks for the index, so only the background scan can make it.
            for (double end = EditorApplication.timeSinceStartup + 60; GuidReferenceIndex.Existing == null && EditorApplication.timeSinceStartup < end;)
            {
                yield return null;
            }

            GuidReferenceIndex index = GuidReferenceIndex.Existing;
            bool hasScene = index != null && index.Files.ContainsKey(ScenePath);
            int files = index?.Files.Count ?? 0;
            int expected = GuidReferenceIndex.Build().Files.Count;
            CleanUp();

            Assert.IsNotNull(index, "No scan ran after the reload.");
            Assert.IsTrue(hasScene);
            Assert.AreEqual(expected, files);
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

                // An object that outlives its scene keeps its GUID while playing.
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

                GuidManager.RemoveUnregisteredCallback(GuidTestFixture.Parse(Get("guid")),
                    () => SessionState.SetBool(Key + "callbackRan", true));
                yield return new ExitPlayMode();
            }

            bool keptInPlay = SessionState.GetBool(Key + "keptInPlay", false);
            bool keptGuid = GuidManager.IsRegistered(KeptGuid);
            bool playGuid = GuidManager.IsRegistered(PlayGuid);
            int count = GuidLookup.Count;
            bool callbackRan = SessionState.GetBool(Key + "callbackRan", false);

            // A callback kept from Play Mode would run on the next Edit Mode removal.
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(SceneManager.GetActiveScene());
            GameObject cube = (GameObject)registry.entries[0].target;
            GuidUtility.RemoveGuid(cube, GuidTestFixture.Parse(Get("guid")));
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
                    GUID guid = GuidTestFixture.Parse(Get("guid"));
                    var cube = GuidManager.ResolveGuid<GameObject>(guid);
                    var collider = cube.GetComponent<BoxCollider>();
                    GuidRegistry registry = GuidRegistryUtility.FindRegistry(cube.scene);
                    string before = EditorJsonUtility.ToJson(registry);

                    Assert.IsFalse(GuidUtility.TryCreateGuid(collider, out _, out string reason));
                    Assert.AreEqual(GuidUtility.PlayModeMessage, reason);
                    Assert.IsTrue(GuidUtility.TryCreateGuid(cube, out GUID existing, out reason), reason);
                    Assert.AreEqual(guid, existing);

                    var holder = new GameObject("Holder").AddComponent<GuidReferenceHolder>();
                    using var serializedObject = new SerializedObject(holder);
                    Assert.IsFalse(GuidReferenceUtility.TryAssign(serializedObject.FindProperty(nameof(GuidReferenceHolder.colliderRef)), collider, out reason));
                    Assert.AreEqual(GuidUtility.PlayModeMessage, reason);
                    Assert.IsTrue(GuidReferenceUtility.TryAssign(serializedObject.FindProperty(nameof(GuidReferenceHolder.gameObjectRef)), cube, out reason), reason);
                    Assert.AreEqual(guid, holder.gameObjectRef.Guid);
                    Assert.AreEqual(before, EditorJsonUtility.ToJson(registry), "Playing wrote to the scene's registry.");
                });
                yield return new ExitPlayMode();
            }

            string failure = Get("failure");
            bool sceneGuidResolves = GuidManager.ResolveGuid(GuidTestFixture.Parse(Get("guid")));
            CleanUp();

            Assert.IsEmpty(failure);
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
                    CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(cube));

                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.Put(registry, PlayGuid, cube));
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.Remove(registry, guid, cube));
                    Assert.Throws<InvalidOperationException>(GuidRegistryUtility.MoveStrayEntries);
                    Assert.Throws<InvalidOperationException>(() => GuidRegistryUtility.GetOrCreateRegistry(cube.scene));
                    Assert.Throws<InvalidOperationException>(() => GuidLookup.Refresh(new[] { registry }));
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

        /// <summary>The scene has no registry, so only its references know the GUIDs.</summary>
        [UnityTest]
        public IEnumerator PlayMode_ResolvesReferencedObjects([Values(EnterPlayModeOptions.None, EnterPlayModeOptions.DisableDomainReload,
            EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload)] EnterPlayModeOptions options)
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "referenced")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                SetUpReferencedScene();
                SetPlayModeOptions(options);
                SessionState.SetString(Key + "stage", "referenced");

                // On no threads, so entering Play Mode has to finish it.
                GuidReferenceIndex.StartScan(0);
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return null;
                GameObject singleton = null;
                Scene scene = SceneManager.GetSceneByPath(ScenePath);
                Check(() =>
                {
                    Assert.IsNull(GuidReferenceIndex.Scan);
                    Assert.IsNotNull(GuidReferenceIndex.Existing);
                    GameObject cube = Find(scene, "Cube");
                    var asker = Find(scene, "Asker").GetComponent<AwakeReference>();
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
                Check(() =>
                {
                    Assert.AreSame(singleton, GuidManager.ResolveGuid(singleton.GetComponent<AwakeReference>().reference.Guid),
                        "The object lost its GUID with its scene.");
                    Assert.IsNull(GuidManager.ResolveGuid(GuidTestFixture.Parse(Get("guid"))));
                });
                yield return new ExitPlayMode();
            }

            string failure = Get("failure");
            Scene edited = SceneManager.GetSceneByPath(ScenePath);
            bool unchanged = !edited.isDirty && !GuidRegistryUtility.FindRegistry(edited);
            bool resolves = GuidManager.ResolveGuid(GuidTestFixture.Parse(Get("guid"))) == Find(edited, "Cube");
            CleanUp();

            Assert.IsEmpty(failure);
            Assert.IsTrue(unchanged, "Play Mode left a registry in the scene.");
            Assert.IsTrue(resolves, "Back in Edit Mode, the GUID doesn't resolve.");
        }

        [UnityTest]
        public IEnumerator PlayMode_LoadingAScene_ResolvesItsReferencedObjects()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "load")
            {
                CleanUp();
            }

            if (Get("stage") == "")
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
                Check(() =>
                {
                    Assert.IsNull(before);
                    Assert.AreSame(Find(first, "Cube"), inAwake[0], "The loading scene's Awake still sees an unresolved reference.");
                    Assert.AreSame(Find(first, "Cube"), reference.GameObject);
                });

                yield return SceneManager.UnloadSceneAsync(first);
                Check(() => Assert.AreSame(Find(second, "Cube"), reference.GameObject, "The second copy doesn't take over."));
                yield return new ExitPlayMode();
            }

            string failure = Get("failure");
            CleanUp();
            Assert.IsEmpty(failure);
        }

        /// <summary>The registry goes first, while the scene still has its other objects.</summary>
        [UnityTest]
        public IEnumerator PlayMode_UnloadingAScene_DoesntSearchIt()
        {
            // Left over from a run that failed in Play Mode.
            if (!EditorApplication.isPlayingOrWillChangePlaymode && Get("stage") == "unload")
            {
                CleanUp();
            }

            if (Get("stage") == "")
            {
                SessionState.SetString(Key + "guid", SetUpScene().ToString());
                Scene scene = SceneManager.GetActiveScene();
                using var serializedObject = new SerializedObject(new GameObject("Asker").AddComponent<AwakeReference>());
                Assert.IsTrue(GuidReferenceUtility.TryAssign(serializedObject.FindProperty("reference"), Find(scene, "Cube"), out string reason), reason);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload);
                SessionState.SetString(Key + "stage", "unload");
                yield return new EnterPlayMode();
            }

            if (EditorApplication.isPlaying)
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Additive));
                GUID guid = GuidTestFixture.Parse(Get("guid"));
                int passes = ReferencedObjects.Passes;
                var inCallback = new List<Object>();
                Check(() => Assert.IsNotNull(GuidManager.ResolveGuid(guid, () => inCallback.Add(GuidManager.ResolveGuid(guid)))));

                yield return SceneManager.UnloadSceneAsync(SceneManager.GetSceneByPath(ScenePath));
                Check(() =>
                {
                    CollectionAssert.AreEqual(new Object[] { null }, inCallback, "The callback runs once, when the GUID no longer resolves.");
                    Assert.AreEqual(passes, ReferencedObjects.Passes);
                });
                yield return new ExitPlayMode();
            }

            string failure = Get("failure");
            CleanUp();
            Assert.IsEmpty(failure);
        }

        /// <summary>
        ///     Opens a saved scene without a registry. An object resolves a reference to the cube in its Awake, and another
        ///     moves itself to DontDestroyOnLoad and then resolves itself.
        /// </summary>
        /// <returns>The reference to the cube.</returns>
        private static GuidReference SetUpReferencedScene()
        {
            SessionState.SetString(Key + "guid", SetUpScene().ToString());
            Scene scene = SceneManager.GetActiveScene();
            GameObject cube = Find(scene, "Cube");
            Object.DestroyImmediate(cube.GetComponent<BoxCollider>());
            var asker = new GameObject("Asker").AddComponent<AwakeReference>();
            var singleton = new GameObject("Singleton", typeof(BoxCollider)).AddComponent<AwakeReference>();
            singleton.dontDestroyOnLoad = true;
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            foreach ((AwakeReference holder, GameObject target) in new[] { (asker, cube), (singleton, singleton.gameObject) })
            {
                using var serializedObject = new SerializedObject(holder);
                Assert.IsTrue(GuidReferenceUtility.TryAssign(serializedObject.FindProperty("reference"), target, out string reason), reason);
            }

            GuidTestFixture.DestroyRegistry(scene);
            return asker.reference;
        }

        private static GameObject Find(Scene scene, string name)
        {
            return Array.Find(scene.GetRootGameObjects(), root => root.name == name);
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

        private static void DisableDomainReload()
        {
            SetPlayModeOptions(EnterPlayModeOptions.DisableDomainReload);
        }

        /// <summary>Until <see cref="CleanUp" />, which puts the user's setting back.</summary>
        private static void SetPlayModeOptions(EnterPlayModeOptions options)
        {
            SessionState.SetInt(Key + "options", (int)EditorSettings.enterPlayModeOptions);
            EditorSettings.enterPlayModeOptions = options;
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
            ReferencedObjects.Forget();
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

        private static string Get(string name)
        {
            return SessionState.GetString(Key + name, "");
        }
    }
}
