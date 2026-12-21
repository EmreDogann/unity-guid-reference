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
