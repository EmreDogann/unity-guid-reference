using System;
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
    ///     Tests <see cref="GuidManager" /> with objects that are registered from code, and with objects that outlive
    ///     their scene. Every test has to leave the lookup empty, because <see cref="GuidRegistryPlayModeTests" />
    ///     checks that it is empty at the start.
    /// </summary>
    [PrebuildSetup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    [PostBuildCleanup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    public class GuidManagerPlayModeTests : RuntimeTestFixture
    {
        private static readonly GUID KnownGuid = ParseGuid("5a7e0000000000000000000000000003");
        private static readonly GUID OtherGuid = ParseGuid("5a7e0000000000000000000000000004");

        [TearDown]
        public void UnregisterKnownGuids()
        {
            // The runtime index would otherwise keep the destroyed targets until the next scene unloads.
            foreach (GUID guid in new[] { KnownGuid, OtherGuid, PlainGuid, ColliderGuid })
            {
                GuidManager.Unregister(guid);
            }
        }

        [UnityTest]
        public IEnumerator Register_NewGuid_IsStableForItsTarget()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            GameObject spawned = CreateRuntimeObject("Spawned");

            GUID guid = GuidManager.Register(spawned);
            try
            {
                Assert.AreNotEqual(default(GUID), guid);
                Assert.AreSame(spawned, GuidManager.ResolveGuid(guid));
                Assert.AreEqual(guid, GuidManager.Register(spawned), "A target with a GUID keeps it.");
                CollectionAssert.AreEqual(new[] { guid }, GuidLookup.GetGuids(spawned));
                Assert.IsTrue(GuidManager.TryGetGuid(spawned.transform, out GUID found));
                Assert.AreEqual(guid, found, "TryGetGuid doesn't give the registered GUID.");
                Assert.AreEqual(PlainGuid, GuidManager.Register(plain), "A target with a registry GUID gets it back.");

                Assert.IsTrue(GuidManager.Unregister(guid));
                Assert.IsFalse(GuidManager.IsRegistered(guid));
            }
            finally
            {
                GuidManager.Unregister(guid);
            }
        }

        [UnityTest]
        public IEnumerator Register_KnownGuid_FirstRegistrationWins()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            GameObject other = CreateRuntimeObject("Other");

            Assert.IsTrue(GuidManager.Register(KnownGuid, plain));
            Assert.AreSame(plain, GuidManager.ResolveGuid<GameObject>(KnownGuid));
            Assert.IsTrue(GuidManager.Register(KnownGuid, plain), "Registering the same pair again succeeds.");
            Assert.IsTrue(GuidManager.Register(KnownGuid, plain.transform), "A Transform stands for its GameObject.");

            Assert.IsFalse(GuidManager.Register(KnownGuid, other));
            Assert.IsFalse(GuidManager.Register(PlainGuid, other), "A registry's GUID can't be taken.");
            Assert.AreSame(plain, GuidManager.ResolveGuid(KnownGuid));
            CollectionAssert.AreEquivalent(new[] { PlainGuid, KnownGuid }, GuidLookup.GetGuids(plain));

            Assert.IsFalse(GuidManager.Unregister(PlainGuid), "A registry's GUID can't be unregistered.");
            Assert.IsTrue(GuidManager.IsRegistered(PlainGuid));
        }

        /// <summary>
        ///     Instantiate must not copy the GUID of an object, whether it came from a registry or from code.
        /// </summary>
        [UnityTest]
        public IEnumerator Instantiate_CopyHasNoGuid_UntilItIsRegistered()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            GameObject spawned = CreateRuntimeObject("Spawned");
            Assert.IsTrue(GuidManager.Register(KnownGuid, spawned));

            GameObject plainCopy = Object.Instantiate(plain);
            GameObject spawnedCopy = Object.Instantiate(spawned);
            DestroyAfterTest(plainCopy);
            DestroyAfterTest(spawnedCopy);

            Assert.IsNull(GuidLookup.GetGuids(plainCopy));
            Assert.IsNull(GuidLookup.GetGuids(plainCopy.GetComponent<BoxCollider>()));
            Assert.IsNull(GuidLookup.GetGuids(spawnedCopy));
            Assert.AreSame(plain, GuidManager.ResolveGuid(PlainGuid));
            Assert.AreSame(spawned, GuidManager.ResolveGuid(KnownGuid));

            GUID copyGuid = GuidManager.Register(plainCopy);
            try
            {
                Assert.AreNotEqual(PlainGuid, copyGuid);
                Assert.AreSame(plainCopy, GuidManager.ResolveGuid(copyGuid));
            }
            finally
            {
                GuidManager.Unregister(copyGuid);
            }
        }

        [UnityTest]
        public IEnumerator Register_DestroyedTarget_IsDroppedWhenItsSceneUnloads()
        {
            yield return LoadTestScene();
            GameObject spawned = CreateRuntimeObject("Spawned");
            SceneManager.MoveGameObjectToScene(spawned, TestScene);
            Assert.IsTrue(GuidManager.Register(KnownGuid, spawned));
            int calls = 0;
            GuidManager.ResolveGuid(KnownGuid, () => calls++);

            Object.Destroy(spawned);
            yield return null;
            Assert.IsTrue(GuidManager.IsRegistered(KnownGuid), "Destroying an object sends no event.");
            Assert.IsTrue(GuidManager.ResolveGuid(KnownGuid) == null);

            yield return SceneManager.UnloadSceneAsync(TestScene);

            Assert.IsFalse(GuidManager.IsRegistered(KnownGuid));
            Assert.AreEqual(1, calls);
        }

        [UnityTest]
        public IEnumerator Register_DestroyedTarget_CanBeRegisteredAgain()
        {
            GameObject spawned = CreateRuntimeObject("Spawned");
            Assert.IsTrue(GuidManager.Register(KnownGuid, spawned));
            Object.Destroy(spawned);
            yield return null;

            GameObject replacement = CreateRuntimeObject("Replacement");
            Assert.IsTrue(GuidManager.Register(KnownGuid, replacement), "A destroyed target doesn't hold its GUID.");
            Assert.AreSame(replacement, GuidManager.ResolveGuid(KnownGuid));
        }

        [UnityTest]
        public IEnumerator Register_WritesNoRegistry()
        {
            yield return LoadTestScene();
            GameObject spawned = CreateRuntimeObject("Spawned");
            SceneManager.MoveGameObjectToScene(spawned, TestScene);
            GameObject kept = CreateRuntimeObject("Kept");
            Object.DontDestroyOnLoad(kept);
            int entries = FindRegistry(TestScene).entries.Count;

            Assert.IsTrue(GuidManager.Register(KnownGuid, spawned));
            Assert.IsTrue(GuidManager.Register(OtherGuid, kept));

            Assert.AreSame(spawned, GuidManager.ResolveGuid(KnownGuid));
            Assert.AreSame(kept, GuidManager.ResolveGuid(OtherGuid));
            Assert.AreEqual(entries, FindRegistry(TestScene).entries.Count, "The scene's registry got an entry.");
            Assert.IsNull(FindRegistry(kept.scene), "DontDestroyOnLoad got a registry.");
        }

        [UnityTest]
        public IEnumerator Unregister_CallsOnUnregisteredOnce()
        {
            GameObject restored = CreateRuntimeObject("Restored");
            int calls = 0;
            Action onUnregistered = () => calls++;
            Assert.IsTrue(GuidManager.Register(KnownGuid, restored));

            Assert.AreSame(restored, GuidManager.ResolveGuid(KnownGuid, onUnregistered));
            Assert.AreSame(restored, GuidManager.ResolveGuid<GameObject>(KnownGuid, onUnregistered));

            Assert.IsTrue(GuidManager.Unregister(KnownGuid));
            Assert.AreEqual(1, calls, "A callback added twice is called once.");
            Assert.IsFalse(GuidManager.IsRegistered(KnownGuid));

            Assert.IsFalse(GuidManager.Unregister(KnownGuid));
            Assert.AreEqual(1, calls);
            yield break;
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_KeepsItsGuids_UntilItIsDestroyedAndASceneUnloads()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            DestroyAfterTest(plain);
            Object.DontDestroyOnLoad(plain);
            int calls = 0;
            GuidManager.ResolveGuid(PlainGuid, () => calls++);

            yield return SceneManager.UnloadSceneAsync(TestScene);

            Assert.AreSame(plain, GuidManager.ResolveGuid(PlainGuid));
            Assert.AreSame(plain.GetComponent<BoxCollider>(), GuidManager.ResolveGuid(ColliderGuid),
                "The surviving GameObject's components keep their GUIDs too.");
            Assert.IsFalse(GuidManager.IsRegistered(CrateGuid), "What didn't survive is gone.");
            Assert.AreEqual(0, calls, "The GUID never stopped resolving to the surviving target.");

            Object.Destroy(plain);
            yield return null;
            Assert.IsTrue(GuidManager.IsRegistered(PlainGuid), "Destroying an object sends no event.");

            yield return SceneManager.UnloadSceneAsync(CreateRuntimeScene("Other"));

            Assert.IsFalse(GuidManager.IsRegistered(PlainGuid), "A scene unloading drops the destroyed survivor.");
            Assert.AreEqual(1, calls);
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_CanBeUnregistered()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            DestroyAfterTest(plain);
            Object.DontDestroyOnLoad(plain);
            yield return SceneManager.UnloadSceneAsync(TestScene);

            Assert.IsTrue(GuidManager.Unregister(PlainGuid));

            Assert.IsFalse(GuidManager.IsRegistered(PlainGuid));
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_KeepsItsGuid_WhenItsSceneLoadsAgain()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            DestroyAfterTest(plain);
            Object.DontDestroyOnLoad(plain);
            yield return SceneManager.UnloadSceneAsync(TestScene);

            // This is what happens when the scene of a DontDestroyOnLoad singleton is loaded again. The existing object
            // keeps the GUID, and no warning should be logged for the new copy.
            yield return LoadTestScene();

            Assert.AreSame(plain, GuidManager.ResolveGuid(PlainGuid));
            Assert.IsNull(GuidLookup.GetGuids(FindRoot(TestScene, PlainName)));
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_DoesntTakeAGuidAnEarlierSceneHoldsForALiveObject()
        {
            GameObject first = CreateSceneWithRegistry("First", KnownGuid)[0];
            LogAssert.Expect(LogType.Warning, new Regex("already registered by 'First'"));
            GameObject kept = CreateSceneWithRegistry("Departing", KnownGuid)[0];
            Scene departingScene = kept.scene;
            Object.DontDestroyOnLoad(kept);

            yield return SceneManager.UnloadSceneAsync(departingScene);

            Assert.AreSame(first, GuidManager.ResolveGuid(KnownGuid));
            Assert.IsFalse(GuidManager.Unregister(KnownGuid), "The runtime index took the GUID.");
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_TakesItsGuidFromADestroyedTargetInAnEarlierScene()
        {
            GameObject doomed = CreateSceneWithRegistry("Earlier", KnownGuid)[0];
            Object.DestroyImmediate(doomed);

            // The GUID resolves to the object that is still alive, so no warning is needed.
            GameObject kept = CreateSceneWithRegistry("Departing", KnownGuid)[0];
            LogAssert.NoUnexpectedReceived();
            Scene departingScene = kept.scene;
            Object.DontDestroyOnLoad(kept);

            yield return SceneManager.UnloadSceneAsync(departingScene);

            Assert.AreSame(kept, GuidManager.ResolveGuid(KnownGuid), "The destroyed target held the GUID.");
        }
    }
}
