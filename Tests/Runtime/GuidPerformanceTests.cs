using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Stress tests for the runtime hot paths: reading references, resolving, saving by GUID, loading and unloading
    ///     scenes, and registering spawned objects. Explicit, so the normal runs stay fast. The time limits are generous,
    ///     to catch a path that turned much slower, not to rank machines; the logged [Perf] lines carry the numbers.
    /// </summary>
    [Explicit]
    [Category("Performance")]
    public class GuidPerformanceTests : RuntimeTestFixture
    {
        private const int SceneCount = 16;
        private const int EntriesPerScene = 4096;
        private const int WatcherCount = 4096;

        private static object _sink;

        /// <summary>Scenes whose registries list a GUID for each of their objects, made with <see cref="Perf.MakeGuid" />.</summary>
        private GameObject[][] LoadScenes(int scenes, int entries, int firstSeed = 1)
        {
            var targets = new GameObject[scenes][];
            for (int s = 0; s < scenes; s++)
            {
                int seed = firstSeed + s;
                targets[s] = AddRegistryScene($"Perf{seed}", Enumerable.Range(0, entries).Select(i => Perf.MakeGuid(seed, i)).ToArray());
            }

            return targets;
        }

        /// <summary>Callbacks waiting for each GUID to stop resolving, as scripts that pass <c>onUnregistered</c> leave.</summary>
        private static void AddWatchers(int count, int seed, int entries)
        {
            for (int i = 0; i < count; i++)
            {
                GuidManager.ResolveGuid(Perf.MakeGuid(seed + i / entries, i % entries), () => { });
            }
        }

        [UnityTest]
        public IEnumerator CachedGetter_AllocatesNothing_AndTakesUnderAMicrosecond()
        {
            GameObject target = LoadScenes(SceneCount, EntriesPerScene)[^1][^1];
            var reference = new GuidReference(Perf.MakeGuid(SceneCount, EntriesPerScene - 1));
            var typed = new GuidReference<BoxCollider>(Perf.MakeGuid(SceneCount, EntriesPerScene - 1));
            Assert.AreSame(target, reference.GameObject);

            Perf.AssertAllocatesNothing(() =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    _sink = reference.GameObject;
                    _sink = typed.Component;
                }
            });
            double time = Perf.Measure("Cached GuidReference.GameObject", 100000, () =>
            {
                for (int i = 0; i < 100000; i++)
                {
                    _sink = reference.GameObject;
                }
            });

            Assert.Less(time, 1, "A cached get takes over 1 \u00b5s.");
            yield break;
        }

        /// <summary>What a reference does after any change in the lookup: one dictionary lookup per loaded scene.</summary>
        [UnityTest]
        public IEnumerator Resolve_AllocatesNothing_AndDoesntGrowWithEntries()
        {
            GUID missing = Perf.MakeGuid(int.MaxValue, 1);
            GameObject[][] small = LoadScenes(SceneCount, 16, 1000);
            double smallTime = Perf.Measure($"ResolveGuid, GUID not found, {SceneCount} scenes x 16 entries", 10000, () =>
            {
                for (int i = 0; i < 10000; i++)
                {
                    _sink = GuidManager.ResolveGuid(missing);
                }
            });
            foreach (GameObject[] scene in small)
            {
                yield return SceneManager.UnloadSceneAsync(scene[0].scene);
            }

            LoadScenes(SceneCount, EntriesPerScene);
            GUID first = Perf.MakeGuid(1, 0);
            GUID last = Perf.MakeGuid(SceneCount, EntriesPerScene - 1);
            Perf.AssertAllocatesNothing(() =>
            {
                _sink = GuidManager.ResolveGuid(last);
                _sink = GuidManager.ResolveGuid<GameObject>(last);
                _sink = GuidManager.ResolveGuid(last, typeof(Transform));
                _sink = GuidManager.ResolveGuid(missing);
            });

            string setup = $"{SceneCount} scenes x {EntriesPerScene} entries";
            Perf.Measure($"ResolveGuid, GUID in the first scene, {setup}", 10000, () =>
            {
                for (int i = 0; i < 10000; i++)
                {
                    _sink = GuidManager.ResolveGuid(first);
                }
            });
            Perf.Measure($"ResolveGuid<GameObject>, GUID in the last scene, {setup}", 10000, () =>
            {
                for (int i = 0; i < 10000; i++)
                {
                    _sink = GuidManager.ResolveGuid<GameObject>(last);
                }
            });
            double bigTime = Perf.Measure($"ResolveGuid, GUID not found, {setup}", 10000, () =>
            {
                for (int i = 0; i < 10000; i++)
                {
                    _sink = GuidManager.ResolveGuid(missing);
                }
            });

            Assert.Less(bigTime, 4 * smallTime + 0.5, "Resolving slows down with the number of entries.");
            Assert.Less(bigTime, 10, "Resolving through every loaded scene takes over 10 \u00b5s.");
        }

        /// <summary>Every change in the lookup makes each reference resolve again on its next get.</summary>
        [UnityTest]
        public IEnumerator ReadingReferences_AfterAChange_TakesAResolveEach()
        {
            LoadScenes(SceneCount, EntriesPerScene);
            GuidReference[] references = Enumerable.Range(0, 1000)
                .Select(i => new GuidReference(Perf.MakeGuid(1 + i % SceneCount, i))).ToArray();
            GameObject spawned = CreateRuntimeObject("Spawned");

            double time = Perf.Measure("Reading 1000 references after a change", 1000, () =>
            {
                // Any change counts; this one is cheap.
                GuidManager.Unregister(GuidManager.Register(spawned));
            }, () =>
            {
                foreach (GuidReference reference in references)
                {
                    _sink = reference.GameObject;
                }
            });

            Assert.Less(time, 10, "Reading a reference after a change takes over 10 \u00b5s.");
            yield break;
        }

        /// <summary>What a save system does for every saveable object.</summary>
        [UnityTest]
        public IEnumerator TryGetGuid_AllocatesNothing_AndIsFast()
        {
            GameObject[] objects = LoadScenes(SceneCount, EntriesPerScene)[^1];
            Assert.IsTrue(GuidManager.TryGetGuid(objects[0], out _));

            Perf.AssertAllocatesNothing(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    GuidManager.TryGetGuid(objects[i], out _);
                    GuidManager.TryGetGuid(objects[i].transform, out _);
                }
            });
            double time = Perf.Measure($"TryGetGuid, {SceneCount} scenes x {EntriesPerScene} entries", objects.Length, () =>
            {
                foreach (GameObject obj in objects)
                {
                    GuidManager.TryGetGuid(obj, out _);
                }
            });

            Assert.Less(time, 10, "TryGetGuid takes over 10 \u00b5s.");
            yield break;
        }

        [UnityTest]
        public IEnumerator SceneLoadAndUnload_StayFast_WithManyScenesAndWatchers()
        {
            LoadScenes(SceneCount - 1, EntriesPerScene);
            AddWatchers(WatcherCount, 1, EntriesPerScene);

            // Scenes whose registries wake up one by one, as when a scene finishes loading.
            var roots = new Queue<GameObject>();
            for (int s = 0; s < 8; s++)
            {
                int seed = 100 + s;
                GameObject[] targets = AddRegistryScene($"Loading{seed}",
                    Enumerable.Range(0, EntriesPerScene).Select(i => Perf.MakeGuid(seed, i)).ToArray());
                GameObject root = targets[0].scene.GetRootGameObjects().First(go => go.TryGetComponent(out GuidRegistry _));
                root.SetActive(false);
                Object.DestroyImmediate(root.GetComponent<GuidRegistry>());
                root.AddComponent<GuidRegistry>().entries.AddRange(targets.Select((target, i) =>
                    new GuidRegistry.Entry { guid = Perf.MakeGuid(seed, i).ToString(), target = target }));
                roots.Enqueue(root);
            }

            string setup = $"{EntriesPerScene} entries, with {SceneCount - 1} scenes and {WatcherCount} watchers loaded";
            var loaded = new List<GameObject>(roots);
            GameObject next = null;
            double load = Perf.Measure($"Adding a scene's registry, {setup}", 1, () => next = roots.Dequeue(), () => next.SetActive(true));
            int unloaded = 0;
            double unload = Perf.Measure($"Removing a scene's registry, {setup}", 1, () => next = loaded[unloaded++],
                () => Object.DestroyImmediate(next.GetComponent<GuidRegistry>()));

            Assert.Less(load, 50000, "Adding a registry takes over 50 ms.");
            Assert.Less(unload, 50000, "Removing a registry takes over 50 ms.");
            yield break;
        }

        /// <summary>A registration can only change what its own GUID resolves to, so its cost mustn't grow with the watchers.</summary>
        [UnityTest]
        public IEnumerator Register_CostsTheSamePerObject_WithManyWatchers()
        {
            LoadScenes(SceneCount, EntriesPerScene);
            GameObject[] spawned = Enumerable.Range(0, 2000).Select(i => CreateRuntimeObject("Spawned" + i)).ToArray();
            var guids = new GUID[spawned.Length];

            double alone = Perf.Once("Registering 1000 spawned objects, no watchers", () =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    guids[i] = GuidManager.Register(spawned[i]);
                }
            });
            AddWatchers(WatcherCount, 1, EntriesPerScene);
            double watched = Perf.Once($"Registering 1000 spawned objects, {WatcherCount} watchers", () =>
            {
                for (int i = 1000; i < 2000; i++)
                {
                    guids[i] = GuidManager.Register(spawned[i]);
                }
            });
            double unregister = Perf.Once($"Unregistering 2000 spawned objects, {WatcherCount} watchers", () =>
            {
                foreach (GUID guid in guids)
                {
                    GuidManager.Unregister(guid);
                }
            });

            Assert.Less(watched, 4 * alone + 2000, "Registering slows down with the number of watchers.");
            Assert.Less(unregister / 2000, 50, "Unregistering takes over 50 \u00b5s per GUID.");
            yield break;
        }
    }
}
