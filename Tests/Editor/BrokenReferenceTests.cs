using System;
using System.Collections.Generic;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using Unity.ProjectAuditor.Editor;
using Unity.ProjectAuditor.Editor.Core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Tests which references are reported as broken in Project Auditor.</summary>
    public class BrokenReferenceTests : GuidTestFixture
    {
        private const string HolderLabel = "Holder \u00b7 GuidReferenceHolder";

        private Scene _targets;
        private Scene _owner;
        private GameObject _cube;

        [SetUp]
        public void SetUpScenes()
        {
            _targets = CreateScene("Targets");
            _cube = CreateGameObject(_targets, "Cube");
            _owner = CreateScene("Owner", true);
        }

        [TearDown]
        public void LeavePrefabMode()
        {
            StageUtility.GoToMainStage();
        }

        /// <summary>
        ///     Returns the broken references of all test files as "file: target, holder, property", in alphabetical
        ///     order.
        /// </summary>
        private static string[] FindBrokenReferences()
        {
            var finder = new BrokenReferenceFinder();
            return AssetDatabase.FindAssets(string.Empty, new[] { TempFolder }).Select(AssetDatabase.GUIDToAssetPath).Distinct()
                .SelectMany(path => finder.FindInFile(path)
                    .Select(broken => $"{System.IO.Path.GetFileName(path)}: {broken.TargetName}, {broken.HolderName}, {broken.PropertyPath}"))
                .OrderBy(text => text, StringComparer.Ordinal).ToArray();
        }

        private static GuidReferenceHolder CreateHolder(Scene scene, string name = "Holder")
        {
            return CreateGameObject(scene, name).AddComponent<GuidReferenceHolder>();
        }

        [Test]
        public void DeletedObjectsAndComponents_AreReported_ForEveryKindOfReference()
        {
            GameObject kept = CreateGameObject(_targets, "Kept");
            var collider = kept.AddComponent<BoxCollider>();
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));

            GuidReferenceHolder holder = CreateHolder(_owner);
            holder.array = new[] { new GuidReference() };
            holder.list = new List<GuidReference<BoxCollider>> { new GuidReference<BoxCollider>() };
            AssignReference(holder, "gameObjectRef", _cube);
            AssignReference(holder, "array.Array.data[0]", kept);
            AssignReference(holder, "list.Array.data[0]", collider);
            GameObject prefab = CreatePrefabAsset(new GameObject("Crate", typeof(GuidReferenceHolder)), "Crate");
            AssignReference(prefab.GetComponent<GuidReferenceHolder>(), "gameObjectRef", kept);
            var instance = InstantiatePrefab(prefab, _owner).GetComponent<GuidReferenceHolder>();
            instance.array = new[] { new GuidReference() };
            AssignReference(instance, "gameObjectRef", _cube);
            AssignReference(instance, "array.Array.data[0]", _cube);
            AssignReference(CreateHolder(_targets), "gameObjectRef", _cube);
            SaveReferenceAsset("Asset", _cube);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            CollectionAssert.IsEmpty(FindBrokenReferences());

            Undo.DestroyObjectImmediate(_cube);
            Undo.DestroyObjectImmediate(collider);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            CollectionAssert.AreEqual(new[]
            {
                "Asset.asset: Cube, Asset, reference",
                "Owner.unity: Cube, Crate \u00b7 GuidReferenceHolder, array.Array.data[0]",
                "Owner.unity: Cube, Crate \u00b7 GuidReferenceHolder, gameObjectRef",
                $"Owner.unity: Cube, {HolderLabel}, gameObjectRef",
                $"Owner.unity: Kept (Box Collider), {HolderLabel}, list.Array.data[0]",
                $"Targets.unity: Cube, {HolderLabel}, gameObjectRef"
            }, FindBrokenReferences());
        }

        [Test]
        public void DeletedScene_BreaksItsReferences_ButNotThoseToAnObjectThatMovedOut()
        {
            GameObject moved = CreateGameObject(_targets, "Moved");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            SaveReferenceAsset("ToCube", _cube);
            SaveReferenceAsset("ToMoved", moved);
            MoveToScene(moved, _owner);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            CollectionAssert.IsEmpty(FindBrokenReferences());

            string path = _targets.path;
            CloseScene(_targets);
            Assert.IsTrue(AssetDatabase.DeleteAsset(path));
            CollectionAssert.AreEqual(new[] { "ToCube.asset: Cube, ToCube, reference" }, FindBrokenReferences());

            // The entry stays in the scene without a target.
            Undo.DestroyObjectImmediate(moved);
            Assert.IsTrue(EditorSceneManager.SaveScene(_owner));
            CollectionAssert.AreEqual(new[] { "ToCube.asset: Cube, ToCube, reference", "ToMoved.asset: Moved, ToMoved, reference" },
                FindBrokenReferences());
        }

        [Test]
        public void PrefabInstances_ArentReported_AlsoIfTheyWereMadeAfterAssigning()
        {
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            GameObject lid = InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets).transform.GetChild(0).gameObject;
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReferenceAsset("ToLid", lid);
            SaveReferenceAsset("ToCube", _cube);
            CreatePrefabByDragging(_cube, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CollectionAssert.IsEmpty(FindBrokenReferences());
        }

        /// <summary>The new component gets the fileID of the removed one.</summary>
        [Test]
        public void ComponentReplacedByAnotherType_IsReported()
        {
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            var collider = Undo.AddComponent<BoxCollider>(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReferenceAsset("Asset", collider);
            ulong fileId = GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(collider));
            Undo.DestroyObjectImmediate(collider);
            var replacement = Undo.AddComponent<SphereCollider>(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            Assert.AreEqual(fileId, GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(replacement)));
            CollectionAssert.AreEqual(new[] { "Asset.asset: Cube (Box Collider), Asset, reference" }, FindBrokenReferences());
        }

        /// <summary>
        ///     The registry of a copied scene lists the GUIDs of the original until the copy is opened, and these must
        ///     not count.
        /// </summary>
        [Test]
        public void CopiedScene_DoesntHaveTheTargetsOfTheOriginal()
        {
            CreateGuid(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReferenceAsset("Asset", _cube);
            CopySceneFile(_targets.path, "Copy");
            CollectionAssert.IsEmpty(FindBrokenReferences());

            Undo.DestroyObjectImmediate(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CollectionAssert.AreEqual(new[] { "Asset.asset: Cube, Asset, reference" }, FindBrokenReferences());
        }

        /// <summary>After a merge, a scene can have two registries until it is opened.</summary>
        [Test]
        public void MovedObject_IsFoundInTheSecondRegistryOfItsScene()
        {
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            GUID guid = SaveReferenceAsset("Asset", _cube);
            CreateGuid(CreateGameObject(_owner, "Other"));
            AddUnrepairedRegistry(_owner, guid, CreateGameObject(_owner, "Moved"));
            Undo.DestroyObjectImmediate(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets) && EditorSceneManager.SaveScene(_owner));
            Assert.AreEqual(2, _owner.GetRootGameObjects().Count(root => root.TryGetComponent(out GuidRegistry _)));
            CollectionAssert.IsEmpty(FindBrokenReferences());
        }

        /// <summary>Unity can delete files while Project Auditor is still going through the project.</summary>
        [Test]
        public void ScenesDeletedDuringTheSearch_DontCauseErrors()
        {
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            AssignReference(CreateHolder(_owner), "gameObjectRef", _cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_owner));
            SaveReferenceAsset("Asset", _cube);
            string targetsPath = _targets.path;
            string ownerPath = _owner.path;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var finder = new BrokenReferenceFinder();
            Assert.IsTrue(AssetDatabase.DeleteAsset(targetsPath));
            Assert.IsTrue(AssetDatabase.DeleteAsset(ownerPath));
            CollectionAssert.IsEmpty(finder.FindInFile(ownerPath));
            Assert.AreEqual("Cube", finder.FindInFile(AssetPath("Asset")).Single().TargetName);
        }

        [Test]
        public void BrokenReferenceInAPrefab_IsOnlyReportedForThePrefab()
        {
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            GameObject prefab = CreatePrefabAsset(new GameObject("Crate", typeof(GuidReferenceHolder)), "Crate");
            AssignReference(prefab.GetComponent<GuidReferenceHolder>(), "gameObjectRef", _cube);
            AssetDatabase.SaveAssets();
            GameObject instance = InstantiatePrefab(prefab, _owner);
            AssignReference(instance.AddComponent<GuidReferenceHolder>(), "gameObjectRef", _cube);
            Undo.DestroyObjectImmediate(_cube);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            CollectionAssert.AreEqual(new[]
            {
                "Crate.prefab: Cube, Crate \u00b7 GuidReferenceHolder, gameObjectRef",
                "Owner.unity: Cube, Crate \u00b7 GuidReferenceHolder, gameObjectRef"
            }, FindBrokenReferences());
        }

        [Test]
        public void OpenScenes_CountAsLastSaved_AndStayAsTheyWere()
        {
            CreateGuid(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReferenceAsset("Asset", _cube);
            GameObject added = CreateGameObject(_targets, "Added");
            Undo.DestroyObjectImmediate(_cube);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(_targets);
            int version = GuidLookup.Version;

            CollectionAssert.IsEmpty(FindBrokenReferences(), "The deletion isn't saved yet.");
            Assert.IsTrue(_targets.isLoaded && _targets.isDirty && !_owner.isDirty && added);
            Assert.AreEqual(2, SceneManager.sceneCount);
            Assert.AreSame(registry, GuidRegistryUtility.FindRegistry(_targets));
            CollectionAssert.AreEqual(new[] { registry }, GuidLookup.Registries);
            Assert.AreEqual(version, GuidLookup.Version, "The search changed the lookup.");

            Undo.PerformUndo();
            Assert.IsTrue(FindRoot(_targets, "Cube"));
        }

        private static void SelectHolder(string path)
        {
            int holderId = new BrokenReferenceFinder().FindInFile(path).Single().HolderId;
            Selection.activeObject = null;
            BrokenReferenceFinder.SelectHolder(path, holderId);
        }

        [Test]
        public void SelectHolder_SelectsTheObjectInItsScene([Values] bool isSceneOpen, [Values] bool isInPrefabMode)
        {
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            CreateHolder(_owner, "Other");
            GameObject prefab = CreatePrefabAsset(CreateGameObject(_targets, "Crate"), "Crate");
            GuidReferenceHolder holder = CreateHolder(_owner);
            holder.transform.SetParent(CreateGameObject(_owner, "Parent").transform);
            AssignReference(holder, "gameObjectRef", _cube);
            Undo.DestroyObjectImmediate(_cube);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            string path = _owner.path;
            if (!isSceneOpen)
            {
                CloseScene(_owner);
            }

            if (isInPrefabMode)
            {
                PrefabStageUtility.OpenPrefab(AssetDatabase.GetAssetPath(prefab));
            }

            SelectHolder(path);

            Assert.AreEqual(2, SceneManager.sceneCount, "The other scene should stay open.");
            Assert.AreEqual("Holder", Selection.activeGameObject ? Selection.activeGameObject.name : null);
            Assert.AreEqual(SceneManager.GetSceneByPath(path), Selection.activeGameObject.scene);
            Assert.IsNull(PrefabStageUtility.GetCurrentPrefabStage(), "The object should be visible in the Hierarchy.");

            Object.DestroyImmediate(Selection.activeGameObject);
            SelectHolder(path);
            Assert.AreEqual(AssetDatabase.LoadAssetAtPath<SceneAsset>(path), Selection.activeObject, "The file should be selected if the object is gone.");
        }

        [Test]
        public void SelectHolder_SelectsTheObjectInItsPrefabOrAsset()
        {
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            var crate = new GameObject("Crate");
            new GameObject("Lid", typeof(GuidReferenceHolder)).transform.SetParent(crate.transform);
            GameObject prefab = CreatePrefabAsset(crate, "Crate");
            AssignReference(prefab.GetComponentInChildren<GuidReferenceHolder>(), "gameObjectRef", _cube);
            SaveReferenceAsset("Asset", _cube);
            Undo.DestroyObjectImmediate(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));

            SelectHolder(AssetPath("Asset"));
            Assert.AreEqual(AssetDatabase.LoadAssetAtPath<GuidReferenceAsset>(AssetPath("Asset")), Selection.activeObject);

            SelectHolder(AssetDatabase.GetAssetPath(prefab));
            GameObject root = PrefabStageUtility.GetCurrentPrefabStage().prefabContentsRoot;
            Assert.AreEqual(root.transform.GetChild(0).gameObject, Selection.activeObject);
        }

        /// <summary>Unity only runs an analysis if the Project Auditor Rules package is installed.</summary>
        [Test]
        public void ProjectAuditor_ShowsBrokenReferences_AndForgetsThemOnceTheyAreFixed()
        {
            Assume.That(PackageInfo.FindForPackageName("com.unity.project-auditor-rules"), Is.Not.Null);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            SaveReferenceAsset("Asset", _cube);
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(_cube);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));

            var auditor = new Unity.ProjectAuditor.Editor.ProjectAuditor();
            ReportItem[] FindIssues()
            {
                return auditor.Audit(new AnalysisParams { Categories = new SerializableEnum<IssueCategory>[] { IssueCategory.AssetIssue } })
                    .FindByDescriptorId(BrokenReferenceAnalyzer.IssueId).Where(issue => issue.RelativePath.StartsWith(TempFolder)).ToArray();
            }

            ReportItem found = FindIssues().Single();
            Assert.AreEqual(AssetPath("Asset"), found.RelativePath);
            Assert.AreEqual("'Cube' no longer exists, but 'Asset' still references it in 'reference'", found.Description);
            Assert.AreEqual(Severity.Major, found.Severity);

            Selection.activeObject = null;
            Assert.IsFalse(found.Id.GetDescriptor().Fixer(found, null), "The button should not mark the issue as fixed.");
            Assert.AreEqual(AssetDatabase.LoadAssetAtPath<GuidReferenceAsset>(AssetPath("Asset")), Selection.activeObject);

            Undo.PerformUndo();
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            Assert.IsTrue(AssetDatabase.LoadAssetAtPath<GuidReferenceAsset>(AssetPath("Asset")).reference.HasGuid, "The undo cleared the reference.");
            CollectionAssert.IsEmpty(FindIssues());
        }
    }
}
