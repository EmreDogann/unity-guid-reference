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
    ///     <see cref="GuidReference" /> and <see cref="GuidReference{T}" /> at runtime, serialized in a scene and built
    ///     in code. Every test leaves the lookup empty, because <see cref="GuidRegistryPlayModeTests" /> starts by checking it.
    /// </summary>
    [PrebuildSetup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    [PostBuildCleanup("EmreeDev.UnityGuidReference.Tests.RuntimeTestScenes")]
    public class GuidReferencePlayModeTests : RuntimeTestFixture
    {
        private static readonly GUID SpawnGuid = Parse("4ef00000000000000000000000000001");
        private static readonly GUID OtherGuid = Parse("4ef00000000000000000000000000002");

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

        /// <summary>In a player, by the entries that its build added.</summary>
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
            GameObject first = AddRegistryScene("First", SpawnGuid)[0];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            Object.Destroy(first);
            yield return null;
            Assert.IsTrue(reference.GameObject == null);

            GameObject second = AddRegistryScene("Second", SpawnGuid)[0];
            Assert.AreSame(second, reference.GameObject);
        }

        [UnityTest]
        public IEnumerator Getter_DropsTheCachedObject_WhenItsGuidStopsResolving()
        {
            GameObject target = AddRegistryScene("Scene", SpawnGuid)[0];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(target, reference.GameObject);

            // The object stays, but nothing lists its GUID any more.
            Object.DestroyImmediate(target.scene.GetRootGameObjects()[0].GetComponent<GuidRegistry>());
            Assert.IsTrue(target, "The object went too.");
            Assert.IsNull(reference.GameObject, "The live object no longer has the GUID.");
            yield break;
        }

        [UnityTest]
        public IEnumerator ManyReferences_LeaveNothingInTheLookup()
        {
            GameObject target = AddRegistryScene("Scene", SpawnGuid)[0];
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
            GameObject first = AddRegistryScene("First", SpawnGuid)[0];
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            // Not read in between, so only the version tells the reference.
            Object.DestroyImmediate(first.scene.GetRootGameObjects()[0].GetComponent<GuidRegistry>());
            GameObject second = AddRegistryScene("Second", SpawnGuid)[0];
            Assert.AreSame(second, reference.GameObject, "The first object is still alive, but lost the GUID.");

            // A callback already sees the change it's called for.
            GameObject seen = null;
            GuidManager.ResolveGuid(SpawnGuid, () => seen = reference.GameObject);
            Object.DestroyImmediate(second);
            GameObject third = AddRegistryScene("Third", SpawnGuid)[0];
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
            GameObject[] targets = AddRegistryScene("Scene", SpawnGuid, OtherGuid);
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
