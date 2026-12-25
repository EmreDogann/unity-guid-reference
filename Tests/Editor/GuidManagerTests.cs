using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Tests the public runtime API in Edit Mode.</summary>
    public class GuidManagerTests : GuidTestFixture
    {
        private static readonly GUID KnownGuid = ParseGuid("5a7e0000000000000000000000000001");
        private static readonly GUID UnknownGuid = ParseGuid("dead0000000000000000000000000002");

        private Scene _scene;
        private GameObject _go;
        private BoxCollider _collider;
        private GUID _goGuid;
        private GUID _colliderGuid;

        [SetUp]
        public void SetUpScene()
        {
            _scene = CreateScene();
            _go = CreateGameObject(_scene, "Target");
            _collider = _go.AddComponent<BoxCollider>();
            _goGuid = CreateGuid(_go);
            _colliderGuid = CreateGuid(_collider);
        }

        [Test]
        public void ResolveGuid_ReturnsTheTarget()
        {
            Assert.AreSame(_go, GuidManager.ResolveGuid(_goGuid));
            Assert.AreSame(_collider, GuidManager.ResolveGuid(_colliderGuid));
            Assert.IsNull(GuidManager.ResolveGuid(UnknownGuid));
            Assert.IsFalse(GuidManager.IsRegistered(UnknownGuid));
            CollectionAssert.AreEqual(new[] { _goGuid }, GuidLookup.GetGuids(_go));
            CollectionAssert.AreEqual(new[] { _goGuid }, GuidLookup.GetGuids(_go.transform), "A Transform stands for its GameObject.");
        }

        [Test]
        public void ResolveGuid_ChecksTheType()
        {
            Assert.AreSame(_go, GuidManager.ResolveGuid<GameObject>(_goGuid));
            Assert.AreSame(_go.transform, GuidManager.ResolveGuid<Transform>(_goGuid), "A GameObject's GUID stands for its Transform.");
            Assert.IsNull(GuidManager.ResolveGuid<BoxCollider>(_goGuid), "A GameObject's GUID isn't its components'.");

            Assert.AreSame(_collider, GuidManager.ResolveGuid<BoxCollider>(_colliderGuid));
            Assert.AreSame(_collider, GuidManager.ResolveGuid<Collider>(_colliderGuid), "A base type resolves.");
            Assert.IsNull(GuidManager.ResolveGuid<GameObject>(_colliderGuid), "A component's GUID isn't its GameObject's.");
            Assert.IsNull(GuidManager.ResolveGuid<Rigidbody>(_colliderGuid));
            Assert.IsNull(GuidManager.ResolveGuid<GameObject>(UnknownGuid));

            // The overload with a Type parameter follows the same rules.
            Assert.AreSame(_collider, GuidManager.ResolveGuid(_colliderGuid, typeof(Collider)));
            Assert.AreSame(_go.transform, GuidManager.ResolveGuid(_goGuid, typeof(Transform)));
            Assert.AreSame(_go, GuidManager.ResolveGuid(_goGuid, typeof(Object)));
            Assert.IsNull(GuidManager.ResolveGuid(_goGuid, typeof(Rigidbody)));
            Assert.IsNull(GuidManager.ResolveGuid(UnknownGuid, typeof(GameObject)));
            Assert.Throws<ArgumentNullException>(() => GuidManager.ResolveGuid(_goGuid, (Type)null));
        }

        [Test]
        public void Register_RefusesWhatCantHaveAGuid()
        {
            GameObject prefab = CreatePrefabAsset(new GameObject("Prefab"), "Prefab");
            var texture = new Texture2D(1, 1);
            try
            {
                Assert.Throws<ArgumentException>(() => GuidManager.Register(default, _go));
                Assert.Throws<ArgumentNullException>(() => GuidManager.Register(KnownGuid, null));
                Assert.Throws<ArgumentException>(() => GuidManager.Register(KnownGuid, prefab));
                Assert.Throws<ArgumentException>(() => GuidManager.Register(KnownGuid, texture));
                Assert.Throws<ArgumentException>(() => GuidManager.Register(prefab));
                Assert.IsFalse(GuidManager.IsRegistered(KnownGuid));
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void OnUnregistered_IsCalledOnceWhenTheGuidIsRemoved()
        {
            int unknown = 0, wrongType = 0, twice = 0, removed = 0;
            Action onTwice = () => twice++;
            Action onRemoved = () => removed++;

            Assert.IsNull(GuidManager.ResolveGuid(KnownGuid, () => unknown++));
            Assert.IsNull(GuidManager.ResolveGuid<BoxCollider>(_goGuid, () => wrongType++));
            Assert.AreSame(_go, GuidManager.ResolveGuid(_goGuid, onTwice));
            Assert.AreSame(_go, GuidManager.ResolveGuid<GameObject>(_goGuid, onTwice));
            GuidManager.ResolveGuid(_goGuid, onRemoved);
            GuidManager.RemoveUnregisteredCallback(_goGuid, onRemoved);

            Assert.IsTrue(GuidUtility.RemoveGuid(_go, _goGuid));

            Assert.AreEqual(0, unknown, "A GUID that didn't resolve added a callback.");
            Assert.AreEqual(0, wrongType, "A resolve to the wrong type added a callback.");
            Assert.AreEqual(1, twice, "A callback added twice is called once.");
            Assert.AreEqual(0, removed, "A removed callback was called.");

            CreateGuid(CreateGameObject(_scene, "Other"));
            Assert.AreEqual(1, twice, "A callback fires only once.");
        }

        [Test]
        public void GetGuids_ReturnsACopy()
        {
            GUID second = KnownGuid;
            GuidRegistryUtility.AddEntry(GuidRegistryUtility.FindRegistry(_scene), second, _go);
            List<GUID> guids = GuidLookup.GetGuids(_go);
            CollectionAssert.AreEquivalent(new[] { _goGuid, second }, guids);

            // The list doesn't change when its GUIDs are removed while looping over it.
            foreach (GUID guid in guids)
            {
                Assert.IsTrue(GuidUtility.RemoveGuid(_go, guid));
            }

            Assert.AreEqual(2, guids.Count);
            Assert.IsNull(GuidLookup.GetGuids(_go));
        }

        [Test]
        public void RegisterAndUnregister_ThrowInEditMode()
        {
            // In Edit Mode, GUIDs belong in the registry that is saved with the scene, so they can't be registered from
            // code.
            Assert.Throws<InvalidOperationException>(() => GuidManager.Register(KnownGuid, _go));
            Assert.Throws<InvalidOperationException>(() => GuidManager.Register(CreateGameObject(_scene, "Other")));
            Assert.Throws<InvalidOperationException>(() => GuidManager.Unregister(_goGuid));
            Assert.IsFalse(GuidManager.IsRegistered(KnownGuid));
            Assert.AreSame(_go, GuidManager.ResolveGuid(_goGuid));
        }

        [Test]
        public void TryGetGuid_GivesTheMainGuid_InEditModeToo()
        {
            Assert.IsTrue(GuidManager.TryGetGuid(_go.transform, out GUID guid));
            Assert.AreEqual(_goGuid, guid);
            Assert.IsFalse(GuidManager.TryGetGuid(CreateGameObject(_scene, "NoGuid"), out guid));
            Assert.AreEqual(default(GUID), guid);
            Assert.IsFalse(GuidManager.TryGetGuid(null, out _));
        }

        [Test]
        public void OnUnregistered_AThrowingCallbackDoesntStopTheOthers()
        {
            int calls = 0;
            GuidManager.ResolveGuid(_goGuid, () => throw new InvalidOperationException("Test callback"));
            GuidManager.ResolveGuid(_goGuid, () => calls++);

            LogAssert.Expect(LogType.Exception, new Regex("Test callback"));
            GuidUtility.RemoveGuid(_go, _goGuid);

            Assert.AreEqual(1, calls);
        }
    }
}
