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
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Stress tests for what the Editor runs often or on large data: undo, scene moves, assigning a reference, the
    ///     <see cref="RequiresGuidAttribute" /> hook, the repair on scene open and the reference index.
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

        /// <summary>Saved scenes full of objects with GUIDs. The objects of the first scene carry a marked component.</summary>
        private static Scene[] CreateScenes()
        {
            var scenes = new Scene[SceneCount];
            for (int s = 0; s < SceneCount; s++)
            {
                scenes[s] = CreateScene("Perf" + s, s > 0);
                Fill(scenes[s], s + 1, EntriesPerScene, s == 0);
            }

            return scenes;
        }

        /// <summary>Adds objects with GUIDs to <paramref name="scene" />, without Undo.</summary>
        private static GameObject[] Fill(Scene scene, int seed, int count, bool marked = false)
        {
            var objects = new GameObject[count];
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            using (GuidRegistryUtility.Edit(registry, false))
            {
                for (int i = 0; i < count; i++)
                {
                    var go = new GameObject("Object" + i);
                    SceneManager.MoveGameObjectToScene(go, scene);
                    Object target = marked ? go.AddComponent<RequiresGuidComponent>() : go;
                    GuidRegistryUtility.Put(registry, Perf.MakeGuid(seed, i), target);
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

            Assert.Less(time, 30000, "Reconcile takes over 30 ms.");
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

        /// <summary>Runs on every component added and object created, for the objects the change names.</summary>
        [Test]
        public void RequiresGuid_CheckAfterAChange_DoesntGrowWithTheScenes()
        {
            Scene[] scenes = CreateScenes();
            GameObject changed = FindRoot(scenes[0], "Object0");

            double time = Perf.Measure($"Looking for missing [RequiresGuid] GUIDs after a change to one object, {Setup}", 1000, () =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    GuidRequirements.FindMissing(changed, true);
                }
            });

            Assert.IsEmpty(GuidRequirements.FindMissing(changed, true));
            Assert.Less(time, 100, "The check after a change takes over 100 \u00b5s.");
        }

        /// <summary>Runs as each scene is saved.</summary>
        [Test]
        public void RequiresGuid_CheckOnSave_StaysFast()
        {
            Scene[] scenes = CreateScenes();

            double time = Perf.Measure($"Looking for missing [RequiresGuid] GUIDs in a scene being saved, {Setup}, {EntriesPerScene} marked", 1,
                () => Assert.IsEmpty(GuidRequirements.FindMissing(scenes[0])));

            Assert.Less(time, 50000, "The check on save takes over 50 ms.");
        }

        /// <summary>As when a scene full of saveable objects is saved, or a prefab with many of them is placed.</summary>
        [Test]
        public void RequiresGuid_CreatingManyGuids_StaysFast()
        {
            Scene scene = CreateScene();
            for (int i = 0; i < 2000; i++)
            {
                var go = new GameObject("Saveable" + i);
                SceneManager.MoveGameObjectToScene(go, scene);
                go.AddComponent<RequiresGuidComponent>();
            }

            double time = Perf.Once("Creating 2000 [RequiresGuid] GUIDs in one scene", () => GuidRequirements.CreateMissing(scene, false));

            Assert.AreEqual(2000, GuidRegistryUtility.FindRegistry(scene).entries.Count);
            Assert.Less(time, 5000000, "Creating 2000 GUIDs takes over 5 s.");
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
