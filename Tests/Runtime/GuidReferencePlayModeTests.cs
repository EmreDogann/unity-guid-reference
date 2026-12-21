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

        protected override void AfterTearDown()
        {
            GuidManager.Unregister(SpawnGuid);
            GuidManager.Unregister(OtherGuid);
        }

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
            GameObject first = CreateRuntimeObject("First");
            GameObject second = CreateRuntimeObject("Second");
            Assert.IsTrue(GuidManager.Register(SpawnGuid, first));
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            Object.Destroy(first);
            yield return null;
            Assert.IsTrue(reference.GameObject == null);

            Assert.IsTrue(GuidManager.Register(SpawnGuid, second));
            Assert.AreSame(second, reference.GameObject);
        }

        [UnityTest]
        public IEnumerator Getter_DropsTheCachedObject_WhenItsGuidIsUnregistered()
        {
            GameObject spawned = CreateRuntimeObject("Spawned");
            Assert.IsTrue(GuidManager.Register(SpawnGuid, spawned));
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(spawned, reference.GameObject);

            Assert.IsTrue(GuidManager.Unregister(SpawnGuid));
            Assert.IsNull(reference.GameObject, "The live object no longer has the GUID.");

            Assert.IsTrue(GuidManager.Register(SpawnGuid, spawned));
            Assert.AreSame(spawned, reference.GameObject);
            yield break;
        }

        [UnityTest]
        public IEnumerator ManyReferences_LeaveNothingInTheLookup()
        {
            GameObject spawned = CreateRuntimeObject("Spawned");
            Assert.IsTrue(GuidManager.Register(SpawnGuid, spawned));
            int watched = GuidLookup.WatchedCount;

            for (int i = 0; i < 100; i++)
            {
                Assert.AreSame(spawned, new GuidReference(SpawnGuid).GameObject);
            }

            Assert.AreEqual(watched, GuidLookup.WatchedCount);
            yield break;
        }

        [UnityTest]
        public IEnumerator Getter_FollowsItsGuid_ToAnotherObject()
        {
            GameObject first = CreateRuntimeObject("First");
            GameObject second = CreateRuntimeObject("Second");
            GameObject third = CreateRuntimeObject("Third");
            Assert.IsTrue(GuidManager.Register(SpawnGuid, first));
            var reference = new GuidReference(SpawnGuid);
            Assert.AreSame(first, reference.GameObject);

            // Not read in between, so only the version tells the reference.
            Assert.IsTrue(GuidManager.Unregister(SpawnGuid));
            Assert.IsTrue(GuidManager.Register(SpawnGuid, second));
            Assert.AreSame(second, reference.GameObject, "The first object is still alive, but lost the GUID.");

            // A callback already sees the change it's called for.
            GameObject seen = null;
            GuidManager.ResolveGuid(SpawnGuid, () => seen = reference.GameObject);
            Object.DestroyImmediate(second);
            Assert.IsTrue(GuidManager.Register(SpawnGuid, third));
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
            GameObject first = CreateRuntimeObject("First");
            GameObject second = CreateRuntimeObject("Second");
            Assert.IsTrue(GuidManager.Register(SpawnGuid, first));
            Assert.IsTrue(GuidManager.Register(OtherGuid, second));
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
