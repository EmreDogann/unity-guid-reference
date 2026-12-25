using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>What the index finds, and that it follows every change.</summary>
    public class GuidReferenceIndexTests : GuidTestFixture
    {
        private const string CacheFile = "Temp/GuidReferenceIndexTests.bin";

        private Scene _targets;

        [SetUp]
        public void CreateTargets()
        {
            _targets = CreateScene("Targets");
        }

        [TearDown]
        public void DeleteCacheFile()
        {
            File.Delete(CacheFile);
        }

        /// <summary>Assigns a new object to the reference at <paramref name="path" />.</summary>
        private GUID AssignNewTarget(Object holder, string path)
        {
            return Assign(holder, path, CreateGameObject(_targets, path));
        }

        private static GUID[] FindReferences(string path)
        {
            return GuidReferenceIndex.Current.Files.TryGetValue(path, out FileGuids file)
                ? file.References.Select(target => target.Guid).ToArray()
                : new GUID[0];
        }

        /// <summary>The GUIDs that references give to objects in <paramref name="scene" />.</summary>
        private static GUID[] FindTargets(Scene scene)
        {
            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            return GuidReferenceIndex.Current.Files.Values.SelectMany(file => file.References)
                .Where(target => target.Scene == sceneGuid).Select(target => target.Guid).Distinct().ToArray();
        }

        private static void AssertEqualsAFullBuild(string message = null)
        {
            AssertSame(GuidReferenceIndex.Build(), GuidReferenceIndex.Current, message);
        }

        private static void AssertSame(GuidReferenceIndex expected, GuidReferenceIndex actual, string message = null)
        {
            CollectionAssert.AreEquivalent(expected.Files.Keys, actual.Files.Keys, message);
            foreach (KeyValuePair<string, FileGuids> file in expected.Files)
            {
                Assert.IsTrue(file.Value.HasSameContent(actual.Files[file.Key]), $"{message} {file.Key}");
            }
        }

        private NestedReferenceHolder CreateHolder(Scene scene)
        {
            var holder = CreateGameObject(scene, "Holder").AddComponent<NestedReferenceHolder>();
            holder.array = new[] { new GuidReference(), new GuidReference() };
            holder.list = new List<GuidReference> { new GuidReference() };
            holder.nestedList = new List<NestedReferenceHolder.Nested> { new NestedReferenceHolder.Nested() };
            holder.node = new NestedReferenceHolder.Node { next = new NestedReferenceHolder.Node() };
            return holder;
        }

        [Test]
        public void Scene_ListsReferencesAtEveryDepth_AndItsRegistry()
        {
            Scene owner = CreateScene("Owner", true);
            NestedReferenceHolder holder = CreateHolder(owner);
            GUID[] guids = new[] { "array.Array.data[1]", "list.Array.data[0]", "nested.reference", "nestedList.Array.data[0].reference", "node.next.reference" }
                .Select(path => AssignNewTarget(holder, path)).ToArray();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            CollectionAssert.AreEquivalent(guids, FindReferences(owner.path));
            CollectionAssert.AreEquivalent(guids, GuidReferenceIndex.Current.Files[_targets.path].Registered);
            CollectionAssert.AreEquivalent(guids, FindTargets(_targets));
            CollectionAssert.IsEmpty(FindTargets(owner));
            AssertEqualsAFullBuild();
        }

        /// <summary>An override only stores what differs from the prefab.</summary>
        [Test]
        public void PrefabOverride_KeepsItsWholeTarget_InTheSameSceneAsThePrefabs()
        {
            Scene owner = CreateScene("Owner", true);
            GameObject prefab = CreatePrefabAsset(new GameObject("Crate", typeof(GuidReferenceHolder)), "Crate");
            GUID inPrefab = AssignNewTarget(prefab.GetComponent<GuidReferenceHolder>(), "gameObjectRef");
            AssetDatabase.SaveAssets();
            var instance = InstantiatePrefab(prefab, owner).GetComponent<GuidReferenceHolder>();
            GUID inOverride = AssignNewTarget(instance, "gameObjectRef");
            instance.array = new[] { new GuidReference() };
            GUID inArray = AssignNewTarget(instance, "array.Array.data[0]");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            CollectionAssert.AreEqual(new[] { inPrefab }, FindReferences(PrefabPath("Crate")));
            CollectionAssert.AreEquivalent(new[] { inOverride, inArray }, FindReferences(owner.path));
            foreach (CachedTarget target in GuidReferenceIndex.Current.Files[owner.path].References)
            {
                Assert.AreEqual(target.Guid, GuidHash.Compute(target.Scene, target.FileId, 0), "The override lost part of its target.");
                Assert.AreEqual(Hash128.Compute("UnityEngine.GameObject"), target.Type);
            }

            AssertEqualsAFullBuild();
        }

        [Test]
        public void Assets_AreIndexed_AlsoWhenTheyAreAlwaysBinary()
        {
            foreach (ScriptableObject asset in new ScriptableObject[]
                         { ScriptableObject.CreateInstance<GuidReferenceAsset>(), ScriptableObject.CreateInstance<BinaryReferenceAsset>() })
            {
                string path = $"{TempFolder}/{asset.GetType().Name}.asset";
                AssetDatabase.CreateAsset(asset, path);
                GUID guid = AssignNewTarget(asset, "reference");
                AssetDatabase.SaveAssets();

                CollectionAssert.AreEqual(new[] { guid }, FindReferences(path), path);
            }

            AssertEqualsAFullBuild();
        }

        /// <summary>A team can keep part of its game in packages.</summary>
        [Test]
        public void PackageFiles_AreIndexed()
        {
            PackageInfo package = PackageInfo.FindForAssembly(typeof(GuidReferenceIndex).Assembly);
            if (package.source != PackageSource.Local && package.source != PackageSource.Embedded)
            {
                Assert.Ignore("Unity can only save files in a local or embedded package.");
            }

            string path = $"{package.assetPath}/Tests/Editor/__GuidReferenceIndexTests.asset";
            try
            {
                var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
                AssetDatabase.CreateAsset(asset, path);
                GUID guid = AssignNewTarget(asset, "reference");
                AssetDatabase.SaveAssets();

                CollectionAssert.AreEqual(new[] { guid }, FindReferences(path));
                AssertEqualsAFullBuild();
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }

            CollectionAssert.IsEmpty(FindReferences(path));
        }

        [Test]
        public void Index_FollowsEveryChange()
        {
            string folder = $"{TempFolder}/Folder";
            AssetDatabase.CreateFolder(TempFolder, "Folder");
            string path = $"{folder}/A.asset";
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, path);
            CollectionAssert.IsEmpty(FindReferences(path));

            GUID first = AssignNewTarget(asset, "reference");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(new[] { first }, FindReferences(path));

            GUID second = AssignNewTarget(asset, "reference");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(new[] { second }, FindReferences(path), "Changed");

            string copy = $"{folder}/B.asset";
            Assert.IsTrue(AssetDatabase.CopyAsset(path, copy));
            CollectionAssert.AreEqual(new[] { second }, FindReferences(copy), "Copied");

            // As version control does it.
            File.WriteAllText(copy, File.ReadAllText(copy).Replace(second.ToString(), first.ToString()));
            AssetDatabase.Refresh();
            CollectionAssert.AreEqual(new[] { first }, FindReferences(copy), "Changed outside Unity");
            CollectionAssert.AreEqual(new[] { second }, FindReferences(path));

            string movedFolder = $"{TempFolder}/Moved";
            Assert.IsEmpty(AssetDatabase.MoveAsset(folder, movedFolder));
            CollectionAssert.IsEmpty(FindReferences(path), "The old path is still listed after a move.");
            CollectionAssert.AreEqual(new[] { second }, FindReferences($"{movedFolder}/A.asset"), "Moved");
            AssertEqualsAFullBuild("Moved");

            Assign(AssetDatabase.LoadAssetAtPath<GuidReferenceAsset>($"{movedFolder}/A.asset"), "reference", null);
            AssetDatabase.SaveAssets();
            CollectionAssert.IsEmpty(FindReferences($"{movedFolder}/A.asset"), "Cleared");

            Assert.IsTrue(AssetDatabase.DeleteAsset(movedFolder));
            CollectionAssert.IsEmpty(FindReferences($"{movedFolder}/B.asset"), "Deleted with its folder");
            AssertEqualsAFullBuild("Deleted");
        }

        /// <summary>An import must not have to wait until all the project's files are read.</summary>
        [Test]
        public void Import_WithoutAnIndex_DoesntBuildIt_AndDropsAnUnusableCache()
        {
            const string cache = "Library/GuidReferenceIndex.bin";
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            GUID guid = AssignNewTarget(asset, "reference");

            FieldInfo current = typeof(GuidReferenceIndex).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic);
            current.SetValue(null, null);
            File.WriteAllText(cache, "Another version's cache");
            AssetDatabase.SaveAssets();
            Assert.IsNull(current.GetValue(null));
            Assert.IsFalse(File.Exists(cache));

            CollectionAssert.AreEqual(new[] { guid }, FindReferences($"{TempFolder}/A.asset"));
            Assert.IsTrue(File.Exists(cache), "The first use builds the index and its cache.");
        }

        /// <summary>The changes come after the scan has read every file, but before it ends.</summary>
        [Test]
        public void ChangesDuringAScan_AreInTheIndex()
        {
            var assets = new Dictionary<string, GuidReferenceAsset>();
            foreach (string name in new[] { "Changed", "Moved", "Deleted", "Replaced" })
            {
                assets.Add(name, ScriptableObject.CreateInstance<GuidReferenceAsset>());
                AssetDatabase.CreateAsset(assets[name], $"{TempFolder}/{name}.asset");
                AssignNewTarget(assets[name], "reference");
            }

            AssetDatabase.SaveAssets();

            // Assigned before the scan, because assigning waits for it, but only saved during it.
            GUID changed = AssignNewTarget(assets["Changed"], "reference");
            var added = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            GUID inAdded = AssignNewTarget(added, "reference");
            GuidReferenceIndex.StartScan(2);
            GuidFileScan scan = GuidReferenceIndex.Scan;
            Assert.IsTrue(SpinWait.SpinUntil(() => scan.IsDone, 60000), "The scan doesn't end by itself.");

            AssetDatabase.CreateAsset(added, $"{TempFolder}/Added.asset");
            AssetDatabase.SaveAssets();
            Assert.IsEmpty(AssetDatabase.MoveAsset($"{TempFolder}/Moved.asset", $"{TempFolder}/New.asset"));
            Assert.IsTrue(AssetDatabase.DeleteAsset($"{TempFolder}/Deleted.asset"));
            Assert.IsTrue(AssetDatabase.DeleteAsset($"{TempFolder}/Replaced.asset"));
            Assert.IsTrue(AssetDatabase.CopyAsset($"{TempFolder}/Changed.asset", $"{TempFolder}/Replaced.asset"));
            Assert.AreSame(scan, GuidReferenceIndex.Scan, "A change ended the scan.");
            Assert.IsNull(GuidReferenceIndex.Existing);

            AssertEqualsAFullBuild();
            Assert.IsNull(GuidReferenceIndex.Scan);
            CollectionAssert.AreEqual(new[] { changed }, FindReferences($"{TempFolder}/Changed.asset"));
            CollectionAssert.AreEqual(new[] { changed }, FindReferences($"{TempFolder}/Replaced.asset"));
            CollectionAssert.AreEqual(new[] { inAdded }, FindReferences($"{TempFolder}/Added.asset"));
        }

        /// <summary>A file that keeps its write time shows that it isn't read again, because its new content is missed.</summary>
        [Test]
        public void FilesImportedDuringAScan_AreOnlyReadAgain_IfTheyChanged()
        {
            const string folder = "Temp/GuidFileScanTests";
            string[] paths = new[] { "Same", "Written", "MovedAndBack" }.Select(name => $"{folder}/{name}.asset").ToArray();
            var before = GUID.Generate();
            var after = GUID.Generate();
            static string Line(GUID guid)
            {
                return $"guidref/{guid}/{GUID.Generate()}/5/{typeof(GameObject).FullName}/";
            }

            Directory.CreateDirectory(folder);
            try
            {
                foreach (string path in paths)
                {
                    File.WriteAllText(path, Line(before));
                    File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddHours(-1));
                }

                var scan = new GuidFileScan(new GuidReferenceIndex(), paths);
                scan.UseThreads(1);
                Assert.IsTrue(SpinWait.SpinUntil(() => scan.IsDone, 60000));
                foreach (string path in paths)
                {
                    System.DateTime written = File.GetLastWriteTimeUtc(path);
                    File.WriteAllText(path, Line(after));
                    if (path != paths[1])
                    {
                        File.SetLastWriteTimeUtc(path, written);
                    }
                }

                scan.ReadAgain(new string[0], new[] { paths[2] });
                scan.ReadAgain(paths, new string[0]);
                Assert.IsTrue(scan.Finish());
                CollectionAssert.AreEqual(new[] { before, after, after },
                    paths.Select(path => scan.Index.Files[path].References.Single().Guid));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [UnityTest]
        public IEnumerator Scan_EndsByItself_AndSavesTheCache()
        {
            File.Delete("Library/GuidReferenceIndex.bin");
            GuidReferenceIndex.StartScan(1);
            for (double end = EditorApplication.timeSinceStartup + 60; GuidReferenceIndex.Scan != null && EditorApplication.timeSinceStartup < end;)
            {
                yield return null;
            }

            Assert.IsNull(GuidReferenceIndex.Scan);
            Assert.IsNotNull(GuidReferenceIndex.Existing);
            AssertSame(GuidReferenceIndex.Current, GuidReferenceIndex.Load("Library/GuidReferenceIndex.bin"));
            AssertEqualsAFullBuild();
        }

        [Test]
        public void Targets_FollowAChange()
        {
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            CollectionAssert.IsEmpty(FindTargets(_targets));

            GUID guid = AssignNewTarget(asset, "reference");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(new[] { guid }, FindTargets(_targets));

            AssetDatabase.DeleteAsset($"{TempFolder}/A.asset");
            CollectionAssert.IsEmpty(FindTargets(_targets));
        }

        [Test]
        public void Cache_GivesTheSameIndex_UnlessItsDamagedOrFromAnotherVersion()
        {
            Scene owner = CreateScene("Owner", true);
            NestedReferenceHolder holder = CreateHolder(owner);
            AssignNewTarget(holder, "nested.reference");
            AssignNewTarget(holder, "list.Array.data[0]");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            GuidReferenceIndex index = GuidReferenceIndex.Build();
            Assert.IsNotEmpty(index.Files);

            index.Save(CacheFile);
            AssertSame(index, GuidReferenceIndex.Load(CacheFile));

            byte[] bytes = File.ReadAllBytes(CacheFile);
            File.WriteAllBytes(CacheFile, bytes.Take(bytes.Length - 5).ToArray());
            Assert.IsNull(GuidReferenceIndex.Load(CacheFile), "Half a cache was loaded.");

            // The version's first character.
            bytes[1]++;
            File.WriteAllBytes(CacheFile, bytes);
            Assert.IsNull(GuidReferenceIndex.Load(CacheFile), "Another version's cache was loaded.");

            File.Delete(CacheFile);
            Assert.IsNull(GuidReferenceIndex.Load(CacheFile));
        }
    }
}
