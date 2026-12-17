using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Loads the runtime test scene and resolves its registry through the shared lookup. Runs in Play Mode in
    ///     the Editor, with domain reload on or off, and in players.
    /// </summary>
    [PrebuildSetup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    [PostBuildCleanup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    public class GuidRegistryPlayModeTests
    {
        private readonly List<Scene> _loadedScenes = new List<Scene>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = _loadedScenes.Count - 1; i >= 0; i--)
            {
                if (_loadedScenes[i].isLoaded)
                {
                    yield return SceneManager.UnloadSceneAsync(_loadedScenes[i]);
                }
            }

            _loadedScenes.Clear();
        }

        private IEnumerator LoadTestScene()
        {
            yield return SceneManager.LoadSceneAsync(RuntimeTestData.SceneName, LoadSceneMode.Additive);
            _loadedScenes.Add(SceneManager.GetSceneAt(SceneManager.sceneCount - 1));
        }

        private static Object Resolve(string guidText)
        {
            Assert.IsTrue(GUID.TryParse(guidText, out GUID guid));
            Assert.IsTrue(GuidLookup.TryResolve(guid, out Object target), $"{guidText} did not resolve.");
            return target;
        }

        // With domain reload off, a lookup that isn't reset at SubsystemRegistration still holds the targets the
        // last test of the previous Play Mode session left registered.
        [UnityTest]
        [Order(0)]
        public IEnumerator Lookup_IsEmptyBeforeAnySceneLoads()
        {
            Assert.AreEqual(0, GuidLookup.Count);
            yield break;
        }

        [UnityTest]
        [Order(1)]
        public IEnumerator Registry_ResolvesEveryEntry()
        {
            yield return LoadTestScene();

            var plain = (GameObject)Resolve(RuntimeTestData.PlainGuid);
            Assert.AreEqual(RuntimeTestData.PlainName, plain.name);
            Assert.AreEqual(plain.GetComponent<BoxCollider>(), Resolve(RuntimeTestData.ColliderGuid));

            var inactive = (GameObject)Resolve(RuntimeTestData.InactiveGuid);
            Assert.AreEqual(RuntimeTestData.InactiveName, inactive.name);
            Assert.IsFalse(inactive.activeSelf);

            var crate = (GameObject)Resolve(RuntimeTestData.CrateGuid);
            Assert.AreEqual(RuntimeTestData.CrateName, crate.name);
            var lid = (GameObject)Resolve(RuntimeTestData.LidGuid);
            Assert.AreEqual(RuntimeTestData.LidName, lid.name);
            Assert.AreEqual(crate.transform, lid.transform.parent);
        }

        [UnityTest]
        [Order(2)]
        public IEnumerator Lookup_HoldsSceneEntriesBothWays()
        {
            yield return LoadTestScene();

            Assert.AreEqual(RuntimeTestData.RegisteredCount, GuidLookup.Count);
            var plain = (GameObject)Resolve(RuntimeTestData.PlainGuid);
            Assert.IsTrue(GUID.TryParse(RuntimeTestData.PlainGuid, out GUID plainGuid));
            CollectionAssert.AreEqual(new[] { plainGuid }, GuidLookup.GetGuids(plain));
        }

        [UnityTest]
        [Order(3)]
        public IEnumerator Orphan_DoesNotResolve()
        {
            yield return LoadTestScene();

            Assert.IsTrue(GUID.TryParse(RuntimeTestData.OrphanGuid, out GUID orphan));
            Assert.IsFalse(GuidLookup.TryResolve(orphan, out _));
        }

        [UnityTest]
        [Order(4)]
        public IEnumerator Registry_DisableChangesNothing()
        {
            yield return LoadTestScene();

            GuidRegistry registry = FindRegistry(_loadedScenes[0]);
            registry.gameObject.SetActive(false);
            yield return null;

            Assert.AreEqual(RuntimeTestData.RegisteredCount, GuidLookup.Count);
            Resolve(RuntimeTestData.PlainGuid);
        }

        [UnityTest]
        [Order(5)]
        public IEnumerator Lookup_UnloadingScene_UnregistersEntries()
        {
            yield return LoadTestScene();
            yield return SceneManager.UnloadSceneAsync(_loadedScenes[0]);

            Assert.AreEqual(0, GuidLookup.Count);
        }

        [UnityTest]
        [Order(6)]
        public IEnumerator Lookup_LoadingSceneTwice_KeepsFirstEntries()
        {
            yield return LoadTestScene();
            Scene first = _loadedScenes[0];

            LogAssert.Expect(LogType.Warning, new Regex(@"5 GUID\(s\) .* already registered"));
            yield return LoadTestScene();
            LogAssert.NoUnexpectedReceived();

            Assert.AreEqual(RuntimeTestData.RegisteredCount, GuidLookup.Count);
            Assert.AreEqual(first, ((GameObject)Resolve(RuntimeTestData.PlainGuid)).scene);

            // The second copy registered nothing, so unloading it leaves the first copy's entries in place.
            yield return SceneManager.UnloadSceneAsync(_loadedScenes[1]);
            Assert.AreEqual(RuntimeTestData.RegisteredCount, GuidLookup.Count);
        }

        // Last on purpose: it leaves two stale entries behind, which the next Play Mode session must not see.
        [UnityTest]
        [Order(100)]
        public IEnumerator Registry_TargetMovedToDontDestroyOnLoad_StaysRegistered()
        {
            yield return LoadTestScene();
            var plain = (GameObject)Resolve(RuntimeTestData.PlainGuid);
            Object.DontDestroyOnLoad(plain);

            yield return SceneManager.UnloadSceneAsync(_loadedScenes[0]);

            Assert.AreEqual(plain, Resolve(RuntimeTestData.PlainGuid));
            Assert.AreEqual(plain.GetComponent<BoxCollider>(), Resolve(RuntimeTestData.ColliderGuid));
            Assert.AreEqual(2, GuidLookup.Count);

            // A destroyed target sends no event, so its entry stays and resolves to a destroyed object.
            Object.Destroy(plain);
            yield return null;
            Assert.IsTrue(Resolve(RuntimeTestData.PlainGuid) == null);
        }

        private static GuidRegistry FindRegistry(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.TryGetComponent(out GuidRegistry registry))
                {
                    return registry;
                }
            }

            Assert.Fail($"Scene {scene.name} has no registry.");
            return null;
        }
    }
}
