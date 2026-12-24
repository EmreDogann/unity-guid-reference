using System.Linq;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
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

        /// <summary>
        ///     Some tests empty the lookup the loaded registries fill, and add registries by hand as their OnEnable
        ///     does. This puts the loaded registries back.
        /// </summary>
        [TearDown]
        public void RestoreLookup()
        {
            GuidLookup.Reset();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                GuidRegistry registry = GuidRegistryUtility.FindRegistry(SceneManager.GetSceneAt(i));
                if (registry)
                {
                    GuidLookup.AddRegistry(registry);
                }
            }
        }

        [Test]
        public void Registry_GetOrCreate()
        {
            Scene scene = CreateScene();

            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);

            Assert.IsNotNull(registry);
            Assert.AreEqual(scene, registry.gameObject.scene);
            Assert.IsNull(registry.transform.parent);
            Assert.AreEqual(HideFlags.HideInHierarchy | HideFlags.NotEditable, registry.gameObject.hideFlags);
            Assert.IsFalse(PrefabUtility.IsPartOfAnyPrefab(registry.gameObject));
            Assert.IsTrue(scene.isDirty);
            Assert.AreSame(registry, GuidRegistryUtility.GetOrCreateRegistry(scene));
            Assert.AreSame(registry, GuidRegistryUtility.FindRegistry(scene));
            Assert.AreEqual(AssetDatabase.AssetPathToGUID(scene.path), registry.sceneGuid);
        }

        [Test]
        public void Index_MatchesOnlyEntriesThatWouldBuildIt()
        {
            Scene scene = CreateScene();
            GameObject a = CreateGameObject(scene, "A");
            GameObject b = CreateGameObject(scene, "B");
            var entries = new[] { (GuidA, a), (GuidA, b), (GuidB, null), (GuidC, b) }
                .Select(pair => new GuidRegistry.Entry { guid = pair.Item1.ToString(), target = pair.Item2 }).ToList();
            var index = new GuidIndex();
            index.Build(entries);
            Assert.IsTrue(index.Matches(entries), "The second target of a GUID and an orphan aren't in the index.");

            Assert.IsFalse(index.Matches(entries.Take(3).ToList()), "An entry was removed.");
            Assert.IsFalse(index.Matches(entries.Skip(1).ToList()), "A GUID has another target.");
            entries[2] = new GuidRegistry.Entry { guid = GuidB.ToString(), target = a };
            Assert.IsFalse(index.Matches(entries), "An entry was added.");

            index.Build(entries);
            Object.DestroyImmediate(b);
            Assert.IsFalse(index.Matches(entries), "A target was destroyed.");
        }

        [Test]
        public void Registry_Lookup_KeepsScenesApart()
        {
            Scene withRegistry = CreateScene("WithRegistry");
            CreateGuid(CreateGameObject(withRegistry));
            Scene without = CreateScene("Without", true);
            CreateGameObject(without);

            Assert.AreEqual(withRegistry, GuidRegistryUtility.FindRegistry(withRegistry).gameObject.scene);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(without), "The other scene's registry isn't returned.");
        }

        [Test]
        public void Registry_Put_KeepsEntriesSorted_AndUndoes()
        {
            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GameObject a = CreateGameObject(scene, "A");
            GameObject b = CreateGameObject(scene, "B");
            GameObject c = CreateGameObject(scene, "C");

            GuidRegistryUtility.Put(registry, GuidC, c);
            GuidRegistryUtility.Put(registry, GuidA, a);
            Undo.IncrementCurrentGroup();
            GuidRegistryUtility.Put(registry, GuidB, b);

            CollectionAssert.AreEqual(new[] { GuidA.ToString(), GuidB.ToString(), GuidC.ToString() },
                registry.entries.Select(e => e.guid));

            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { GuidA.ToString(), GuidC.ToString() }, registry.entries.Select(e => e.guid));
        }

        [Test]
        public void Registry_Put_RefusesTargetInAnotherScene()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(first);

            Assert.Throws<System.ArgumentException>(() =>
                GuidRegistryUtility.Put(registry, GuidA, CreateGameObject(second)));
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
            GuidRegistryUtility.Put(registry, GuidA, plain);
            GuidRegistryUtility.Put(registry, GuidB, collider);
            GuidRegistryUtility.Put(registry, GuidC, crate.transform.GetChild(0).gameObject);

            scene = SaveAndReopen(scene);

            GuidRegistry before = registry;
            registry = GuidRegistryUtility.FindRegistry(scene);
            Assert.IsNotNull(registry);
            Assert.AreNotSame(before, registry, "The reopened scene has a new registry object.");
            Assert.AreEqual(scene, registry.gameObject.scene);
            Assert.AreEqual(HideFlags.HideInHierarchy | HideFlags.NotEditable, registry.gameObject.hideFlags);
            Assert.AreEqual(3, registry.entries.Count);

            GuidRegistry.Entry plainEntry = registry.entries[0];
            Assert.AreEqual("Plain", ((GameObject)plainEntry.target).name);
            Assert.AreEqual(CachedTarget.DescribeEntry(GuidA, plainEntry.target), plainEntry.cachedTarget);
            Assert.AreSame(plainEntry.target, GuidManager.ResolveGuid(GuidA), "The lookup resolves the reopened object.");

            GuidRegistry.Entry colliderEntry = registry.entries[1];
            Assert.IsInstanceOf<BoxCollider>(colliderEntry.target);

            var lid = (GameObject)registry.entries[2].target;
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
            GuidRegistryUtility.Put(firstRegistry, GuidA, inFirst);
            GuidRegistryUtility.Put(firstRegistry, GuidB, inFirst);
            GuidRegistry secondRegistry = GuidRegistryUtility.GetOrCreateRegistry(second);
            GuidRegistryUtility.Put(secondRegistry, GuidA, CreateGameObject(second, "InSecondA"));
            GuidRegistryUtility.Put(secondRegistry, GuidB, CreateGameObject(second, "InSecondB"));
            GameObject onlyInSecond = CreateGameObject(second, "OnlyInSecond");
            GuidRegistryUtility.Put(secondRegistry, GuidC, onlyInSecond);

            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            string secondPath = second.path;
            CloseScene(second);
            LogAssert.Expect(LogType.Warning, new Regex(@"2 GUID\(s\) in scene 'Second' are already registered by 'First'"));
            second = OpenAdditive(secondPath);
            LogAssert.NoUnexpectedReceived();
            secondRegistry = GuidRegistryUtility.FindRegistry(second);
            onlyInSecond = FindRoot(second, "OnlyInSecond");

            Assert.AreEqual(3, GuidLookup.Count);
            Assert.IsTrue(GuidLookup.TryResolve(GuidA, out Object a));
            Assert.AreEqual(inFirst, a);
            Assert.IsTrue(GuidLookup.TryResolve(GuidC, out Object c));
            Assert.AreEqual(onlyInSecond, c);
            CollectionAssert.AreEqual(new[] { GuidA, GuidB }, GuidLookup.GetGuids(inFirst));

            // Each registry removes only what it added.
            GuidLookup.RemoveRegistry(secondRegistry);
            Assert.IsTrue(GuidLookup.TryResolve(GuidA, out a));
            Assert.AreEqual(inFirst, a);
            Assert.IsFalse(GuidLookup.TryResolve(GuidC, out _));

            GuidLookup.RemoveRegistry(firstRegistry);
            Assert.AreEqual(0, GuidLookup.Count);
        }

        /// <summary>The scenes' order decides, not when each was loaded, because a script reload forgets that.</summary>
        [Test]
        public void SharedGuid_GoesToTheFirstSceneInTheHierarchy_EvenWhenLoadedLater()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(first), GuidA, CreateGameObject(first, "InFirst"));
            GameObject inSecond = CreateGameObject(second, "InSecond");
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(second), GuidA, inSecond);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            // Unloaded, but still first in the Hierarchy.
            string firstPath = first.path;
            Assert.IsTrue(EditorSceneManager.CloseScene(first, false));
            Assert.AreEqual(inSecond, GuidManager.ResolveGuid(GuidA));

            LogAssert.Expect(LogType.Warning, new Regex(@"1 GUID\(s\) in scene 'Second' are already registered by 'First'"));
            first = OpenAdditive(firstPath);
            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(FindRoot(first, "InFirst"), GuidManager.ResolveGuid(GuidA));
        }

        [Test]
        public void OnUnregistered_AddedAfterASilentDestroy_WatchesTheNewObject()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject inFirst = CreateGameObject(first, "InFirst");
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(first), GuidA, inFirst);
            GameObject inSecond = CreateGameObject(second, "InSecond");
            GuidRegistry secondRegistry = GuidRegistryUtility.GetOrCreateRegistry(second);
            GuidRegistryUtility.Put(secondRegistry, GuidA, inSecond);

            int firstCalls = 0;
            int secondCalls = 0;
            Assert.AreEqual(inFirst, GuidManager.ResolveGuid(GuidA, () => firstCalls++));

            // Nothing tells the lookup, so the GUID now resolves to the second scene's object unannounced.
            Object.DestroyImmediate(inFirst);
            Assert.AreEqual(inSecond, GuidManager.ResolveGuid(GuidA, () => secondCalls++));
            Assert.AreEqual(1, firstCalls, "The destroyed object's callback wasn't called.");

            GuidLookup.Refresh(new[] { secondRegistry });
            Assert.AreEqual(0, secondCalls, "A callback fired though the GUID still resolves to its object.");
        }

        [Test]
        public void Registry_Remove_InEditMode_DoesntKeepATargetInAnotherScene()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject mover = CreateGameObject(first, "Mover");
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(first);
            GuidRegistryUtility.Put(registry, GuidA, mover);
            GuidLookup.Reset();
            GuidLookup.AddRegistry(registry);

            MoveToScene(mover, second);
            GuidLookup.RemoveRegistry(registry);

            // Keeping it would add an entry to the other scene's registry, which Edit Mode would save. Moving
            // objects between scenes is the Editor's job.
            Assert.IsFalse(GuidLookup.TryResolve(GuidA, out _));
        }

        [Test]
        public void DeactivatedRegistry_StillResolves_AndSavingActivatesIt()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);

            registry.gameObject.SetActive(false);
            registry.enabled = false;

            Assert.IsTrue(GuidLookup.TryResolve(guid, out Object target));
            Assert.AreEqual(go, target);
            Assert.AreSame(registry, GuidRegistryUtility.GetOrCreateRegistry(scene), "The scene got a second registry.");
            Assert.AreEqual(1, scene.GetRootGameObjects().Count(root => root.TryGetComponent(out GuidRegistry _)));

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            Assert.IsTrue(registry.gameObject.activeSelf, "Saving didn't activate the registry's GameObject.");
            Assert.IsTrue(registry.enabled, "Saving didn't enable the registry.");
            scene = SaveAndReopen(scene);
            Assert.IsTrue(GuidLookup.TryResolve(guid, out target));
            Assert.AreEqual(FindRoot(scene, "Target"), target);
        }

        [Test]
        public void GetOrCreate_ActivatesARegistryThatIsntRegistered()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            registry.gameObject.SetActive(false);
            GuidLookup.Reset();

            Assert.AreSame(registry, GuidRegistryUtility.GetOrCreateRegistry(scene));

            Assert.AreSame(go, GuidManager.ResolveGuid(guid), "The registry wasn't activated.");
            Assert.AreEqual(1, scene.GetRootGameObjects().Count(root => root.TryGetComponent(out GuidRegistry _)));
        }

        [Test]
        public void Reference_LosesItsTarget_WhenTheLookupIsReset()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            var reference = new GuidReference(CreateGuid(go));
            Assert.AreSame(go, reference.GameObject);

            GuidLookup.Reset();

            Assert.IsNull(reference.GameObject);
        }

        /// <summary>Registering the new registry for Undo ends the recording of the first, which the scope records again.</summary>
        [Test]
        public void EditScope_StillRecordsARegistry_AfterAnotherIsCreated()
        {
            Scene first = CreateScene("First");
            Scene second = CreateScene("Second", true);
            GameObject a = CreateGameObject(first, "A");
            GameObject b = CreateGameObject(first, "B");
            GameObject c = CreateGameObject(second, "C");
            GuidRegistry firstRegistry = GuidRegistryUtility.GetOrCreateRegistry(first);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            Undo.IncrementCurrentGroup();

            using (new UndoGroup("Edit"))
            using (GuidRegistryUtility.Edit())
            {
                GuidRegistryUtility.Put(firstRegistry, GuidA, a);
                GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(second), GuidC, c);
                GuidRegistryUtility.Put(firstRegistry, GuidB, b);
            }

            Undo.PerformUndo();
            CollectionAssert.IsEmpty(firstRegistry.entries, "One undo left an entry.");
            Undo.PerformRedo();
            CollectionAssert.AreEqual(new[] { GuidA.ToString(), GuidB.ToString() }, firstRegistry.entries.Select(e => e.guid),
                "One redo left out an entry.");
        }

        [Test]
        public void Registry_SkipsOrphans()
        {
            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            AddOrphan(registry, GuidA);

            GuidLookup.Reset();
            GuidLookup.AddRegistry(registry);

            Assert.AreEqual(0, GuidLookup.Count);
            Assert.IsFalse(GuidLookup.TryResolve(GuidA, out _));
        }
    }
}
