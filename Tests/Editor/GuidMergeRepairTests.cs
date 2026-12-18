using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Design rule 4: what a version control merge leaves is repaired in memory, where there is one right
    ///     answer. Merges are simulated by editing the registry's list directly, or the scene file's text.
    /// </summary>
    public class GuidMergeRepairTests : GuidTestFixture
    {
        /// <summary>Appends an entry as a merge would, unsorted and unchecked.</summary>
        private static void AddRaw(GuidRegistry registry, string guid, Object target, bool isMain = false)
        {
            GuidRegistry.Entry entry = GuidRegistryUtility.CreateEntry(Parse(guid), target);
            entry.isMain = isMain;
            registry.entries.Add(entry);
        }

        [Test]
        public void SameGuidOnOneObjectTwice_BecomesOneEntry_KeepingMain()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            AddRaw(registry, guid.ToString(), go, true);

            Assert.AreEqual(1, GuidSceneRepair.RepairMerge(registry));

            Assert.AreEqual(1, registry.Entries.Count);
            Assert.AreEqual(guid.ToString(), registry.Entries[0].guid);
            Assert.IsTrue(registry.Entries[0].isMain);
        }

        [Test]
        public void SameGuidOnTwoObjects_IsLeftForTheUser()
        {
            Scene scene = CreateScene();
            GameObject first = CreateGameObject(scene, "First");
            GameObject second = CreateGameObject(scene, "Second");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            AddRaw(registry, MergedGuidText, second);
            AddRaw(registry, MergedGuidText, first);

            Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry));

            CollectionAssert.AreEqual(new[] { Parse(MergedGuidText) }, GuidUtility.GetGuids(first));
            CollectionAssert.AreEqual(new[] { Parse(MergedGuidText) }, GuidUtility.GetGuids(second));
            Assert.AreEqual(second, registry.Entries[0].target, "The file's order stays within a GUID.");
        }

        [Test]
        public void ObjectWithoutMain_GetsItsLowestGuidMarked()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            AddRaw(registry, "f0000000000000000000000000000001", go);
            AddRaw(registry, MergedGuidText, go);

            GuidSceneRepair.RepairMerge(registry);

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(Parse(MergedGuidText), main);
            Assert.AreEqual(1, registry.Entries.Count(e => e.isMain));
        }

        [Test]
        public void ObjectWithTwoMarkedMain_KeepsOnlyTheLowest()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            AddRaw(registry, "f0000000000000000000000000000001", go, true);
            AddRaw(registry, MergedGuidText, go, true);

            GuidSceneRepair.RepairMerge(registry);

            Assert.AreEqual(1, registry.Entries.Count(e => e.isMain));
            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(Parse(MergedGuidText), main);
        }

        [Test]
        public void OrphanSharingAGuidWithALiveEntry_IsDropped()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            registry.entries.Insert(0, new GuidRegistry.Entry { guid = guid.ToString() });

            GuidSceneRepair.RepairMerge(registry);

            Assert.AreEqual(1, registry.Entries.Count);
            Assert.AreEqual(go, registry.Entries[0].target);
        }

        [Test]
        public void UnsortedEntries_AreSorted()
        {
            Scene scene = CreateScene();
            CreateGuid(CreateGameObject(scene, "A"));
            CreateGuid(CreateGameObject(scene, "B"));
            CreateGuid(CreateGameObject(scene, "C"));
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            registry.entries.Reverse();

            Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry));

            string[] guids = registry.Entries.Select(e => e.guid).ToArray();
            CollectionAssert.AreEqual(guids.OrderBy(g => g, System.StringComparer.Ordinal).ToArray(), guids);
        }

        [Test]
        public void CleanRegistry_IsLeftAlone()
        {
            Scene scene = CreateScene();
            CreateGuid(CreateGameObject(scene, "A"));
            CreateGuid(CreateGameObject(scene, "B"));
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            var before = registry.entries;

            Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry));
            Assert.AreSame(before, registry.entries);
        }

        [Test]
        public void MergedFile_OnOpen_IsRepairedInMemory_AndStaysClean()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Cube");
            GUID guid = CreateGuid(go);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            string path = scene.path;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // As if two branches each wrote the same entry and the merge kept both blocks.
            string file = File.ReadAllText(path);
            Match block = Regex.Match(file, $@"  - guid: {guid}\r?\n(    .*\r?\n)+");
            Assert.IsTrue(block.Success, "The entry's block wasn't found.");
            File.WriteAllText(path, file.Insert(block.Index, block.Value));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.AreEqual(2, Count(File.ReadAllText(path), guid.ToString()));

            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

            Assert.AreEqual(1, GuidRegistryUtility.TryGetRegistry(scene).Entries.Count);
            Assert.IsFalse(scene.isDirty, "Merge repairs stay in memory.");

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreEqual(1, Count(File.ReadAllText(path), guid.ToString()), "The save writes the repair.");
        }

        [Test]
        public void MergedFile_WithOneGuidOnTwoObjects_OpensAsItIs()
        {
            Scene scene = CreateScene();
            GameObject first = CreateGameObject(scene, "First");
            GameObject second = CreateGameObject(scene, "Second");
            GUID firstGuid = CreateGuid(first);
            GUID secondGuid = CreateGuid(second);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            string path = scene.path;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // As if another branch gave the second object the first object's GUID.
            File.WriteAllText(path, File.ReadAllText(path).Replace(secondGuid.ToString(), firstGuid.ToString()));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

            CollectionAssert.AreEqual(new[] { firstGuid }, GuidUtility.GetGuids(FindRoot(scene, "First")));
            CollectionAssert.AreEqual(new[] { firstGuid }, GuidUtility.GetGuids(FindRoot(scene, "Second")));
            Assert.IsFalse(scene.isDirty);
        }

        private static int Count(string text, string value)
        {
            int count = 0;
            for (int i = text.IndexOf(value, System.StringComparison.Ordinal); i >= 0;
                 i = text.IndexOf(value, i + value.Length, System.StringComparison.Ordinal))
            {
                count++;
            }

            return count;
        }
    }
}
