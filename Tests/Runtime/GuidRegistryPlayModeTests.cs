using System.Collections;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static EmreeDev.UnityGuidReference.Tests.RuntimeTestData;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Tests that the registry of a loaded scene resolves, both in the Editor's Play Mode and in players. Every
    ///     test has an order, because <see cref="Registry_TargetMovedToDontDestroyOnLoad_StaysRegistered" /> must run
    ///     last.
    /// </summary>
    [PrebuildSetup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    [PostBuildCleanup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    public class GuidRegistryPlayModeTests : RuntimeTestFixture
    {
        private static Object Resolve(GUID guid)
        {
            Assert.IsTrue(GuidLookup.TryResolve(guid, out Object target), $"{guid} did not resolve.");
            return target;
        }

        // When domain reload is disabled, static fields keep their values between Play Mode sessions. The last test of
        // the previous session left GUIDs in the lookup, so this fails if the lookup isn't reset.
        [UnityTest]
        [Order(0)]
        public IEnumerator Lookup_IsEmptyBeforeAnySceneLoads()
        {
            Assert.AreEqual(0, GuidLookup.Count);
            yield break;
        }

        [UnityTest]
        [Order(1)]
        public IEnumerator LoadedScene_ResolvesEveryEntryButTheOrphan()
        {
            yield return LoadTestScene();

            Assert.AreEqual(RegisteredCount, GuidLookup.Count);
            var plain = (GameObject)Resolve(PlainGuid);
            Assert.AreEqual(PlainName, plain.name);
            CollectionAssert.AreEqual(new[] { PlainGuid }, GuidLookup.GetGuids(plain));
            var collider = plain.GetComponent<BoxCollider>();
            Assert.AreEqual(collider, Resolve(ColliderGuid));

            var inactive = (GameObject)Resolve(InactiveGuid);
            Assert.AreEqual(InactiveName, inactive.name);
            Assert.IsFalse(inactive.activeSelf);

            var crate = (GameObject)Resolve(CrateGuid);
            Assert.AreEqual(CrateName, crate.name);
            var lid = (GameObject)Resolve(LidGuid);
            Assert.AreEqual(LidName, lid.name);
            Assert.AreEqual(crate.transform, lid.transform.parent);

            Assert.IsFalse(GuidLookup.TryResolve(OrphanGuid, out _), "The orphan resolves.");

            Assert.AreSame(plain.transform, GuidManager.ResolveGuid<Transform>(PlainGuid));
            Assert.AreSame(collider, GuidManager.ResolveGuid<Collider>(ColliderGuid));
            Assert.IsNull(GuidManager.ResolveGuid<Collider>(PlainGuid));
        }

        [UnityTest]
        [Order(2)]
        public IEnumerator DeactivatedRegistry_StillResolves_UntilItsSceneUnloads()
        {
            yield return LoadTestScene();
            int calls = 0;
            GuidManager.ResolveGuid(PlainGuid, () => calls++);

            GuidRegistry registry = FindRegistry(TestScene);
            Assert.IsNotNull(registry, "The test scene has no registry.");
            registry.gameObject.SetActive(false);
            yield return null;

            Assert.AreEqual(RegisteredCount, GuidLookup.Count);
            Resolve(PlainGuid);
            Assert.AreEqual(0, calls);

            yield return SceneManager.UnloadSceneAsync(TestScene);

            Assert.AreEqual(0, GuidLookup.Count, "The scene's GUIDs go with it.");
            Assert.AreEqual(1, calls, "onUnregistered is called when the scene unloads.");
        }

        [UnityTest]
        [Order(3)]
        public IEnumerator LoadingSceneTwice_TheFirstCopyKeepsTheGuids()
        {
            yield return LoadTestScene();
            Scene first = TestScene;

            LogAssert.Expect(LogType.Warning, new Regex(@"5 reference target\(s\) .* already registered .* load the scene twice"));
            yield return LoadTestScene();
            Scene second = TestScene;
            LogAssert.NoUnexpectedReceived();

            Assert.AreEqual(RegisteredCount, GuidLookup.Count);
            Assert.AreEqual(first, ((GameObject)Resolve(PlainGuid)).scene);
            Assert.IsNull(GuidLookup.GetGuids(FindRoot(second, PlainName)), "The second copy's object has a GUID.");

            // After the first copy is unloaded, the GUIDs resolve to the objects of the second copy.
            yield return SceneManager.UnloadSceneAsync(first);
            Assert.AreEqual(second, ((GameObject)Resolve(PlainGuid)).scene);
        }

        // This test runs last because it leaves two outdated entries behind, which must be gone in the next Play Mode
        // session.
#if UNITY_EDITOR
        /// <summary>Editor tools such as Project Auditor can also open preview scenes in Play Mode.</summary>
        [Test]
        [Order(4)]
        public void PreviewScene_IsntAddedToTheLookup()
        {
            Scene preview = UnityEditor.SceneManagement.EditorSceneManager.OpenPreviewScene(ScenePath);
            try
            {
                Assert.AreEqual(RegisteredCount + 1, FindRegistry(preview).entries.Count);
                Assert.AreEqual(0, GuidLookup.Count);
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(preview);
            }
        }
#endif

        [UnityTest]
        [Order(100)]
        public IEnumerator Registry_TargetMovedToDontDestroyOnLoad_StaysRegistered()
        {
            yield return LoadTestScene();
            var plain = (GameObject)Resolve(PlainGuid);
            Object.DontDestroyOnLoad(plain);

            yield return SceneManager.UnloadSceneAsync(TestScene);

            Assert.AreEqual(plain, Resolve(PlainGuid));
            Assert.AreEqual(plain.GetComponent<BoxCollider>(), Resolve(ColliderGuid));
            Assert.AreEqual(2, GuidLookup.Count);

            // Destroying an object sends no event, so its GUID still resolves to the destroyed object until a scene
            // unloads.
            Object.Destroy(plain);
            yield return null;
            Assert.IsTrue(GuidManager.ResolveGuid(PlainGuid) == null);
        }
    }
}
