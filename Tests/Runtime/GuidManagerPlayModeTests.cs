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
    ///     <see cref="GuidManager" /> at runtime: objects registered from code, and targets that outlive their scene.
    ///     Every test leaves the lookup empty, because <see cref="GuidRegistryPlayModeTests" /> starts by checking it.
    /// </summary>
    [PrebuildSetup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    [PostBuildCleanup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    public class GuidManagerPlayModeTests : RuntimeTestFixture
    {
        private static readonly GUID KnownGuid = Parse("5a7e0000000000000000000000000003");
        private static readonly GUID OtherGuid = Parse("5a7e0000000000000000000000000004");

        protected override void AfterTearDown()
        {
            // Clears the transient index now, rather than at the next scene unload after the targets are destroyed.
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
                CollectionAssert.AreEqual(new[] { guid }, GuidManager.GetGuids(spawned));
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
            CollectionAssert.AreEquivalent(new[] { PlainGuid, KnownGuid }, GuidManager.GetGuids(plain));

            Assert.IsFalse(GuidManager.Unregister(PlainGuid), "A registry's GUID can't be unregistered.");
            Assert.IsTrue(GuidManager.IsRegistered(PlainGuid));
        }

        /// <summary>Instantiate copies objects, not their GUIDs, whether a registry or code gave them.</summary>
        [UnityTest]
        public IEnumerator Instantiate_CopyHasNoGuid_UntilItIsRegistered()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);
            GameObject spawned = CreateRuntimeObject("Spawned");
            Assert.IsTrue(GuidManager.Register(KnownGuid, spawned));

            GameObject plainCopy = Object.Instantiate(plain);
            GameObject spawnedCopy = Object.Instantiate(spawned);
            Track(plainCopy);
            Track(spawnedCopy);

            CollectionAssert.IsEmpty(GuidManager.GetGuids(plainCopy));
            CollectionAssert.IsEmpty(GuidManager.GetGuids(plainCopy.GetComponent<BoxCollider>()));
            CollectionAssert.IsEmpty(GuidManager.GetGuids(spawnedCopy));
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
            int entries = FindRegistry(TestScene).Entries.Count;

            Assert.IsTrue(GuidManager.Register(KnownGuid, spawned));
            Assert.IsTrue(GuidManager.Register(OtherGuid, kept));

            Assert.AreSame(spawned, GuidManager.ResolveGuid(KnownGuid));
            Assert.AreSame(kept, GuidManager.ResolveGuid(OtherGuid));
            Assert.AreEqual(entries, FindRegistry(TestScene).Entries.Count, "The scene's registry got an entry.");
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
            Track(plain);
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
            Track(plain);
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
            Track(plain);
            Object.DontDestroyOnLoad(plain);
            yield return SceneManager.UnloadSceneAsync(TestScene);

            // A DontDestroyOnLoad singleton's scene loading again: the first registration wins, and the new copy
            // gets a GUID of its own, with no warning.
            yield return LoadTestScene();

            Assert.AreSame(plain, GuidManager.ResolveGuid(PlainGuid));
            IReadOnlyList<GUID> copyGuids = GuidManager.GetGuids(FindRoot(TestScene, PlainName));
            Assert.AreEqual(1, copyGuids.Count, "The new copy wasn't remapped.");
            Assert.AreNotEqual(PlainGuid, copyGuids[0]);
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_DoesntTakeAGuidAnEarlierSceneHoldsForALiveObject()
        {
            GameObject first = AddRegistryScene("First", KnownGuid);
            LogAssert.Expect(LogType.Warning, new Regex("already registered by 'First'"));
            GameObject kept = AddRegistryScene("Departing", KnownGuid);
            Scene departingScene = kept.scene;
            Object.DontDestroyOnLoad(kept);

            yield return SceneManager.UnloadSceneAsync(departingScene);

            Assert.AreSame(first, GuidManager.ResolveGuid(KnownGuid));
            Assert.IsFalse(GuidManager.Unregister(KnownGuid), "The transient index didn't take the GUID.");
        }

        [UnityTest]
        public IEnumerator SurvivingTarget_TakesItsGuidFromADestroyedTargetInAnEarlierScene()
        {
            GameObject doomed = AddRegistryScene("Earlier", KnownGuid);
            Object.DestroyImmediate(doomed);

            // The live object wins, so nothing was remapped and there's nothing to warn about.
            GameObject kept = AddRegistryScene("Departing", KnownGuid);
            LogAssert.NoUnexpectedReceived();
            Scene departingScene = kept.scene;
            Object.DontDestroyOnLoad(kept);

            yield return SceneManager.UnloadSceneAsync(departingScene);

            Assert.AreSame(kept, GuidManager.ResolveGuid(KnownGuid), "The destroyed target held the GUID.");
        }

        /// <summary>
        ///     A runtime scene whose registry lists <paramref name="guid" /> for a new object, which it returns.
        /// </summary>
        private GameObject AddRegistryScene(string name, GUID guid)
        {
            Scene scene = CreateRuntimeScene(name);
            GameObject target = CreateRuntimeObject(name + "Target");
            SceneManager.MoveGameObjectToScene(target, scene);
            GameObject root = CreateRuntimeObject(GuidRegistry.ObjectName);
            SceneManager.MoveGameObjectToScene(root, scene);
            root.SetActive(false);
            root.AddComponent<GuidRegistry>().entries.Add(new GuidRegistry.Entry { guid = guid.ToString(), target = target });
            root.SetActive(true);
            return target;
        }
    }
}
