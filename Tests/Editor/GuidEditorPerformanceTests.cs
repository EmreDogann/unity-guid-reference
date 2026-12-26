using System;
using System.Collections.Generic;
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
    ///     Measures code that runs often in the Editor or that handles large scenes. The time limits are generous, so
    ///     they only catch code that has become much slower, and the measured times are logged with a [Perf] prefix.
    /// </summary>
    [Explicit]
    [Category("Performance")]
    public class GuidEditorPerformanceTests : GuidTestFixture
    {
        private const int SceneCount = 8;
        private const int EntriesPerScene = 4000;

        private static readonly string Setup = $"{SceneCount} scenes x {EntriesPerScene} entries";

        /// <summary>Creates and saves scenes that are full of objects with GUIDs.</summary>
        private static Scene[] CreateScenes()
        {
            var scenes = new Scene[SceneCount];
            for (int s = 0; s < SceneCount; s++)
            {
                scenes[s] = CreateScene("Perf" + s, s > 0);
                AddObjectsWithGuids(scenes[s], s + 1, EntriesPerScene);
            }

            return scenes;
        }

        private static GameObject[] AddObjectsWithGuids(Scene scene, int seed, int count)
        {
            var objects = new GameObject[count];
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            using (GuidRegistryUtility.BeginEdit(registry, recordUndo: false))
            {
                for (int i = 0; i < count; i++)
                {
                    var go = new GameObject("Object" + i);
                    SceneManager.MoveGameObjectToScene(go, scene);
                    GuidRegistryUtility.AddEntry(registry, Perf.MakeGuid(seed, i), go);
                    objects[i] = go;
                }
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            return objects;
        }

        /// <summary>This code runs on every undo and redo.</summary>
        [Test]
        public void RebuildOutdatedIndexes_AfterAnUnrelatedUndo_StaysFast()
        {
            CreateScenes();

            double time = Perf.Measure($"Rebuilding outdated indexes after an unrelated undo, {Setup}", 1, () => GuidRegistryUtility.RebuildOutdatedIndexes());

            Assert.Less(time, 100000, "Rebuilding outdated indexes takes over 100 ms.");
        }

        /// <summary>This code runs whenever an object moves to another scene, and before a scene is saved.</summary>
        [Test]
        public void MoveStrayEntries_WithNothingToMove_StaysFast()
        {
            CreateScenes();

            double time = Perf.Measure($"MoveStrayEntries with nothing to move, {Setup}", 1, GuidRegistryUtility.MoveStrayEntries);

            Assert.Less(time, 30000, "MoveStrayEntries takes over 30 ms.");
        }

        /// <summary>
        ///     This is what happens when an object is assigned in the Inspector. A reference in the same scene also
        ///     adds a registry entry.
        /// </summary>
        [Test]
        public void AssigningAReference_InALargeScene_StaysFast([Values] bool inSameScene)
        {
            Scene[] scenes = CreateScenes();
            var holder = CreateGameObject(scenes[inSameScene ? 1 : 0], "Holder").AddComponent<GuidReferenceHolder>();
            var serializedObject = new SerializedObject(holder);
            GameObject target = null;
            int created = 0;

            double time = Perf.Measure($"Assigning an object in {(inSameScene ? "the same" : "another")} scene, {Setup}", 1,
                () => target = CreateGameObject(scenes[1], "Target" + created++),
                () => Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(serializedObject.FindProperty(nameof(GuidReferenceHolder.gameObjectRef)),
                    target, out string reason), reason));
            Assert.AreEqual(inSameScene, GuidLookup.HasRegisteredGuid(target));

            double inCode = Perf.Measure($"Making a reference to an object in code, {Setup}", 100, () =>
            {
                for (int i = 0; i < 100; i++)
                {
                    Assert.IsTrue(new GuidReference(target).HasGuid);
                }
            });

            Assert.Less(time, 100000, "Assigning a reference takes over 100 ms.");
            Assert.Less(inCode, 500, "Making a reference in code takes over 0.5 ms.");
        }

        /// <summary>This code runs for every registry when its scene is opened.</summary>
        [Test]
        public void RepairOnOpen_WithNothingToRepair_StaysFast()
        {
            Scene scene = CreateScene();
            AddObjectsWithGuids(scene, 1, EntriesPerScene);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);

            double time = Perf.Measure($"Merge repair of a clean registry, {EntriesPerScene} entries", 1,
                () => Assert.AreEqual(0, GuidSceneRepair.RepairMergedEntries(registry)));

            Assert.Less(time, 10000, "The merge repair takes over 10 ms.");
        }

        /// <summary>
        ///     Before the delete warning is shown, every script in the scenes with unsaved changes is checked for the
        ///     deleted object's GUID.
        /// </summary>
        [Test]
        public void FindingUsedGuids_InALargeScene_StaysFast()
        {
            const int scriptCount = 10000;
            Scene scene = CreateScene();
            var holder = new GameObject("Holder").AddComponent<GuidReferenceHolder>();
            for (int i = 1; i < scriptCount; i++)
            {
                new GameObject("Object" + i, typeof(GuidReferenceHolder));
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GUID used = AssignReference(holder, "gameObjectRef", holder.gameObject);
            Assert.IsTrue(scene.isDirty);
            var guids = new HashSet<GUID> { used, Perf.MakeGuid(5, 1) };
            double time = Perf.Measure($"Looking for a GUID in {scriptCount} scripts", 1,
                () => CollectionAssert.AreEqual(new[] { used }, GuidReferenceUtility.FindUsedGuids(guids)));
            Assert.Less(time, 500000, "Looking for a GUID takes over 500 ms.");
        }

        /// <summary>
        ///     The first lookup that no registry can answer searches the whole scene. After that, a change to the scene
        ///     only checks whether the objects that were found still exist.
        /// </summary>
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

            // The targets are spread over the scene, because the search stops as soon as it has found the last one.
            File.WriteAllLines(file, Enumerable.Range(1, targetCount)
                .Select(i => CachedTarget.FormatReferenceLine(Perf.MakeGuid(1, i), objects[i * objectCount / targetCount - 1])));
            GuidReferenceIndex index = GuidReferenceIndex.Current;
            string setup = $"{targetCount} referenced objects of {objectCount}";
            try
            {
                double search = Perf.Measure($"Searching {setup}", 1, () =>
                {
                    index.UpdateFiles(new[] { file }, Array.Empty<string>());
                    ReferencedObjects.ClearAll();
                }, () => Assert.AreSame(objects[^1], GuidManager.ResolveGuid(Perf.MakeGuid(1, targetCount))));
                double refresh = Perf.Measure($"Checking {setup}", 1, () => ReferencedObjects.UpdateFoundObjects());
                double changes = Perf.Measure($"Looking for changed objects, {setup}", 1, ReferencedObjects.AddEntriesForChangedObjects);
                GuidReference unsaved = null;
                double unsavedRead = Perf.Measure($"Reading a reference that isn't saved, {setup}", 1, () =>
                {
                    ReferencedObjects.ClearAll();
                    unsaved = CreateReference(Perf.MakeGuid(4, 1), CachedTarget.FormatReferenceLine(Perf.MakeGuid(4, 1), objects[^2]));
                }, () => Assert.AreSame(objects[^2], unsaved.GameObject));
                double tables = Perf.Measure($"Grouping the targets, {setup}", 1, ReferencedObjects.ClearSavedTargets,
                    () => GuidManager.ResolveGuid(Perf.MakeGuid(2, 7)));
                double comparison = Perf.Measure($"Comparing the scenes' targets, {setup}", 1, () => SceneBuildDependencies.UpdateDependencies());

                // Every tenth object is a target, so the first object of each ten has no GUID.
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

                GUID missing = Perf.MakeGuid(4, 2);
                CachedTarget.TryParseReferenceLine(CachedTarget.FormatReferenceLine(missing, objects[0]), out CachedTarget known);
                GuidLookup.TryResolve(missing, out _, $"guidref/{missing}/{known.Scene}/7/UnityEngine.GameObject/");
                (GameObject, bool)[] changed = { (objects[0], true) };
                double oneChange = Perf.Measure($"Checking one changed object for a broken reference, {setup}", 1,
                    () => ReferencedObjects.UpdateFoundObjects(changed));
                for (int i = 1; i <= targetCount; i++)
                {
                    UnityEngine.Object.DestroyImmediate(objects[i * objectCount / targetCount - 1]);
                }

                double delete = Perf.MeasureOnce($"Counting {targetCount} deleted objects", () => GuidRegistryUtility.RemoveDeletedObjects());

                Assert.Less(search, 500000, "Searching takes over 500 ms.");
                Assert.Less(oneChange, 10000, "Checking one changed object takes over 10 ms.");
                Assert.Less(delete, 100000, "Counting the deleted objects takes over 100 ms.");
                Assert.Less(unsavedRead, 500000, "Reading a reference that isn't saved takes over 500 ms.");
                Assert.Less(tables, 100000, "Grouping the targets takes over 100 ms.");
                Assert.Less(comparison, 100000, "Comparing the scenes' targets takes over 100 ms.");
                Assert.Less(byObject, 20, "Asking for an object's GUID takes over 20 \u00b5s.");
                Assert.Less(read, 20, "Reading a broken reference takes over 20 \u00b5s.");
                Assert.Less(refresh, 30000, "Checking takes over 30 ms.");
                Assert.Less(changes, 30000, "Looking for changed objects takes over 30 ms.");
                Assert.Less(miss, 20, "A missed lookup takes over 20 \u00b5s.");
            }
            finally
            {
                index.UpdateFiles(Array.Empty<string>(), new[] { file });
                File.Delete(file);
            }
        }

        private static GuidReference CreateReference(GUID guid, string cachedTarget)
        {
            return JsonUtility.FromJson<GuidReference>($"{{\"guid\":\"{guid}\",\"cachedTarget\":\"{cachedTarget}\"}}");
        }

        /// <summary>
        ///     This measures reading all files, updating the index after a file is saved, and using the cache.
        /// </summary>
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
                    index.UpdateFiles(paths, Array.Empty<string>());
                });
                Assert.AreEqual(files * referencesPerFile, index.Files.Values.Sum(file => file.References.Length));

                double update = Perf.Measure($"Updating the index after one file, {setup}", 1, () => index.UpdateFiles(paths.Take(1), Array.Empty<string>()));
                double save = Perf.Measure($"Saving the index's cache, {setup}", 1, () => index.SaveCache($"{folder}/Cache.bin"));
                double load = Perf.Measure($"Loading the index's cache, {setup}", 1, () => GuidReferenceIndex.LoadCache($"{folder}/Cache.bin"));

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
