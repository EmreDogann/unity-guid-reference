using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Design rule 4: what a version control merge leaves is repaired in memory, where there is one right
    ///     answer. Merges are simulated by editing the registry's list directly, or the scene file's text.
    /// </summary>
    public class GuidMergeRepairTests : GuidTestFixture
    {
        [Test]
        public void SameGuidOnOneObjectTwice_BecomesOneEntry()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            AddRaw(registry, guid, go);

            Assert.AreEqual(1, GuidSceneRepair.RepairMerge(registry));

            Assert.AreEqual(1, registry.entries.Count);
            Assert.AreEqual(guid.ToString(), registry.entries[0].guid);
        }

        [Test]
        public void SameGuidOnTwoObjects_IsLeftForTheUser()
        {
            Scene scene = CreateScene();
            GameObject first = CreateGameObject(scene, "First");
            GameObject second = CreateGameObject(scene, "Second");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            AddRaw(registry, Parse(MergedGuidText), second);
            AddRaw(registry, Parse(MergedGuidText), first);

            Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry));
            GuidLookup.Refresh(new[] { registry });

            CollectionAssert.AreEqual(new[] { second, first }, registry.entries.Select(e => e.target),
                "Both entries stay, in the file's order.");
            CollectionAssert.AreEqual(new[] { Parse(MergedGuidText) }, GuidUtility.GetGuids(second));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(first), "The GUID resolves to the other object.");
        }

        [Test]
        public void OrphanSharingAGuidWithALiveEntry_IsDropped()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            registry.entries.Insert(0, new GuidRegistry.Entry { guid = guid.ToString() });

            GuidSceneRepair.RepairMerge(registry);

            Assert.AreEqual(1, registry.entries.Count);
            Assert.AreEqual(go, registry.entries[0].target);
        }

        [Test]
        public void EntryWithoutAValidGuid_IsRemoved_WithAWarning()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            registry.entries.Add(new GuidRegistry.Entry { guid = "not a guid", target = go });
            registry.entries.Add(new GuidRegistry.Entry());

            LogAssert.Expect(LogType.Warning, new Regex(@"Removed 2 entries from scene 'TestScene'"));
            Assert.AreEqual(2, GuidSceneRepair.RepairMerge(registry));

            CollectionAssert.AreEqual(new[] { guid.ToString() }, registry.entries.Select(e => e.guid));
        }

        [Test]
        public void CleanRegistry_IsLeftAlone_AndUnsortedEntriesAreSorted()
        {
            Scene scene = CreateScene();
            CreateGuid(CreateGameObject(scene, "A"));
            CreateGuid(CreateGameObject(scene, "B"));
            CreateGuid(CreateGameObject(scene, "C"));
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            var before = registry.entries;

            Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry));
            Assert.AreSame(before, registry.entries, "A clean registry's list was replaced.");

            registry.entries.Reverse();
            Assert.AreEqual(0, GuidSceneRepair.RepairMerge(registry), "Sorting was counted as a repair.");

            string[] guids = registry.entries.Select(e => e.guid).ToArray();
            CollectionAssert.AreEqual(guids.OrderBy(g => g, System.StringComparer.Ordinal).ToArray(), guids);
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
            Assert.AreEqual(2, Count(File.ReadAllText(path), $"- guid: {guid}"));

            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

            Assert.AreEqual(1, GuidRegistryUtility.FindRegistry(scene).entries.Count);
            Assert.IsFalse(scene.isDirty, "Merge repairs stay in memory.");

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreEqual(1, Count(File.ReadAllText(path), $"- guid: {guid}"), "The save writes the repair.");
        }

        [UnityTest]
        public IEnumerator MergedFile_WithOneGuidOnTwoObjects_OpensAsItIs_AndDeletingOneSolvesIt()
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

            LogAssert.Expect(LogType.Warning, new Regex(
                @"1 GUID\(s\) in scene 'TestScene' are already registered by 'TestScene'[\s\S]*'(First|Second)' has the GUID of '(First|Second)' in 'TestScene'"));
            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            CollectionAssert.AreEqual(new[] { firstGuid.ToString(), firstGuid.ToString() }, registry.entries.Select(e => e.guid));
            CollectionAssert.AreEquivalent(new[] { FindRoot(scene, "First"), FindRoot(scene, "Second") },
                registry.entries.Select(e => e.target));
            CollectionAssert.AreEqual(new[] { firstGuid }, GuidUtility.GetGuids(registry.entries[0].target));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(registry.entries[1].target), "Only the first entry's object has the GUID.");
            Assert.IsFalse(scene.isDirty);

            // What the warning says to do.
            Object other = registry.entries[1].target;
            Undo.DestroyObjectImmediate(registry.entries[0].target);
            yield return null;
            Assert.AreSame(other, GuidManager.ResolveGuid(firstGuid));
            CollectionAssert.IsEmpty(DeleteWarnings, "The delete warned about a GUID that still resolves.");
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
