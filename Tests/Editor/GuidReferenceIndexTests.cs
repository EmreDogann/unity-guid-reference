using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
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
    /// <summary>Tests what the index finds in files, and that it is updated after every change.</summary>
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

        private GUID AssignNewTarget(Object holder, string path)
        {
            return AssignReference(holder, path, CreateGameObject(_targets, path));
        }

        private static GUID[] GetGuidsReferencedByFile(string path)
        {
            return GuidReferenceIndex.Current.Files.TryGetValue(path, out FileGuids file)
                ? file.References.Select(target => target.Guid).ToArray()
                : new GUID[0];
        }

        private static GUID[] GetReferencedGuidsOfScene(Scene scene)
        {
            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            return GuidReferenceIndex.Current.References
                .Where(target => target.Scene == sceneGuid).Select(target => target.Guid).Distinct().ToArray();
        }

        private static void AssertEqualsAFullBuild(string message = null)
        {
            AssertSameContent(GuidReferenceIndex.BuildFromAllFiles(), GuidReferenceIndex.Current, message);
        }

        private static void AssertSameContent(GuidReferenceIndex expected, GuidReferenceIndex actual, string message = null)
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
            GUID[] registered = { CreateGuid(CreateGameObject(_targets, "A")), CreateGuid(CreateGameObject(_targets, "B")) };
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            CollectionAssert.AreEquivalent(guids, GetGuidsReferencedByFile(owner.path));
            CollectionAssert.AreEquivalent(registered, GuidReferenceIndex.Current.Files[_targets.path].Registered);
            CollectionAssert.AreEquivalent(guids, GetReferencedGuidsOfScene(_targets));
            CollectionAssert.IsEmpty(GetReferencedGuidsOfScene(owner));
            AssertEqualsAFullBuild();
        }

        /// <summary>
        ///     A prefab override only stores the values that differ from the prefab, so part of the target could be
        ///     missing from the scene file.
        /// </summary>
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

            CollectionAssert.AreEqual(new[] { inPrefab }, GetGuidsReferencedByFile(PrefabPath("Crate")));
            CollectionAssert.AreEquivalent(new[] { inOverride, inArray }, GetGuidsReferencedByFile(owner.path));
            foreach (CachedTarget target in GuidReferenceIndex.Current.Files[owner.path].References)
            {
                Assert.AreEqual(target.Guid, GuidHash.ComputeGuid(target.Scene, target.FileId, 0), "The override lost part of its target.");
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

                CollectionAssert.AreEqual(new[] { guid }, GetGuidsReferencedByFile(path), path);
            }

            AssertEqualsAFullBuild();
        }

        /// <summary>
        ///     Packages can contain scenes and assets with references as well, for example when a team keeps part of
        ///     its game in a package.
        /// </summary>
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

                CollectionAssert.AreEqual(new[] { guid }, GetGuidsReferencedByFile(path));
                AssertEqualsAFullBuild();
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }

            CollectionAssert.IsEmpty(GetGuidsReferencedByFile(path));
        }

        [Test]
        public void Index_FollowsEveryChange()
        {
            string folder = $"{TempFolder}/Folder";
            AssetDatabase.CreateFolder(TempFolder, "Folder");
            string path = $"{folder}/A.asset";
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, path);
            CollectionAssert.IsEmpty(GetGuidsReferencedByFile(path));

            GUID first = AssignNewTarget(asset, "reference");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(new[] { first }, GetGuidsReferencedByFile(path));

            GUID second = AssignNewTarget(asset, "reference");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(new[] { second }, GetGuidsReferencedByFile(path), "Changed");

            string copy = $"{folder}/B.asset";
            Assert.IsTrue(AssetDatabase.CopyAsset(path, copy));
            CollectionAssert.AreEqual(new[] { second }, GetGuidsReferencedByFile(copy), "Copied");

            // The file is changed outside of Unity, just like version control does.
            File.WriteAllText(copy, File.ReadAllText(copy).Replace(second.ToString(), first.ToString()));
            AssetDatabase.Refresh();
            CollectionAssert.AreEqual(new[] { first }, GetGuidsReferencedByFile(copy), "Changed outside Unity");
            CollectionAssert.AreEqual(new[] { second }, GetGuidsReferencedByFile(path));

            string movedFolder = $"{TempFolder}/Moved";
            Assert.IsEmpty(AssetDatabase.MoveAsset(folder, movedFolder));
            CollectionAssert.IsEmpty(GetGuidsReferencedByFile(path), "The old path is still listed after a move.");
            CollectionAssert.AreEqual(new[] { second }, GetGuidsReferencedByFile($"{movedFolder}/A.asset"), "Moved");
            AssertEqualsAFullBuild("Moved");

            AssignReference(AssetDatabase.LoadAssetAtPath<GuidReferenceAsset>($"{movedFolder}/A.asset"), "reference", null);
            AssetDatabase.SaveAssets();
            CollectionAssert.IsEmpty(GetGuidsReferencedByFile($"{movedFolder}/A.asset"), "Cleared");

            Assert.IsTrue(AssetDatabase.DeleteAsset(movedFolder));
            CollectionAssert.IsEmpty(GetGuidsReferencedByFile($"{movedFolder}/B.asset"), "Deleted with its folder");
            AssertEqualsAFullBuild("Deleted");
        }

        /// <summary>If there is no index, an import must not wait until all files of the project are read.</summary>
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

            CollectionAssert.AreEqual(new[] { guid }, GetGuidsReferencedByFile($"{TempFolder}/A.asset"));
            Assert.IsTrue(File.Exists(cache), "The first use builds the index and its cache.");
        }

        /// <summary>The files change after the scan has read them, but before the scan has finished.</summary>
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

            // The reference is assigned before the scan starts, because assigning waits for a scan. It is only saved
            // while the scan runs.
            GUID changed = AssignNewTarget(assets["Changed"], "reference");
            var added = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            GUID inAdded = AssignNewTarget(added, "reference");
            GuidReferenceIndex.StartBackgroundScan(2);
            GuidFileScan scan = GuidReferenceIndex.BackgroundScan;
            Assert.IsTrue(SpinWait.SpinUntil(() => scan.IsDone, 60000), "The scan doesn't end by itself.");

            AssetDatabase.CreateAsset(added, $"{TempFolder}/Added.asset");
            AssetDatabase.SaveAssets();
            Assert.IsEmpty(AssetDatabase.MoveAsset($"{TempFolder}/Moved.asset", $"{TempFolder}/New.asset"));
            Assert.IsTrue(AssetDatabase.DeleteAsset($"{TempFolder}/Deleted.asset"));
            Assert.IsTrue(AssetDatabase.DeleteAsset($"{TempFolder}/Replaced.asset"));
            Assert.IsTrue(AssetDatabase.CopyAsset($"{TempFolder}/Changed.asset", $"{TempFolder}/Replaced.asset"));
            Assert.AreSame(scan, GuidReferenceIndex.BackgroundScan, "A change ended the scan.");
            Assert.IsNull(GuidReferenceIndex.Existing);

            AssertEqualsAFullBuild();
            Assert.IsNull(GuidReferenceIndex.BackgroundScan);
            CollectionAssert.AreEqual(new[] { changed }, GetGuidsReferencedByFile($"{TempFolder}/Changed.asset"));
            CollectionAssert.AreEqual(new[] { changed }, GetGuidsReferencedByFile($"{TempFolder}/Replaced.asset"));
            CollectionAssert.AreEqual(new[] { inAdded }, GetGuidsReferencedByFile($"{TempFolder}/Added.asset"));
        }

        /// <summary>
        ///     One file gets new content but keeps its write time. If the scan doesn't notice the new content, the file
        ///     wasn't read again.
        /// </summary>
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
                scan.EnsureThreadCount(1);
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

                scan.QueueChangedFiles(new string[0], new[] { paths[2] });
                scan.QueueChangedFiles(paths, new string[0]);
                Assert.IsTrue(scan.WaitAndUpdateIndex());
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
            GuidReferenceIndex.StartBackgroundScan(1);
            for (double end = EditorApplication.timeSinceStartup + 60; GuidReferenceIndex.BackgroundScan != null && EditorApplication.timeSinceStartup < end;)
            {
                yield return null;
            }

            Assert.IsNull(GuidReferenceIndex.BackgroundScan);
            Assert.IsNotNull(GuidReferenceIndex.Existing);
            AssertSameContent(GuidReferenceIndex.Current, GuidReferenceIndex.LoadCache("Library/GuidReferenceIndex.bin"));
            AssertEqualsAFullBuild();
        }

        [Test]
        public void Targets_FollowAChange()
        {
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            CollectionAssert.IsEmpty(GetReferencedGuidsOfScene(_targets));

            GUID guid = AssignNewTarget(asset, "reference");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(new[] { guid }, GetReferencedGuidsOfScene(_targets));

            AssetDatabase.DeleteAsset($"{TempFolder}/A.asset");
            CollectionAssert.IsEmpty(GetReferencedGuidsOfScene(_targets));
        }

        [Test]
        public void Cache_GivesTheSameIndex_UnlessItsDamagedOrFromAnotherVersion()
        {
            Scene owner = CreateScene("Owner", true);
            NestedReferenceHolder holder = CreateHolder(owner);
            AssignNewTarget(holder, "nested.reference");
            AssignNewTarget(holder, "list.Array.data[0]");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            GuidReferenceIndex index = GuidReferenceIndex.BuildFromAllFiles();
            Assert.IsNotEmpty(index.Files);

            index.SaveCache(CacheFile);
            AssertSameContent(index, GuidReferenceIndex.LoadCache(CacheFile));

            byte[] bytes = File.ReadAllBytes(CacheFile);
            File.WriteAllBytes(CacheFile, bytes.Take(bytes.Length - 5).ToArray());
            Assert.IsNull(GuidReferenceIndex.LoadCache(CacheFile), "Half a cache was loaded.");

            // The first byte is the length of the version text, so this changes the first character of the version.
            bytes[1]++;
            File.WriteAllBytes(CacheFile, bytes);
            Assert.IsNull(GuidReferenceIndex.LoadCache(CacheFile), "Another version's cache was loaded.");

            File.Delete(CacheFile);
            Assert.IsNull(GuidReferenceIndex.LoadCache(CacheFile));
        }

        /// <summary>
        ///     Another program can have the cache file open while Unity imports files. The new targets have to be known
        ///     anyway, and the file is written later.
        /// </summary>
        [Test]
        public void ImportWhileTheCacheIsLocked_UpdatesTheTargets()
        {
            const string cache = "Library/GuidReferenceIndex.bin";
            GameObject cube = CreateGameObject(_targets, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            GUID guid = SaveReferenceAsset("Reference", cube);
            string text = File.ReadAllText(AssetPath("Reference"));
            AssetDatabase.DeleteAsset(AssetPath("Reference"));
            ReferencedObjects.ClearAll();
            Assert.IsNull(GuidManager.ResolveGuid(guid));

            LogAssert.Expect(LogType.Warning, new Regex("Couldn't write 'Library/GuidReferenceIndex.bin'"));
            using (new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                File.WriteAllText(AssetPath("Imported"), text);
                AssetDatabase.ImportAsset(AssetPath("Imported"));
            }

            Assert.AreSame(cube, GuidManager.ResolveGuid(guid));
            SaveReferenceAsset("Another", _targets.GetRootGameObjects()[0]);
            Assert.IsTrue(GuidReferenceIndex.LoadCache(cache).Files.ContainsKey(AssetPath("Imported")), "The next import didn't write the file.");
        }
    }
}
