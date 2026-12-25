using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static EmreeDev.UnityGuidReference.Tests.RuntimeTestData;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Tests references at runtime, both serialized in a scene and created in code. Every test has to leave the
    ///     lookup empty, because <see cref="GuidRegistryPlayModeTests" /> checks that it is empty at the start.
    /// </summary>
    [PrebuildSetup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    [PostBuildCleanup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    public class GuidReferencePlayModeTests : RuntimeTestFixture
    {
        private static readonly GUID SpawnGuid = ParseGuid("4ef00000000000000000000000000001");
        private static readonly GUID OtherGuid = ParseGuid("4ef00000000000000000000000000002");

        [UnityTest]
        public IEnumerator SerializedReferences_ResolveWhileTheirSceneIsLoaded()
        {
            yield return LoadTestScene();
            var holder = TestScene.GetRootGameObjects().Single(go => go.name == HolderName).GetComponent<GuidReferenceHolder>();
            GameObject plain = TestScene.GetRootGameObjects().Single(go => go.name == PlainName);
            GuidReference gameObjectRef = holder.gameObjectRef;
            GuidReference<BoxCollider> colliderRef = holder.colliderRef;

            Assert.AreSame(plain, gameObjectRef.GameObject);
            Assert.AreSame(plain.GetComponent<BoxCollider>(), colliderRef.Component);

            yield return SceneManager.UnloadSceneAsync(TestScene);

            Assert.IsTrue(gameObjectRef.GameObject == null, "The reference outlived its target's scene.");
            Assert.IsTrue(colliderRef.Component == null);
        }

        /// <summary>
        ///     In a player, these references only resolve because the build added the missing registry entries.
        /// </summary>
        [UnityTest]
        public IEnumerator SerializedReferences_ResolveInASceneSavedWithoutARegistry()
        {
            yield return LoadTestScene();
            var holder = FindRoot(TestScene, HolderName).GetComponent<GuidReferenceHolder>();
            Assert.IsNull(holder.array[0].GameObject);

            yield return LoadTestScene(ReferencedSceneName);
            GameObject plain = FindRoot(TestScene, PlainName);
            Assert.AreSame(plain, holder.array[0].GameObject);
            Assert.AreSame(FindRoot(TestScene, CrateName).transform.GetChild(0).gameObject, holder.array[1].GameObject);
            Assert.AreSame(plain.GetComponent<BoxCollider>(), holder.list[0].Component);
            Assert.AreSame(plain, GuidManager.ResolveGuid(holder.array[0].Guid));
            Assert.AreEqual(3, FindRegistry(TestScene).Index.Guids.Count);
        }

        [UnityTest]
        public IEnumerator CodeBuiltReferences_ResolveWithoutADrawer()
        {
            yield return LoadTestScene();
            var plain = GuidManager.ResolveGuid<GameObject>(PlainGuid);

            Assert.AreSame(plain, new GuidReference(PlainGuid).GameObject);
            Assert.AreSame(plain.transform, new GuidReference<Transform>(PlainGuid).Component,
                "A Transform resolves through its GameObject's GUID.");
            Assert.IsNull(new GuidReference<BoxCollider>(PlainGuid).Component, "A GameObject's GUID isn't its collider's.");
            Assert.AreEqual(PlainGuid, new GuidReference(plain).Guid);
            Assert.AreEqual(ColliderGuid, new GuidReference<BoxCollider>(plain.GetComponent<BoxCollider>()).Guid);
            Assert.Throws<ArgumentException>(() => _ = new GuidReference(CreateRuntimeObject("NoGuid")));
            Assert.IsFalse(new GuidReference().HasGuid);
        }

        [UnityTest]
        public IEnumerator Getter_ResolvesAgain_OnceTheCachedObjectIsDestroyed()
        {
            GameObject first = CreateSceneWithRegistry("First", SpawnGuid)[0];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            Object.Destroy(first);
            yield return null;
            Assert.IsTrue(reference.GameObject == null);

            GameObject second = CreateSceneWithRegistry("Second", SpawnGuid)[0];
            Assert.AreSame(second, reference.GameObject);
        }

        [UnityTest]
        public IEnumerator Getter_DropsTheCachedObject_WhenItsGuidStopsResolving()
        {
            GameObject target = CreateSceneWithRegistry("Scene", SpawnGuid)[0];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(target, reference.GameObject);

            // The object still exists, but its GUID is no longer in any registry.
            Object.DestroyImmediate(target.scene.GetRootGameObjects()[0].GetComponent<GuidRegistry>());
            Assert.IsTrue(target, "The object went too.");
            Assert.IsNull(reference.GameObject, "The live object no longer has the GUID.");
            yield break;
        }

        [UnityTest]
        public IEnumerator ManyReferences_LeaveNothingInTheLookup()
        {
            GameObject target = CreateSceneWithRegistry("Scene", SpawnGuid)[0];
            int watched = GuidLookup.WatchedCount;

            for (int i = 0; i < 100; i++)
            {
                Assert.AreSame(target, new GuidReference(SpawnGuid).GameObject);
            }

            Assert.AreEqual(watched, GuidLookup.WatchedCount);
            yield break;
        }

        [UnityTest]
        public IEnumerator Getter_FollowsItsGuid_ToAnotherObject()
        {
            GameObject first = CreateSceneWithRegistry("First", SpawnGuid)[0];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            // The reference isn't read in between, so it can only notice the changes from the lookup's version.
            Object.DestroyImmediate(first.scene.GetRootGameObjects()[0].GetComponent<GuidRegistry>());
            GameObject second = CreateSceneWithRegistry("Second", SpawnGuid)[0];
            Assert.AreSame(second, reference.GameObject, "The first object is still alive, but lost the GUID.");

            // When the callback runs, the lookup must already have changed.
            GameObject seen = null;
            GuidManager.ResolveGuid(SpawnGuid, () => seen = reference.GameObject);
            Object.DestroyImmediate(second);
            GameObject third = CreateSceneWithRegistry("Third", SpawnGuid)[0];
            Assert.AreSame(third, seen);
            yield break;
        }

        [UnityTest]
        public IEnumerator UnresolvedReference_ResolvesOnceItsSceneLoads()
        {
            var reference = new GuidReference(PlainGuid);
            Assert.IsNull(reference.GameObject);
            Assert.IsNull(reference.GameObject);

            yield return LoadTestScene();

            Assert.AreSame(TestScene.GetRootGameObjects().Single(go => go.name == PlainName), reference.GameObject);
        }

        [UnityTest]
        public IEnumerator SettingTheGuid_ResolvesTheNewTarget()
        {
            GameObject[] targets = CreateSceneWithRegistry("Scene", SpawnGuid, OtherGuid);
            GameObject first = targets[0];
            GameObject second = targets[1];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            reference.Guid = OtherGuid;
            Assert.AreSame(second, reference.GameObject);

            reference.Guid = default;
            Assert.IsFalse(reference.HasGuid);
            Assert.IsNull(reference.GameObject);
            yield break;
        }
    }
}
