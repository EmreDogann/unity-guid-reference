using System;
using System.Globalization;
using System.IO;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Stress tests for what the Editor runs often or on large data: undo, scene moves, assigning a reference, the
    ///     repair on scene open and the reference index.
    ///     Explicit, so the normal runs stay fast. The time limits are generous, to catch a path that turned much
    ///     slower; the logged [Perf] lines carry the numbers.
    /// </summary>
    [Explicit]
    [Category("Performance")]
    public class GuidEditorPerformanceTests : GuidTestFixture
    {
        private const int SceneCount = 8;
        private const int EntriesPerScene = 4000;

        private static readonly string Setup = $"{SceneCount} scenes x {EntriesPerScene} entries";

        /// <summary>Saved scenes full of objects with GUIDs.</summary>
        private static Scene[] CreateScenes()
        {
            var scenes = new Scene[SceneCount];
            for (int s = 0; s < SceneCount; s++)
            {
                scenes[s] = CreateScene("Perf" + s, s > 0);
                Fill(scenes[s], s + 1, EntriesPerScene);
            }

            return scenes;
        }

        /// <summary>Adds objects with GUIDs to <paramref name="scene" />, without Undo.</summary>
        private static GameObject[] Fill(Scene scene, int seed, int count)
        {
            var objects = new GameObject[count];
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            using (GuidRegistryUtility.Edit(registry, false))
            {
                for (int i = 0; i < count; i++)
                {
                    var go = new GameObject("Object" + i);
                    SceneManager.MoveGameObjectToScene(go, scene);
                    GuidRegistryUtility.Put(registry, Perf.MakeGuid(seed, i), go);
                    objects[i] = go;
                }
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            return objects;
        }

        /// <summary>Runs on every undo and redo.</summary>
        [Test]
        public void Reconcile_AfterAnUnrelatedUndo_StaysFast()
        {
            CreateScenes();

            double time = Perf.Measure($"Reconcile after an unrelated undo, {Setup}", 1, () => GuidRegistryUtility.Reconcile());

            Assert.Less(time, 100000, "Reconcile takes over 100 ms.");
        }

        /// <summary>Runs after every move across scenes, and as each scene is saved.</summary>
        [Test]
        public void MoveStrayEntries_WithNothingToMove_StaysFast()
        {
            CreateScenes();

            double time = Perf.Measure($"MoveStrayEntries with nothing to move, {Setup}", 1, GuidRegistryUtility.MoveStrayEntries);

            Assert.Less(time, 30000, "MoveStrayEntries takes over 30 ms.");
        }

        /// <summary>A click in the Inspector: the GUID is created and written with the reference, in one Undo step.</summary>
        [Test]
        public void AssigningAReference_InALargeScene_StaysFast()
        {
            Scene[] scenes = CreateScenes();
            var holder = CreateGameObject(scenes[1], "Holder").AddComponent<GuidReferenceHolder>();
            var serializedObject = new SerializedObject(holder);
            GameObject target = null;
            int created = 0;

            double time = Perf.Measure($"Assigning an object without a GUID to a reference, {Setup}", 1,
                () => target = CreateGameObject(scenes[1], "Target" + created++),
                () => Assert.IsTrue(GuidReferenceUtility.TryAssign(serializedObject.FindProperty(nameof(GuidReferenceHolder.gameObjectRef)),
                    target, out string reason), reason));

            Assert.IsTrue(GuidUtility.HasGuid(target));
            Assert.Less(time, 100000, "Assigning a reference takes over 100 ms.");
        }

        /// <summary>Runs for every registry as its scene opens.</summary>
        [Test]
        public void RepairOnOpen_WithNothingToRepair_StaysFast()
        {
            Scene scene = CreateScene();
            Fill(scene, 1, EntriesPerScene);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);

            double time = Perf.Measure($"Merge repair of a clean registry, {EntriesPerScene} entries", 1,
                () => Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry)));

            Assert.Less(time, 10000, "The merge repair takes over 10 ms.");
        }

        /// <summary>The first missed lookup walks the scene. After that, each structure change only checks whether the found objects still exist.</summary>
        [Test]
        public void ReferencedObjects_InALargeScene_StayFast()
        {
            const int objectCount = 50000;
            const int targetCount = 5000;
            const string file = "Temp/ReferencedObjectsPerformance.prefab";
            Scene scene = CreateScene();
            var objects = new GameObject[objectCount];
            for (int i = 0; i < objectCount; i++)
            {
                objects[i] = new GameObject("Object" + i, typeof(BoxCollider));
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            // Spread out, because the search stops at the last one.
            File.WriteAllLines(file, Enumerable.Range(1, targetCount)
                .Select(i => CachedTarget.Describe(Perf.MakeGuid(1, i), objects[i * objectCount / targetCount - 1])));
            GuidReferenceIndex index = GuidReferenceIndex.Current;
            string setup = $"{targetCount} referenced objects of {objectCount}";
            try
            {
                double search = Perf.Measure($"Searching {setup}", 1, () =>
                {
                    index.Update(new[] { file }, Array.Empty<string>());
                    ReferencedObjects.Forget();
                }, () => Assert.AreSame(objects[^1], GuidManager.ResolveGuid(Perf.MakeGuid(1, targetCount))));
                double refresh = Perf.Measure($"Checking {setup}", 1, () => ReferencedObjects.Refresh());
                GuidReference unsaved = null;
                double unsavedRead = Perf.Measure($"Reading a reference that isn't saved, {setup}", 1, () =>
                {
                    ReferencedObjects.Forget();
                    unsaved = CreateReference(Perf.MakeGuid(4, 1), CachedTarget.Describe(Perf.MakeGuid(4, 1), objects[^2]));
                }, () => Assert.AreSame(objects[^2], unsaved.GameObject));
                double tables = Perf.Measure($"Grouping the targets, {setup}", 1, ReferencedObjects.OnReferencesChanged,
                    () => GuidManager.ResolveGuid(Perf.MakeGuid(2, 7)));
                double lists = Perf.Measure($"Comparing the scenes' lists, {setup}", 1, () => SceneBuildDependencies.UpdateAll());

                // Every tenth object is a target, but not the first of each ten.
                double byObject = Perf.Measure($"GUIDs of objects without one, {setup}", 1000, () =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        Assert.IsFalse(GuidManager.TryGetGuid(objects[i * objectCount / targetCount], out _));
                    }
                });
                double miss = Perf.Measure($"Missed lookups, {setup}", 1000, () =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        GuidManager.ResolveGuid(Perf.MakeGuid(2, 7));
                    }
                });
                GuidReference broken = CreateReference(Perf.MakeGuid(2, 7),
                    $"guidref/{Perf.MakeGuid(2, 7)}/{Perf.MakeGuid(3, 1)}/7/UnityEngine.GameObject/");
                double read = Perf.Measure("Reading a broken reference", 1000, () =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        Assert.IsTrue(broken.HasGuid && !broken.GameObject);
                    }
                });

                Assert.Less(search, 500000, "Searching takes over 500 ms.");
                Assert.Less(unsavedRead, 500000, "Reading a reference that isn't saved takes over 500 ms.");
                Assert.Less(tables, 100000, "Grouping the targets takes over 100 ms.");
                Assert.Less(lists, 100000, "Comparing the scenes' lists takes over 100 ms.");
                Assert.Less(byObject, 20, "Asking for an object's GUID takes over 20 \u00b5s.");
                Assert.Less(read, 20, "Reading a broken reference takes over 20 \u00b5s.");
                Assert.Less(refresh, 30000, "Checking takes over 30 ms.");
                Assert.Less(miss, 20, "A missed lookup takes over 20 \u00b5s.");
            }
            finally
            {
                index.Update(Array.Empty<string>(), new[] { file });
                File.Delete(file);
            }
        }

        private static GuidReference CreateReference(GUID guid, string cachedTarget)
        {
            return JsonUtility.FromJson<GuidReference>($"{{\"guid\":\"{guid}\",\"cachedTarget\":\"{cachedTarget}\"}}");
        }

        /// <summary>The full build, an update after a save, and the cache.</summary>
        [Test]
        public void ReferenceIndex_StaysFast()
        {
            const int files = 400;
            const int referencesPerFile = 25;
            const string folder = "Temp/GuidReferenceIndexPerformance";
            Directory.CreateDirectory(folder);
            try
            {
                string filler = string.Concat(Enumerable.Range(0, 4000).Select(i => $"  m_LocalPosition: {{x: {i}, y: 0.5, z: -{i}}}\n"));
                string[] paths = Enumerable.Range(0, files).Select(i => $"{folder}/{i}.prefab").ToArray();
                for (int i = 0; i < files; i++)
                {
                    File.WriteAllText(paths[i], filler + string.Concat(Enumerable.Range(0, referencesPerFile).Select(n =>
                        $"    cachedTarget: guidref/{Perf.MakeGuid(i + 1, n)}/{Perf.MakeGuid(1, n)}/{n + 1}/UnityEngine.GameObject/\n")) + filler);
                }

                string size = (paths.Sum(path => new FileInfo(path).Length) / 1000000).ToString(CultureInfo.InvariantCulture);
                string setup = $"{files * referencesPerFile} references in {files} files of {size} MB together";
                GuidReferenceIndex index = null;
                double build = Perf.Measure($"Indexing {setup}", 1, () =>
                {
                    index = new GuidReferenceIndex();
                    index.Update(paths, Array.Empty<string>());
                });
                Assert.AreEqual(files * referencesPerFile, index.Files.Values.Sum(file => file.References.Length));

                double update = Perf.Measure($"Updating the index after one file, {setup}", 1, () => index.Update(paths.Take(1), Array.Empty<string>()));
                double save = Perf.Measure($"Saving the index's cache, {setup}", 1, () => index.Save($"{folder}/Cache.bin"));
                double load = Perf.Measure($"Loading the index's cache, {setup}", 1, () => GuidReferenceIndex.Load($"{folder}/Cache.bin"));

                Assert.Less(build, 2000000, "Indexing takes over 2 s.");
                Assert.Less(update, 20000, "Updating one file takes over 20 ms.");
                Assert.Less(save + load, 100000, "Saving and loading the cache takes over 100 ms.");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
