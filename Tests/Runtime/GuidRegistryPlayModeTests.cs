using System.Collections;
using System.Collections.Generic;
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
    ///     Loads the runtime test scene and resolves its registry through the shared lookup. Runs in Play Mode in
    ///     the Editor, with domain reload on or off, and in players. Every test has an order, because
    ///     <see cref="Registry_TargetMovedToDontDestroyOnLoad_StaysRegistered" /> must run last.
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
        public IEnumerator LoadingSceneTwice_RemapsTheSecondScenesGuids()
        {
            yield return LoadTestScene();
            Scene first = TestScene;

            LogAssert.Expect(LogType.Warning, new Regex(@"5 GUID\(s\) .* already registered .* given new GUIDs"));
            yield return LoadTestScene();
            Scene second = TestScene;
            LogAssert.NoUnexpectedReceived();

            Assert.AreEqual(2 * RegisteredCount, GuidLookup.Count, "Each object of the second copy has a GUID of its own.");
            Assert.AreEqual(first, ((GameObject)Resolve(PlainGuid)).scene, "The old GUID moved to the second copy.");

            GameObject secondPlain = FindRoot(second, PlainName);
            IReadOnlyList<GUID> guids = GuidManager.GetGuids(secondPlain);
            Assert.AreEqual(1, guids.Count);
            Assert.AreNotEqual(PlainGuid, guids[0]);
            Assert.AreEqual(secondPlain, Resolve(guids[0]));
            Assert.AreEqual(guids[0], GuidManager.Register(secondPlain), "Register didn't reuse the remapped GUID.");

            // The remapped GUIDs go with the second copy's objects, and the first copy's entries stay.
            yield return SceneManager.UnloadSceneAsync(second);
            Assert.AreEqual(RegisteredCount, GuidLookup.Count);
            Assert.IsNull(GuidManager.ResolveGuid(guids[0]));
            Assert.AreEqual(first, ((GameObject)Resolve(PlainGuid)).scene);
        }

        // Last on purpose: it leaves two stale entries behind, which the next Play Mode session must not see.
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

            // A destroyed target sends no event: its entry resolves to a destroyed object until a scene unloads.
            Object.Destroy(plain);
            yield return null;
            Assert.IsTrue(GuidManager.ResolveGuid(PlainGuid) == null);
        }
    }
}
