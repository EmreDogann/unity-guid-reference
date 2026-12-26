using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build.Content;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Tests that a copied scene loses its GUIDs. A scene is a copy if its asset GUID differs from the one that its
    ///     registry stores.
    /// </summary>
    public class GuidSceneRepairTests : GuidTestFixture
    {
        private static string SceneGuidOf(Scene scene)
        {
            return AssetDatabase.AssetPathToGUID(scene.path);
        }

        /// <summary>
        ///     Creates and saves scene A with the GameObject "Cube" and its BoxCollider, which both have a GUID.
        /// </summary>
        private static Scene CreateOriginal(out GUID cubeGuid, out GUID colliderGuid)
        {
            Scene scene = CreateScene("A");
            GameObject cube = CreateGameObject(scene, "Cube");
            BoxCollider collider = cube.AddComponent<BoxCollider>();
            cubeGuid = CreateGuid(cube);
            colliderGuid = CreateGuid(collider);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            return scene;
        }

        [Test]
        public void CopiedFile_OnOpen_LosesEveryGuid_AndLeavesTheOriginalAlone()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            GUID merged = AddMergedGuid(original, FindRoot(original, "Cube"));
            AddOrphanEntry(GuidRegistryUtility.FindRegistry(original), ParseGuid("60000000000000000000000000000001"));
            Assert.IsTrue(EditorSceneManager.SaveScene(original));

            LogAssert.Expect(LogType.Log, new Regex(@"Cleared 4 reference target\(s\) from '.*B\.unity'"));
            Scene copy = OpenAdditive(CopySceneFile(original.path, "B"));

            GameObject cube = FindRoot(copy, "Cube");
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(cube));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(cube.GetComponent<BoxCollider>()));
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(copy);
            CollectionAssert.IsEmpty(registry.entries, "The copy kept orphans or merged GUIDs.");
            Assert.AreEqual(SceneGuidOf(copy), registry.sceneGuid);

            CollectionAssert.AreEquivalent(new[] { cubeGuid, merged }, GuidUtility.GetGuids(FindRoot(original, "Cube")));
            Assert.IsFalse(original.isDirty, "The original was changed.");
            LogAssert.NoUnexpectedReceived();

            GUID created = CreateGuid(cube);
            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(cube, 0), created, "A GUID created in the copy hashes from the copy.");
            Assert.AreNotEqual(cubeGuid, created);
        }

        /// <summary>
        ///     The test doesn't save the copy itself, because the Editor should do that on its next update.
        /// </summary>
        [UnityTest]
        public IEnumerator CopiedFile_OnOpen_IsSavedOnTheNextUpdate_AndStaysAsSaved()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string copyPath = CopySceneFile(original.path, "B");
            Scene copy = OpenAdditive(copyPath);
            StringAssert.Contains(cubeGuid.ToString(), File.ReadAllText(copyPath), "The save should wait for the next Editor update.");

            for (int frame = 0; frame < 10 && File.ReadAllText(copyPath).Contains(cubeGuid.ToString()); frame++)
            {
                yield return null;
            }

            StringAssert.DoesNotContain(cubeGuid.ToString(), File.ReadAllText(copyPath), "The copy wasn't saved within 10 Editor updates.");
            Assert.IsFalse(copy.isDirty);
            Assert.IsFalse(original.isDirty, "The original was saved too.");

            copy = SaveAndReopen(copy);
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(copy).entries);
            Assert.IsFalse(copy.isDirty, "The saved copy was repaired again.");
        }

        /// <summary>
        ///     Unity sends no sceneOpened event when it restores a scene setup, which also happens when the Editor
        ///     reopens its last scenes.
        /// </summary>
        [UnityTest]
        public IEnumerator CopiedFile_OpenedByRestoringASceneSetup_IsRepaired()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string copyPath = CopySceneFile(original.path, "B");

            EditorSceneManager.RestoreSceneManagerSetup(new[] { new SceneSetup { path = copyPath, isLoaded = true, isActive = true } });
            Scene copy = SceneManager.GetSceneByPath(copyPath);
            Assert.IsFalse(GuidManager.IsRegistered(cubeGuid), "The copy registered the original's GUIDs.");
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(copy).entries);
            yield return null;
            yield return null;

            StringAssert.DoesNotContain(cubeGuid.ToString(), File.ReadAllText(copyPath));
            Assert.IsFalse(copy.isDirty);
        }

        /// <summary>
        ///     A scene can have two registries after a merge, if both branches created the first GUID of the scene.
        /// </summary>
        [UnityTest]
        public IEnumerator SecondRegistry_IsFoldedIntoTheFirst()
        {
            Scene scene = CreateScene("A");
            GameObject inFirst = CreateGameObject(scene, "InFirst");
            GameObject inSecond = CreateGameObject(scene, "InSecond");
            GameObject neither = CreateGameObject(scene, "Neither");
            GUID firstGuid = CreateGuid(inFirst);
            GUID secondGuid = ParseGuid(MergedGuidText);
            AddUnrepairedRegistry(scene, secondGuid, inSecond);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreEqual(2, CountRegistries(scene));

            scene = SaveAndReopen(scene);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            CollectionAssert.AreEquivalent(new[] { firstGuid.ToString(), secondGuid.ToString() }, registry.entries.Select(e => e.guid));
            Assert.AreEqual(FindRoot(scene, "InFirst"), GuidManager.ResolveGuid(firstGuid));
            Assert.AreEqual(FindRoot(scene, "InSecond"), GuidManager.ResolveGuid(secondGuid));
            yield return null;
            yield return null;

            Assert.AreEqual(1, CountRegistries(scene), "The second registry is still there.");
            Assert.IsFalse(scene.isDirty, "Folding the registries dirtied the scene.");
            Assert.AreEqual(FindRoot(scene, "InSecond"), GuidManager.ResolveGuid(secondGuid), "The GUID went with its registry.");

            CreateGuid(FindRoot(scene, "Neither"));
            Assert.AreEqual(1, CountRegistries(scene), "Create GUID added a registry.");
            scene = SaveAndReopen(scene);
            Assert.AreEqual(1, CountRegistries(scene), "The saved file has another registry.");
            Assert.AreEqual(3, GuidRegistryUtility.FindRegistry(scene).entries.Count);
        }

        private static int CountRegistries(Scene scene)
        {
            return scene.GetRootGameObjects().Count(root => root.TryGetComponent(out GuidRegistry _));
        }

        [Test]
        public void SaveAs_ClearsTheNewFilesGuids()
        {
            Scene scene = CreateOriginal(out GUID cubeGuid, out _);
            string originalPath = scene.path;

            string copyPath = SaveSceneAs(scene, "B");

            CollectionAssert.IsEmpty(GuidUtility.GetGuids(FindRoot(scene, "Cube")));
            Assert.IsFalse(scene.isDirty, "Save As should write the repair itself.");
            StringAssert.DoesNotContain(cubeGuid.ToString(), File.ReadAllText(copyPath));

            Scene original = OpenAdditive(originalPath);
            CollectionAssert.AreEqual(new[] { cubeGuid }, GuidUtility.GetGuids(FindRoot(original, "Cube")));
        }

        [Test]
        public void CopiedFile_WithTheOriginalDeleted_LosesEveryGuid()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string originalPath = original.path;
            string copyPath = CopySceneFile(originalPath, "B");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(AssetDatabase.DeleteAsset(originalPath));

            Scene copy = EditorSceneManager.OpenScene(copyPath, OpenSceneMode.Single);

            Assert.IsFalse(GuidManager.IsRegistered(cubeGuid));
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(copy).entries);
            Assert.AreEqual(SceneGuidOf(copy), GuidRegistryUtility.FindRegistry(copy).sceneGuid);
        }

        [Test]
        public void SceneProcessor_InABuild_ClearsACopy()
        {
            Scene scene = CreateOriginal(out _, out _);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            registry.sceneGuid = "70000000000000000000000000000001";

            LogAssert.Expect(LogType.Log, new Regex(@"Cleared 2 reference target\(s\) from '.*A\.unity'"));
            new GuidSceneRepair.SceneProcessor().OnProcessScene(scene, default);

            CollectionAssert.IsEmpty(registry.entries);
        }

        [Test]
        [Explicit]
        [Category("PlayerBuild")]
        [Timeout(1800000)]
        public void PlayerBuild_OfAnUnopenedCopy_HasNoGuids_AndLeavesTheFile()
        {
            Scene original = CreateOriginal(out GUID cubeGuid, out _);
            string copyPath = CopySceneFile(original.path, "B");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            const string buildFolder = "Temp/GuidSceneCopyPlayerBuild";

            BuildRegistryRecorder.Recorded = new List<string>();
            BuildReport report;
            try
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { copyPath },
                    locationPathName = $"{buildFolder}/Player.exe",
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone
                });
            }
            finally
            {
                if (Directory.Exists(buildFolder))
                {
                    Directory.Delete(buildFolder, true);
                }
            }

            List<string> built = BuildRegistryRecorder.Recorded;
            BuildRegistryRecorder.Recorded = null;
            Assert.AreEqual(BuildResult.Succeeded, report.summary.result);
            StringAssert.Contains(cubeGuid.ToString(), File.ReadAllText(copyPath), "The build must not change the file.");

            CollectionAssert.AreEqual(new[] { "B: " }, built, "The build kept the original's GUIDs.");
        }

        /// <summary>
        ///     Records each scene in a player build with the GUIDs in its registry, after copied scenes were cleared.
        /// </summary>
        private sealed class BuildRegistryRecorder : AssetPostprocessor
        {
            [NoAutoStaticsCleanup]
            internal static List<string> Recorded;

            public override int GetPostprocessOrder()
            {
                return 1;
            }

            private void OnProcessScene(Scene scene, SceneImportContext sceneContext)
            {
                GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
                if (Recorded != null && sceneContext.loadingReason == ProcessSceneMode.PlayerBuild && registry)
                {
                    Recorded.Add($"{scene.name}: {string.Join(", ", registry.entries.Select(entry => entry.guid))}");
                }
            }
        }

        /// <summary>
        ///     Saves a scene with a reference between two of its objects, and returns the path of a copy that wasn't
        ///     opened yet. No test scene is open afterwards.
        /// </summary>
        private static string CreateUnopenedCopy()
        {
            Scene original = CreateScene("Original");
            var holder = CreateGameObject(original, "Holder").AddComponent<GuidReferenceHolder>();
            GameObject cube = CreateGameObject(original, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveScene(original));
            AssignReference(holder, "gameObjectRef", cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(original));
            string copy = CopySceneFile(original.path, "Copy");
            CreateScene("Main");
            return copy;
        }

        private static GuidReference FindHolderReference(Scene scene)
        {
            return FindRoot(scene, "Holder").GetComponent<GuidReferenceHolder>().gameObjectRef;
        }

        [Test]
        public void CopiedFile_SavedAndClosedAtOnce_LosesItsReferences()
        {
            string path = CreateUnopenedCopy();
            Scene copy = OpenAdditive(path);
            Assert.IsTrue(EditorSceneManager.SaveScene(copy));
            CloseScene(copy);

            Assert.IsFalse(FindHolderReference(OpenAdditive(path)).HasGuid);
        }

        [Test]
        public void CopiedFile_WhoseRegistryIsRemovedFirst_LosesItsReferences()
        {
            string path = CreateUnopenedCopy();
            GuidRegistryRemover.RemoveAll(new List<string> { path });

            Scene copy = OpenAdditive(path);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(copy));
            Assert.IsFalse(FindHolderReference(copy).HasGuid);
        }

        [UnityTest]
        public IEnumerator CopyOfASceneThatAReferenceWasMovedInto_LosesTheReference([Values] bool withUndo)
        {
            Scene scene = CreateScene("Scene");
            GameObject cube = CreateGameObject(scene, "Cube");
            Scene other = CreateScene("Other", true);
            var holder = CreateGameObject(other, "Holder").AddComponent<GuidReferenceHolder>();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            GUID guid = AssignReference(holder, "gameObjectRef", cube);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene));
            if (withUndo)
            {
                MoveToScene(holder.gameObject, scene);
                yield return null;
            }
            else
            {
                SceneManager.MoveGameObjectToScene(holder.gameObject, scene);
            }

            EditorSceneManager.MarkAllScenesDirty();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            Assert.AreEqual(cube, GetEntry(scene, guid).target);
            Assert.IsFalse(scene.isDirty, "The new entry wasn't saved.");
            Scene copy = OpenAdditive(CopySceneFile(scene.path, "Copy"));
            Assert.IsFalse(FindHolderReference(copy).HasGuid);
            Assert.AreEqual(guid, FindHolderReference(scene).Guid);
        }

        /// <summary>
        ///     The registry is created while the scene isn't saved, so it can only store the scene's asset GUID after the
        ///     first save.
        /// </summary>
        [UnityTest]
        public IEnumerator CopyOfANewScene_ThatGotARegistryBeforeItsFirstSave_LosesEveryGuid()
        {
            Scene source = CreateScene("Source");
            GameObject cube = CreateGameObject(source, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveScene(source));
            GUID guid = SaveReferenceAsset("Reference", cube);
            Assert.AreSame(cube, GuidManager.ResolveGuid(guid));
            Scene created = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            MoveToScene(cube, created);
            yield return null;
            Assert.IsNotNull(GuidRegistryUtility.FindRegistry(created));

            Assert.IsTrue(EditorSceneManager.SaveScene(created, ScenePath("Created")));

            Assert.IsFalse(created.isDirty);
            Assert.AreEqual(cube, GetEntry(created, guid).target);
            Scene copy = OpenAdditive(CopySceneFile(created.path, "Copy"));
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(copy).entries);
        }

        [Test]
        public void UndoAfterSaveAs_DoesntBringTheOriginalsReferencesBack()
        {
            Scene scene = CreateScene("Original");
            var holder = CreateGameObject(scene, "Holder").AddComponent<GuidReferenceHolder>();
            GameObject first = CreateGameObject(scene, "First");
            GameObject second = CreateGameObject(scene, "Second");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Undo.ClearAll();
            AssignReference(holder, "gameObjectRef", first);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(first.transform, "Move First");
            first.transform.position = Vector3.one;
            Undo.IncrementCurrentGroup();
            AssignReference(holder, "gameObjectRef", second);
            Undo.IncrementCurrentGroup();

            SaveSceneAs(scene, "SavedAs");
            for (int i = 0; i < 3; i++)
            {
                Undo.PerformUndo();
                Assert.IsFalse(holder.gameObjectRef.HasGuid, $"undo {i + 1}");
                CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(scene).entries);
            }

            Assert.AreEqual(Vector3.zero, first.transform.position, "The undo step of another change is gone.");
        }

        public enum MergeDestination { WithoutRegistry, WithRegistry, NeverSaved }

        /// <summary>
        ///     Unity reports no change when scenes are merged, and the registry of the merged scene is moved as well.
        /// </summary>
        [Test]
        public void MergedScene_KeepsItsReferences([Values] MergeDestination kind)
        {
            Scene source = CreateScene("Source");
            var holder = CreateGameObject(source, "Holder").AddComponent<GuidReferenceHolder>();
            GameObject local = CreateGameObject(source, "Local");
            GameObject external = CreateGameObject(source, "External");
            Assert.IsTrue(EditorSceneManager.SaveScene(source));
            GUID localGuid = AssignReference(holder, "gameObjectRef", local);
            GUID externalGuid = SaveReferenceAsset("Reference", external);
            Assert.AreSame(external, GuidManager.ResolveGuid(externalGuid));
            Assert.IsTrue(EditorSceneManager.SaveScene(source));

            Scene destination = kind == MergeDestination.NeverSaved
                ? EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive)
                : CreateScene("Destination", true);
            GUID ownGuid = default;
            if (kind == MergeDestination.WithRegistry)
            {
                GameObject own = CreateGameObject(destination, "Own");
                Assert.IsTrue(EditorSceneManager.SaveScene(destination));
                ownGuid = CreateGuid(own);
            }

            EditorSceneManager.MergeScenes(source, destination);
            Assert.IsTrue(EditorSceneManager.SaveScene(destination, ScenePath("Destination")));
            Scene reopened = SaveAndReopen(destination);

            GuidRegistry registry = reopened.GetRootGameObjects().Select(root => root.GetComponent<GuidRegistry>()).Single(found => found);
            Assert.AreEqual(AssetDatabase.AssetPathToGUID(reopened.path), registry.sceneGuid);
            Assert.AreEqual(localGuid, FindHolderReference(reopened).Guid);
            Assert.AreSame(FindRoot(reopened, "Local"), FindHolderReference(reopened).GameObject);
            Assert.AreSame(FindRoot(reopened, "External"), GuidManager.ResolveGuid(externalGuid));
            if (kind == MergeDestination.WithRegistry)
            {
                Assert.AreSame(FindRoot(reopened, "Own"), GuidManager.ResolveGuid(ownGuid));
            }
        }

        /// <summary>
        ///     The moved object has the same fileID as the target, because its scene is a copy. Unity then gives the target
        ///     another fileID while it saves the scene, so the reference needs an entry in the saved file.
        /// </summary>
        [Test]
        public void TargetWhoseFileIdChangesWhileSaving_KeepsItsReference([Values] bool saveTogether)
        {
            Scene scene = CreateScene("Scene");
            GameObject cube = CreateGameObject(scene, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Scene other = OpenAdditive(CopySceneFile(scene.path, "Other"));
            GameObject moved = FindRoot(other, "Cube");
            moved.name = "Moved";
            GUID guid = SaveReferenceAsset("Reference", cube);
            Assert.AreSame(cube, GuidManager.ResolveGuid(guid));

            SceneManager.MoveGameObjectToScene(moved, scene);
            EditorSceneManager.MarkAllScenesDirty();
            Assert.IsTrue(saveTogether ? EditorSceneManager.SaveOpenScenes() : EditorSceneManager.SaveScene(scene));

            Assert.IsFalse(scene.isDirty);
            string path = scene.path;
            CreateScene("Empty");
            scene = OpenAdditive(path);
            Assert.AreSame(FindRoot(scene, "Cube"), GuidManager.ResolveGuid(guid));
            Assert.AreNotEqual(guid, SaveReferenceAsset("Second", FindRoot(scene, "Moved")));
        }
    }
}
