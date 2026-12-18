using System.IO;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Tests
{
    public class GuidCreationTests : GuidTestFixture
    {
        public enum PrefabAction
        {
            RevertInstance,
            ApplyInstance,
            EditPrefabAsset,
            UnpackCompletely
        }

        [Test]
        public void Create_UsesSceneHash()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);

            GUID guid = CreateGuid(go);

            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            ulong fileId = GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(go));
            Assert.AreEqual(GuidHash.Compute(sceneGuid, fileId, 0), guid);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));
            Assert.IsTrue(scene.isDirty);
        }

        [Test]
        public void EveryEdit_DirtiesACleanScene()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            CreateGuid(CreateGameObject(scene, "Other"));
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            GUID guid = CreateGuid(go);
            Assert.IsTrue(scene.isDirty, "Create");

            GUID merged = AddMergedGuid(scene, go);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.IsTrue(GuidUtility.SetMainGuid(go, merged));
            Assert.IsTrue(scene.isDirty, "Make Main");

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.IsTrue(GuidUtility.RemoveGuid(go, guid));
            Assert.IsTrue(scene.isDirty, "Remove");
        }

        [Test]
        public void Create_Twice_ReturnsSameGuid()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);

            GUID first = CreateGuid(go);
            GUID second = CreateGuid(go);

            Assert.AreEqual(first, second);
            Assert.AreEqual(1, GuidRegistryUtility.TryGetRegistry(scene).Entries.Count);
        }

        [Test]
        public void Create_Transform_IsTheGameObject()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);

            GUID guid = CreateGuid(go.transform);

            Assert.AreEqual(go, GuidRegistryUtility.TryGetRegistry(scene).Entries[0].target);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));
        }

        [Test]
        public void Create_Component()
        {
            Scene scene = CreateScene();
            var collider = CreateGameObject(scene).AddComponent<BoxCollider>();

            GUID guid = CreateGuid(collider);

            Assert.AreEqual(GuidUtility.ComputeHash(collider, 0), guid);
            Assert.AreEqual(collider, GuidRegistryUtility.TryGetRegistry(scene).Entries[0].target);
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(collider.gameObject));
        }

        [Test]
        public void Create_Undo()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);

            CreateGuid(go);
            Undo.PerformUndo();

            CollectionAssert.IsEmpty(GuidUtility.GetGuids(go));
        }

        [Test]
        public void Create_WhenItHasOne_AddsNoUndoStep()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            CreateGuid(go);

            CreateGuid(go);
            Undo.PerformUndo();

            CollectionAssert.IsEmpty(GuidUtility.GetGuids(go), "The one undo should remove the GUID itself.");
        }

        [Test]
        public void Create_AfterRemove_ReturnsSameGuid()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);

            Assert.IsTrue(GuidUtility.RemoveGuid(go, first));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(go));

            Assert.AreEqual(first, CreateGuid(go));
        }

        [Test]
        public void Create_CollidingWithOrphan_UsesNextSalt()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GameObject doomed = CreateGameObject(scene);
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GuidRegistryUtility.AddEntry(registry, GuidUtility.ComputeHash(go, 0), doomed);
            Object.DestroyImmediate(doomed);

            Assert.AreEqual(GuidUtility.ComputeHash(go, 1), CreateGuid(go));
        }

        [Test]
        public void Main_IsTheFirstGuid()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);
            AddMergedGuid(scene, go);

            Assert.AreEqual(2, GuidUtility.GetGuids(go).Count);
            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(first, main);
        }

        [Test]
        public void RemovingMain_MakesTheLowestRemainingMain()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            GUID high = Parse("f0000000000000000000000000000001");
            GUID low = Parse("10000000000000000000000000000002");
            GuidRegistryUtility.AddEntry(registry, high, go);
            GuidRegistryUtility.AddEntry(registry, low, go);

            Assert.IsTrue(GuidUtility.RemoveGuid(go, first));

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(low, main);
            Assert.AreEqual(low, CreateGuid(go));
        }

        [Test]
        public void RemovingAnotherGuid_KeepsMain()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);
            GUID merged = AddMergedGuid(scene, go);

            Assert.IsTrue(GuidUtility.RemoveGuid(go, merged));

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(first, main);
        }

        [Test]
        public void MakeMain_MovesTheMark()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);
            GUID second = AddMergedGuid(scene, go);

            Assert.IsTrue(GuidUtility.SetMainGuid(go, second));

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(second, main);
            Assert.AreEqual(second, CreateGuid(go));
            CollectionAssert.AreEquivalent(new[] { first, second }, GuidUtility.GetGuids(go));
        }

        [Test]
        public void MakeMain_ClearsTheOthers()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GameObject other = CreateGameObject(scene, "Other");
            GUID first = CreateGuid(go);
            GUID second = AddMergedGuid(scene, go);
            GUID otherGuid = CreateGuid(other);
            GuidUtility.SetMainGuid(other, otherGuid);

            GuidUtility.SetMainGuid(go, first);
            GuidUtility.SetMainGuid(go, second);

            foreach (GuidRegistry.Entry entry in GuidRegistryUtility.TryGetRegistry(scene).Entries)
            {
                bool expected = entry.guid == second.ToString() || entry.guid == otherGuid.ToString();
                Assert.AreEqual(expected, entry.isMain, entry.label);
            }
        }

        [Test]
        public void MakeMain_Undo()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);
            GUID second = AddMergedGuid(scene, go);

            GuidUtility.SetMainGuid(go, second);
            Undo.PerformUndo();

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(first, main);
        }

        [Test]
        public void Main_TwoMarkedAfterMerge_LowestWins()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GUID high = Parse("f0000000000000000000000000000001");
            GUID low = Parse("10000000000000000000000000000002");
            GuidRegistryUtility.AddEntry(registry, high, go);
            GuidRegistryUtility.AddEntry(registry, low, go);

            // "Keep both blocks" after a merge where each side made a different GUID main.
            var serializedRegistry = new SerializedObject(registry);
            SerializedProperty entries = serializedRegistry.FindProperty(nameof(GuidRegistry.entries));
            for (int i = 0; i < entries.arraySize; i++)
            {
                entries.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(GuidRegistry.Entry.isMain)).boolValue = true;
            }

            serializedRegistry.ApplyModifiedProperties();

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(low, main);
        }

        [Test]
        public void MakeMain_RefusesAGuidTheObjectDoesNotHave()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GameObject other = CreateGameObject(scene, "Other");
            CreateGuid(go);

            Assert.IsFalse(GuidUtility.SetMainGuid(go, CreateGuid(other)));
        }

        [Test]
        public void RemoveAll_RemovesOnlyThatObjectsGuids_AsOneUndo()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GameObject other = CreateGameObject(scene, "Other");
            GUID first = CreateGuid(go);
            GUID second = AddMergedGuid(scene, go);
            GUID otherGuid = CreateGuid(other);

            Assert.AreEqual(2, GuidUtility.RemoveAllGuids(go));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(go));
            CollectionAssert.AreEqual(new[] { otherGuid }, GuidUtility.GetGuids(other));

            Undo.PerformUndo();
            CollectionAssert.AreEquivalent(new[] { first, second }, GuidUtility.GetGuids(go));
        }

        [Test]
        public void Remove_Undo()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID guid = CreateGuid(go);

            Undo.IncrementCurrentGroup();
            GuidUtility.RemoveGuid(go, guid);
            Undo.PerformUndo();

            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));
        }

        [Test]
        public void Remove_AnotherObjectsGuid_IsRefused()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GameObject other = CreateGameObject(scene, "Other");
            CreateGuid(go);
            GUID otherGuid = CreateGuid(other);

            Assert.IsFalse(GuidUtility.RemoveGuid(go, otherGuid));

            CollectionAssert.AreEqual(new[] { otherGuid }, GuidUtility.GetGuids(other));
        }

        [Test]
        public void Refuse_UntitledScene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject go = new GameObject("Untitled");

            AssertRefused(go, GuidUtility.UntitledSceneMessage, scene);
        }

        [Test]
        public void Refuse_Asset()
        {
            Scene scene = CreateScene();
            GameObject asset = CreatePrefabAsset(new GameObject("Asset"), "Asset");

            AssertRefused(asset, GuidUtility.AssetMessage, scene);
        }

        [Test]
        public void Refuse_PrefabStage()
        {
            Scene scene = CreateScene();
            CreatePrefabAsset(new GameObject("Staged"), "Staged");

            PrefabStage stage = PrefabStageUtility.OpenPrefab(PrefabPath("Staged"));
            try
            {
                AssertRefused(stage.prefabContentsRoot, GuidUtility.PrefabStageMessage, stage.scene);
            }
            finally
            {
                StageUtility.GoToMainStage();
            }

            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(scene));
        }

        [Test]
        public void Refuse_DontSave()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            go.hideFlags = HideFlags.DontSave;

            AssertRefused(go, GuidUtility.DontSaveMessage, scene);
        }

        [Test]
        public void Refuse_Registry()
        {
            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);

            Assert.IsFalse(GuidUtility.TryCreateGuid(registry, out _, out string reason));
            Assert.AreEqual(GuidUtility.RegistryMessage, reason);
            Assert.IsFalse(GuidUtility.TryCreateGuid(registry.gameObject, out _, out reason));
            Assert.AreEqual(GuidUtility.RegistryMessage, reason);
            Assert.AreEqual(0, registry.Entries.Count);
        }

        [Test]
        public void Refuse_Unsupported()
        {
            Scene scene = CreateScene();
            var notInScene = ScriptableObject.CreateInstance<ScriptableObject>();
            try
            {
                AssertRefused(notInScene, GuidUtility.UnsupportedMessage, scene);
                AssertRefused(null, GuidUtility.UnsupportedMessage, scene);
            }
            finally
            {
                Object.DestroyImmediate(notInScene);
            }
        }

        [Test]
        public void ContextMenu_LeavesOutTransformAndRegistry()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            var collider = go.AddComponent<BoxCollider>();

            Assert.IsTrue(GuidContextMenu.IsMenuTarget(collider));
            Assert.IsFalse(GuidContextMenu.IsMenuTarget(go.transform));
            Assert.IsFalse(GuidContextMenu.IsMenuTarget(GuidRegistryUtility.GetOrCreateRegistry(scene)));
        }

        [Test]
        public void Guids_SurvivePrefabAction([Values] PrefabAction action)
        {
            Scene scene = CreateScene();
            var crateRoot = new GameObject("Crate");
            var lid = new GameObject("Lid");
            lid.transform.SetParent(crateRoot.transform);
            lid.AddComponent<BoxCollider>();
            GameObject asset = CreatePrefabAsset(crateRoot, "Crate");
            GameObject crate = InstantiatePrefab(asset, scene);
            Transform instanceLid = crate.transform.GetChild(0);

            GUID crateGuid = CreateGuid(crate);
            GUID lidGuid = CreateGuid(instanceLid.gameObject);
            GUID colliderGuid = CreateGuid(instanceLid.GetComponent<BoxCollider>());
            scene = SaveAndReopen(scene);
            crate = FindRoot(scene, "Crate");
            instanceLid = crate.transform.GetChild(0);

            switch (action)
            {
                case PrefabAction.RevertInstance:
                    instanceLid.localPosition = Vector3.one;
                    RevertInstance(crate);
                    break;
                case PrefabAction.ApplyInstance:
                    instanceLid.localPosition = Vector3.one;
                    ApplyInstance(crate);
                    break;
                case PrefabAction.EditPrefabAsset:
                    GameObject contents = PrefabUtility.LoadPrefabContents(PrefabPath("Crate"));
                    contents.transform.GetChild(0).gameObject.AddComponent<SphereCollider>();
                    PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath("Crate"));
                    PrefabUtility.UnloadPrefabContents(contents);
                    break;
                case PrefabAction.UnpackCompletely:
                    Unpack(crate, PrefabUnpackMode.Completely);
                    break;
            }

            scene = SaveAndReopen(scene);
            crate = FindRoot(scene, "Crate");
            instanceLid = crate.transform.GetChild(0);

            CollectionAssert.AreEqual(new[] { crateGuid }, GuidUtility.GetGuids(crate));
            CollectionAssert.AreEqual(new[] { lidGuid }, GuidUtility.GetGuids(instanceLid.gameObject));
            CollectionAssert.AreEqual(new[] { colliderGuid }, GuidUtility.GetGuids(instanceLid.GetComponent<BoxCollider>()));

            // The normalised fileID is the same before and after an unpack, so the hash still matches.
            Assert.AreEqual(GuidUtility.ComputeHash(instanceLid.gameObject, 0), lidGuid);
        }

        [Test]
        public void Entries_AreByteIdenticalWhenCreatedAgain()
        {
            Scene scene = CreateScene("Shared");
            string path = scene.path;
            GameObject a = CreateGameObject(scene, "A");
            var b = CreateGameObject(scene, "B").AddComponent<BoxCollider>();
            var parent = CreateGameObject(scene, "Parent");
            new GameObject("C").transform.SetParent(parent.transform);
            EditorSceneManager.SaveScene(scene);
            string backup = Path.Combine(Path.GetTempPath(), "GuidByteIdentical.unity");
            File.Copy(path, backup, true);

            CreateGuid(a);
            CreateGuid(b);
            CreateGuid(parent.transform.GetChild(0).gameObject);
            EditorSceneManager.SaveScene(scene);
            string first = ReadEntries(path);

            // A second person creates the same GUIDs, in another order, in the same scene file.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            File.Copy(backup, path, true);
            File.Delete(backup);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            CreateGuid(FindRoot(scene, "Parent").transform.GetChild(0).gameObject);
            CreateGuid(FindRoot(scene, "B").GetComponent<BoxCollider>());
            CreateGuid(FindRoot(scene, "A"));
            EditorSceneManager.SaveScene(scene);

            StringAssert.Contains("- guid:", first);
            Assert.AreEqual(first, ReadEntries(path));
        }

        [Test]
        public void PrefabFile_HasNoGuidData_AfterApply()
        {
            Scene scene = CreateScene();
            var crateRoot = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crateRoot.transform);
            GameObject crate = InstantiatePrefab(CreatePrefabAsset(crateRoot, "Crate"), scene);
            GUID rootGuid = CreateGuid(crate);
            GUID lidGuid = CreateGuid(crate.transform.GetChild(0).gameObject);

            crate.transform.GetChild(0).localPosition = Vector3.one;
            ApplyInstance(crate);

            AssertNoGuidData(PrefabPath("Crate"), rootGuid, lidGuid);
        }

        [Test]
        public void PrefabFile_HasNoGuidData_AfterCreatePrefab()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Dragged");
            GUID guid = CreateGuid(go);

            CreatePrefabByDragging(go, "Dragged");

            AssertNoGuidData(PrefabPath("Dragged"), guid);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));
        }

        /// <summary>
        ///     A second GUID for the object, as a version control merge leaves one: an entry the hash didn't make. It
        ///     sorts below any hash, so the tests also show that "lowest" doesn't beat the main mark.
        /// </summary>
        private static GUID AddMergedGuid(Scene scene, Object target)
        {
            GUID merged = Parse(MergedGuidText);
            GuidRegistryUtility.AddEntry(GuidRegistryUtility.GetOrCreateRegistry(scene), merged, target);
            return merged;
        }

        private static void AssertRefused(Object target, string message, Scene scene)
        {
            Assert.IsFalse(GuidUtility.TryCreateGuid(target, out _, out string reason));
            Assert.AreEqual(message, reason);
            Assert.IsNull(GuidRegistryUtility.TryGetRegistry(scene), "A refused GUID must write nothing.");
        }

        private static void AssertNoGuidData(string prefabPath, params GUID[] guids)
        {
            string text = File.ReadAllText(prefabPath);
            foreach (GUID guid in guids)
            {
                StringAssert.DoesNotContain(guid.ToString(), text);
            }

            StringAssert.DoesNotContain("entries:", text);
        }

        /// <summary>The registry's entries as Unity wrote them, from "entries:" to the next object.</summary>
        private static string ReadEntries(string scenePath)
        {
            string text = File.ReadAllText(scenePath);
            int start = text.IndexOf("  entries:", System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(start, 0, "The scene has no registry entries.");
            int end = text.IndexOf("\n--- ", start, System.StringComparison.Ordinal);
            return end < 0 ? text.Substring(start) : text.Substring(start, end - start);
        }
    }
}
