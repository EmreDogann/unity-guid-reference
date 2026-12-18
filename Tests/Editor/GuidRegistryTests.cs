using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    public class GuidRegistryTests : GuidTestFixture
    {
        private static readonly GUID GuidA = Parse("0a000000000000000000000000000001");
        private static readonly GUID GuidB = Parse("0b000000000000000000000000000002");
        private static readonly GUID GuidC = Parse("0c000000000000000000000000000003");

        [TearDown]
        public void ResetLookup()
        {
            GuidLookup.Reset();
        }

        [Test]
        public void Registry_GetOrCreate()
        {
            Scene scene = CreateScene();

            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);

            Assert.IsNotNull(registry);
            Assert.AreEqual(scene, registry.gameObject.scene);
            Assert.IsNull(registry.transform.parent);
            Assert.AreEqual(HideFlags.HideInHierarchy, registry.gameObject.hideFlags);
            Assert.IsFalse(PrefabUtility.IsPartOfAnyPrefab(registry.gameObject));
            Assert.IsTrue(scene.isDirty);
            Assert.AreSame(registry, GuidRegistryUtility.GetOrCreateRegistry(scene));
            Assert.AreSame(registry, GuidRegistryUtility.TryGetRegistry(scene));
        }

        [Test]
        public void Registry_Lookup_FollowsUndoAndRedoOfItsCreation()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(scene), "A new scene has no registry.");

            CreateGuid(go);
            GuidRegistry created = GuidRegistryUtility.TryGetRegistry(scene);
            Assert.IsNotNull(created);

            Undo.PerformUndo();
            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(scene), "Undo removed the registry.");

            Undo.PerformRedo();
            GuidRegistry restored = GuidRegistryUtility.TryGetRegistry(scene);
            Assert.IsNotNull(restored, "Redo brought the registry back.");
            Assert.AreEqual(scene, restored.gameObject.scene);
        }

        [Test]
        public void Registry_Lookup_KeepsScenesApart()
        {
            Scene withRegistry = CreateScene("WithRegistry");
            CreateGuid(CreateGameObject(withRegistry));
            Scene without = CreateScene("Without", true);
            CreateGameObject(without);

            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(without));
            Assert.AreEqual(withRegistry, GuidRegistryUtility.TryGetRegistry(withRegistry).gameObject.scene);
            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(without), "The other scene's registry isn't returned.");
        }

        [Test]
        public void Registry_Lookup_SeesTheRegistryAfterTheSceneReopens()
        {
            Scene scene = CreateScene();
            CreateGuid(CreateGameObject(scene));
            GuidRegistry before = GuidRegistryUtility.TryGetRegistry(scene);

            scene = SaveAndReopen(scene);

            GuidRegistry after = GuidRegistryUtility.TryGetRegistry(scene);
            Assert.IsNotNull(after);
            Assert.AreNotSame(before, after, "The reopened scene has a new registry object.");
            Assert.AreEqual(scene, after.gameObject.scene);
        }

        [Test]
        public void Registry_AddEntry_EntriesSortedByGuid()
        {
            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);

            GuidRegistryUtility.AddEntry(registry, GuidC, CreateGameObject(scene, "C"));
            GuidRegistryUtility.AddEntry(registry, GuidA, CreateGameObject(scene, "A"));
            GuidRegistryUtility.AddEntry(registry, GuidB, CreateGameObject(scene, "B"));

            CollectionAssert.AreEqual(new[] { GuidA.ToString(), GuidB.ToString(), GuidC.ToString() },
                registry.Entries.Select(e => e.guid));
        }

        [Test]
        public void Registry_AddEntry_Undo()
        {
            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GameObject go = CreateGameObject(scene);

            Undo.IncrementCurrentGroup();
            GuidRegistryUtility.AddEntry(registry, GuidA, go);
            Assert.AreEqual(1, registry.Entries.Count);

            Undo.PerformUndo();
            Assert.AreEqual(0, registry.Entries.Count);
        }

        [Test]
        public void Registry_AddEntry_RefusesTargetInAnotherScene()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(first);

            Assert.Throws<System.ArgumentException>(() =>
                GuidRegistryUtility.AddEntry(registry, GuidA, CreateGameObject(second)));
        }

        [Test]
        public void Registry_EntriesSurviveSaveAndReopen()
        {
            Scene scene = CreateScene();
            GameObject plain = CreateGameObject(scene, "Plain");
            var collider = plain.AddComponent<BoxCollider>();
            var crateRoot = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crateRoot.transform);
            GameObject crate = InstantiatePrefab(CreatePrefabAsset(crateRoot, "Crate"), scene);

            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GuidRegistryUtility.AddEntry(registry, GuidA, plain);
            GuidRegistryUtility.AddEntry(registry, GuidB, collider);
            GuidRegistryUtility.AddEntry(registry, GuidC, crate.transform.GetChild(0).gameObject);

            scene = SaveAndReopen(scene);

            registry = GuidRegistryUtility.TryGetRegistry(scene);
            Assert.IsNotNull(registry);
            Assert.AreEqual(HideFlags.HideInHierarchy, registry.gameObject.hideFlags);
            Assert.AreEqual(3, registry.Entries.Count);

            GuidRegistry.Entry plainEntry = registry.Entries[0];
            Assert.AreEqual("Plain", ((GameObject)plainEntry.target).name);
            Assert.AreEqual(typeof(GameObject).FullName, plainEntry.typeName);
            Assert.AreEqual("Plain", plainEntry.label);

            GuidRegistry.Entry colliderEntry = registry.Entries[1];
            Assert.IsInstanceOf<BoxCollider>(colliderEntry.target);
            Assert.AreEqual("Plain \u00b7 BoxCollider", colliderEntry.label);

            var lid = (GameObject)registry.Entries[2].target;
            Assert.AreEqual("Lid", lid.name);
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(lid));
        }

        [Test]
        public void Registry_FirstRegistrationTakesPriority()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject inFirst = CreateGameObject(first, "InFirst");
            GuidRegistry firstRegistry = GuidRegistryUtility.GetOrCreateRegistry(first);
            GuidRegistryUtility.AddEntry(firstRegistry, GuidA, inFirst);
            GuidRegistryUtility.AddEntry(firstRegistry, GuidB, inFirst);
            GuidRegistry secondRegistry = GuidRegistryUtility.GetOrCreateRegistry(second);
            GuidRegistryUtility.AddEntry(secondRegistry, GuidA, CreateGameObject(second, "InSecondA"));
            GuidRegistryUtility.AddEntry(secondRegistry, GuidB, CreateGameObject(second, "InSecondB"));
            GameObject onlyInSecond = CreateGameObject(second, "OnlyInSecond");
            GuidRegistryUtility.AddEntry(secondRegistry, GuidC, onlyInSecond);

            GuidLookup.Register(firstRegistry);
            LogAssert.Expect(LogType.Warning, new Regex(@"2 GUID\(s\) in scene 'Second' are already registered by 'First'"));
            GuidLookup.Register(secondRegistry);
            LogAssert.NoUnexpectedReceived();

            Assert.AreEqual(3, GuidLookup.Count);
            Assert.IsTrue(GuidLookup.TryResolve(GuidA, out Object a));
            Assert.AreEqual(inFirst, a);
            Assert.IsTrue(GuidLookup.TryResolve(GuidC, out Object c));
            Assert.AreEqual(onlyInSecond, c);
            CollectionAssert.AreEqual(new[] { GuidA, GuidB }, GuidLookup.GetGuids(inFirst));
        }

        [Test]
        public void Registry_Unregister_OnlyOwnEntries()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GuidRegistry firstRegistry = GuidRegistryUtility.GetOrCreateRegistry(first);
            GuidRegistryUtility.AddEntry(firstRegistry, GuidA, CreateGameObject(first));
            GuidRegistry secondRegistry = GuidRegistryUtility.GetOrCreateRegistry(second);
            GuidRegistryUtility.AddEntry(secondRegistry, GuidA, CreateGameObject(second));

            GuidLookup.Register(firstRegistry);
            LogAssert.Expect(LogType.Warning, new Regex("already registered"));
            GuidLookup.Register(secondRegistry);

            GuidLookup.Unregister(secondRegistry);
            Assert.IsTrue(GuidLookup.TryResolve(GuidA, out _));

            GuidLookup.Unregister(firstRegistry);
            Assert.IsFalse(GuidLookup.TryResolve(GuidA, out _));
            Assert.AreEqual(0, GuidLookup.Count);
        }

        [Test]
        public void Registry_Unregister_KeepsTargetInAnotherScene()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject mover = CreateGameObject(first, "Mover");
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(first);
            GuidRegistryUtility.AddEntry(registry, GuidA, mover);
            GuidLookup.Register(registry);

            MoveToScene(mover, second);
            GuidLookup.Unregister(registry);

            Assert.IsTrue(GuidLookup.TryResolve(GuidA, out Object target));
            Assert.AreEqual(mover, target);
        }

        [Test]
        public void Registry_SkipsOrphans()
        {
            Scene scene = CreateScene();
            GameObject doomed = CreateGameObject(scene);
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GuidRegistryUtility.AddEntry(registry, GuidA, doomed);
            Object.DestroyImmediate(doomed);

            GuidLookup.Register(registry);

            Assert.AreEqual(0, GuidLookup.Count);
            Assert.IsFalse(GuidLookup.TryResolve(GuidA, out _));
        }

        [Test]
        public void Registry_Reset_RunsAndClearsLookup()
        {
            MethodInfo reset = typeof(GuidLookup).GetMethod(nameof(GuidLookup.Reset),
                BindingFlags.Static | BindingFlags.NonPublic);
            var attribute = reset.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>();
            Assert.IsNotNull(attribute);
            Assert.AreEqual(RuntimeInitializeLoadType.SubsystemRegistration, attribute.loadType);

            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GuidRegistryUtility.AddEntry(registry, GuidA, CreateGameObject(scene));
            GuidLookup.Register(registry);
            Assert.AreEqual(1, GuidLookup.Count);

            GuidLookup.Reset();
            Assert.AreEqual(0, GuidLookup.Count);
        }
    }
}
