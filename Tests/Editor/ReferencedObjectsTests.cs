using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// <summary>Targets that only references know, because their scene has no registry.</summary>
    public class ReferencedObjectsTests : GuidTestFixture
    {
        private Scene _owner;
        private Scene _targets;
        private GuidReferenceHolder _holder;
        private GameObject _cube;

        [SetUp]
        public void SetUpScenes()
        {
            _owner = CreateScene("Owner");
            _holder = CreateGameObject(_owner, "Holder").AddComponent<GuidReferenceHolder>();
            _targets = CreateScene("Targets", true);
            _cube = CreateGameObject(_targets, "Cube");
            _cube.AddComponent<BoxCollider>();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
        }

        private GUID AssignAndSave(string path, Object target)
        {
            GUID guid = AssignReference(_holder, path, target);
            Assert.IsTrue(EditorSceneManager.SaveScene(_owner));
            return guid;
        }

        private void ReopenScenes()
        {
            string ownerPath = _owner.path;
            _targets = SaveAndReopen(_targets);
            _owner = SceneManager.GetSceneByPath(ownerPath);
            _holder = FindRoot(_owner, "Holder").GetComponent<GuidReferenceHolder>();
            _cube = FindRoot(_targets, "Cube");
        }

        [Test]
        public void AssignedReference_Resolves_WithoutASearch()
        {
            int searches = ReferencedObjects.SceneSearchCount;
            GUID guid = AssignReference(_holder, "gameObjectRef", _cube);

            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.IsTrue(GuidManager.TryGetGuid(_cube, out GUID found));
            Assert.AreEqual(guid, found);
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
        }

        /// <summary>
        ///     The first reference has no stored target, so it can only resolve once another reference names the GUID.
        /// </summary>
        [Test]
        public void UnresolvedReference_Resolves_OnceItsObjectIsAssignedElsewhere()
        {
            _holder.array = new[] { new GuidReference(GuidUtility.ComputeDeterministicGuid(_cube, 0)) };
            Assert.IsNull(_holder.array[0].GameObject);

            AssignReference(_holder, "gameObjectRef", _cube);
            Assert.AreSame(_cube, _holder.array[0].GameObject);
        }

        [Test]
        public void SavedReferences_Resolve_AfterReopening()
        {
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            _holder.array = new[] { new GuidReference() };
            GUID cubeGuid = AssignReference(_holder, "gameObjectRef", _cube);
            GUID colliderGuid = AssignReference(_holder, "colliderRef", _cube.GetComponent<BoxCollider>());
            GUID lidGuid = AssignAndSave("array.Array.data[0]", FindRoot(_targets, "Crate").transform.GetChild(0).gameObject);
            ReopenScenes();

            GameObject lid = FindRoot(_targets, "Crate").transform.GetChild(0).gameObject;
            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreSame(_cube.GetComponent<BoxCollider>(), _holder.colliderRef.Component);
            Assert.AreSame(lid, _holder.array[0].GameObject);

            Assert.AreSame(_cube, GuidManager.ResolveGuid(cubeGuid));
            Assert.AreSame(_cube.transform, GuidManager.ResolveGuid<Transform>(cubeGuid));
            Assert.IsTrue(GuidManager.TryGetGuid(_cube.GetComponent<BoxCollider>(), out GUID guid));
            Assert.AreEqual(colliderGuid, guid);
            CollectionAssert.AreEqual(new[] { lidGuid }, GuidLookup.GetGuids(lid));

            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets), "Resolving adds a registry.");
            Assert.IsFalse(_targets.isDirty, "Resolving changes the scene.");
        }

        [Test]
        public void FirstLookupByObject_FindsItsGuid_WithoutASceneSearch()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            ReopenScenes();
            int searches = ReferencedObjects.SceneSearchCount;

            Assert.IsTrue(GuidManager.TryGetGuid(_cube, out GUID found));
            Assert.AreEqual(guid, found);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
        }

        /// <summary>
        ///     A scan with 0 threads doesn't read anything until something waits for it, so it is still running if
        ///     nothing has waited.
        /// </summary>
        [Test]
        public void ReadingAReference_DoesntWaitForTheScan()
        {
            _holder.array = new[] { new GuidReference() };
            GUID colliderGuid = AssignReference(_holder, "colliderRef", _cube.GetComponent<BoxCollider>());
            GUID cubeGuid = AssignReference(_holder, "array.Array.data[0]", _cube);
            AssignAndSave("gameObjectRef", _cube);
            GuidReferenceIndex.StartBackgroundScan(0);
            ReopenScenes();
            ReferencedObjects.ClearAll();

            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreSame(_cube, _holder.array[0].GameObject);
            Assert.AreSame(_cube.GetComponent<BoxCollider>(), _holder.colliderRef.Component);
            Assert.IsNotNull(GuidReferenceIndex.BackgroundScan, "Reading a stored target waited.");

            // These lookups need the index, so they must not use the tables that were built without it.
            Assert.IsTrue(GuidManager.TryGetGuid(_cube, out GUID guid));
            Assert.AreEqual(cubeGuid, guid);
            Assert.IsNull(GuidReferenceIndex.BackgroundScan);
            Assert.AreSame(_cube.GetComponent<BoxCollider>(), GuidManager.ResolveGuid(colliderGuid));
        }

        /// <summary>
        ///     The reference has another GUID than the one that is computed for the object, so this GUID can only be
        ///     found in the file.
        /// </summary>
        [Test]
        public void LookupsThatNeedTheIndex_WaitForTheScan()
        {
            GUID merged = ParseGuid(MergedGuidText);
            string path = $"{TempFolder}/A.asset";
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, path);
            using (var serializedObject = new SerializedObject(asset))
            {
                serializedObject.FindProperty("reference." + GuidReferenceBase.GuidField).stringValue = MergedGuidText;
                serializedObject.FindProperty("reference." + GuidReferenceBase.CachedTargetField).stringValue = CachedTarget.FormatReferenceLine(merged, _cube);
                serializedObject.ApplyModifiedProperties();
            }

            AssetDatabase.SaveAssets();

            GuidReferenceIndex.StartBackgroundScan(0);
            ReferencedObjects.ClearAll();
            Assert.AreSame(_cube, GuidManager.ResolveGuid(merged));
            Assert.IsNull(GuidReferenceIndex.BackgroundScan);

            GuidReferenceIndex.StartBackgroundScan(0);
            ReferencedObjects.ClearAll();
            Assert.AreEqual(merged, AssignReference(_holder, "gameObjectRef", _cube), "The object got a second GUID.");
            Assert.IsNull(GuidReferenceIndex.BackgroundScan);
        }

        [Test]
        public void MissesThatNoOpenSceneCanSolve_SearchNoScene()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            ReferencedObjects.ClearAll();
            int searches = ReferencedObjects.SceneSearchCount;
            Assert.IsNull(GuidManager.ResolveGuid(ParseGuid(MergedGuidText)), "Nothing names this GUID.");
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);

            CloseScene(_targets);
            Assert.IsNull(_holder.gameObjectRef.GameObject);
            Assert.IsNull(GuidManager.ResolveGuid(guid));
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount, "The target's scene isn't open.");
        }

        [Test]
        public void ObjectsFoundBefore_NeedNoNewSearch_AfterASavedFileChanges()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            int searches = ReferencedObjects.SceneSearchCount;

            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            AssignReference(asset, "reference", _cube);
            AssetDatabase.SaveAssets();
            Assert.AreSame(_cube, asset.reference.GameObject);

            ReferencedObjects.ClearSavedTargets();
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
        }

        [Test]
        public void BrokenReferences_SearchNoScene_AfterAnUndo()
        {
            Scene other = CreateScene("Other", true);
            GameObject inOther = CreateGameObject(other, "InOther");
            Assert.IsTrue(EditorSceneManager.SaveScene(other));
            _holder.array = new[] { new GuidReference() };
            AssignReference(_holder, "array.Array.data[0]", inOther);
            AssignAndSave("gameObjectRef", _cube);

            Undo.DestroyObjectImmediate(_cube);
            Undo.DestroyObjectImmediate(inOther);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.IsFalse(_holder.array[0].GameObject);
            CreateGameObject(_owner, "Unrelated");
            int searches = ReferencedObjects.SceneSearchCount;
            Undo.PerformUndo();

            Assert.IsFalse(_holder.array[0].GameObject);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
        }

        public enum Return
        {
            UndoDeletion,
            RedoCreation,
            UndoMove,
            AddComponentAgain,
            AddComponentWithoutUndo,
            RestorePrefabFile
        }

        /// <summary>
        ///     The reference is read while its object is missing. When the object comes back, only the GameObjects that
        ///     Unity reports as changed may be checked, or the whole scene when it is saved.
        /// </summary>
        [UnityTest]
        public IEnumerator ObjectThatComesBack_Resolves_WithoutANewSearch([Values] Return way)
        {
            Scene other = CreateScene("Other", true);
            string prefab = PrefabPath("Crate");
            Object target = _cube;
            if (way == Return.RedoCreation)
            {
                target = CreateGameObject(_targets, "Created");
            }
            else if (way is Return.AddComponentAgain or Return.AddComponentWithoutUndo)
            {
                target = Undo.AddComponent<BoxCollider>(_cube);
            }
            else if (way == Return.RestorePrefabFile)
            {
                var crate = new GameObject("Crate");
                new GameObject("Lid").transform.SetParent(crate.transform);
                target = InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets).transform.GetChild(0).gameObject;
            }

            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            _holder.array = new[] { new GuidReference() };
            GUID guid = AssignAndSave(target is Collider ? "colliderRef" : "array.Array.data[0]", target);
            Object Read() => target is Collider ? _holder.colliderRef.Component : _holder.array[0].GameObject;

            Assert.AreEqual(target, Read());

            // Without this, the object would still be known from before it was removed.
            ReferencedObjects.ClearAll();
            string prefabText = way == Return.RestorePrefabFile ? File.ReadAllText(prefab) : null;
            Undo.IncrementCurrentGroup();
            switch (way)
            {
                case Return.UndoDeletion:
                    Undo.DestroyObjectImmediate(target);
                    break;
                case Return.RedoCreation:
                    Undo.DestroyObjectImmediate(target);
                    Undo.PerformUndo();
                    Undo.PerformRedo();
                    break;
                case Return.UndoMove:
                    MoveToScene(_cube, other);
                    break;
                case Return.AddComponentAgain:
                    Undo.DestroyObjectImmediate(target);
                    break;
                case Return.AddComponentWithoutUndo:
                    Object.DestroyImmediate(target);
                    break;
                case Return.RestorePrefabFile:
                    GameObject contents = PrefabUtility.LoadPrefabContents(prefab);
                    Object.DestroyImmediate(contents.transform.GetChild(0).gameObject);
                    PrefabUtility.SaveAsPrefabAsset(contents, prefab);
                    PrefabUtility.UnloadPrefabContents(contents);
                    break;
            }

            yield return null;
            yield return null;
            Assert.IsFalse(Read(), "The object isn't missing.");
            int searches = ReferencedObjects.SceneSearchCount;

            switch (way)
            {
                case Return.AddComponentAgain:
                    Undo.AddComponent<BoxCollider>(_cube);
                    break;
                case Return.AddComponentWithoutUndo:
                    _cube.AddComponent<BoxCollider>();
                    EditorSceneManager.MarkSceneDirty(_targets);
                    Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
                    break;
                case Return.RestorePrefabFile:
                    File.WriteAllText(prefab, prefabText);
                    AssetDatabase.ImportAsset(prefab);
                    break;
                default:
                    Undo.PerformUndo();
                    break;
            }

            yield return null;
            yield return null;
            Assert.IsTrue(Read());
            Assert.AreEqual(guid, GuidUtility.ComputeDeterministicGuid(Read(), 0));
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
        }

        /// <summary>
        ///     A search only gets the types of components from Unity that the targets have, so each kind of target needs
        ///     to be tried separately.
        /// </summary>
        [Test]
        public void TargetsOfEveryKind_AreFound()
        {
            Object[] targets =
            {
                _cube, new GameObject("Rect", typeof(RectTransform)), _cube.GetComponent<BoxCollider>(), _cube.AddComponent<Light>(),
                _cube.AddComponent<NestedReferenceHolder>()
            };
            SceneManager.MoveGameObjectToScene((GameObject)targets[1], _targets);
            EditorSceneManager.MarkSceneDirty(_targets);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            foreach (Object target in targets)
            {
                ReferencedObjects.ClearAll();
                GUID guid = GuidUtility.ComputeDeterministicGuid(target, 0);
                Assert.AreSame(target, GuidLookup.ResolveAs(guid, typeof(Object), cachedTarget: CachedTarget.FormatReferenceLine(guid, target)));
            }
        }

        /// <summary>
        ///     Reading the first reference already tracks the reopened scene. The second reference must still be looked
        ///     up again afterwards.
        /// </summary>
        [Test]
        public void EveryUnresolvedReference_LooksAgain_OnceASceneIsNew()
        {
            _holder.array = new[] { new GuidReference(ParseGuid(MergedGuidText)) };
            AssignAndSave("gameObjectRef", _cube);
            string path = _targets.path;
            CloseScene(_targets);
            Assert.IsNull(_holder.array[0].GameObject);
            Assert.IsNull(_holder.gameObjectRef.GameObject);

            // Unlike OpenScene, restoring the scene setup sends no sceneOpened event.
            SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
            ArrayUtility.Add(ref setup, new SceneSetup { path = path, isLoaded = true });
            string ownerPath = _owner.path;
            EditorSceneManager.RestoreSceneManagerSetup(setup);
            _holder = FindRoot(SceneManager.GetSceneByPath(ownerPath), "Holder").GetComponent<GuidReferenceHolder>();
            Assert.IsNull(_holder.array[0].GameObject);
            Assert.AreSame(FindRoot(SceneManager.GetSceneByPath(path), "Cube"), _holder.gameObjectRef.GameObject);
        }

        /// <summary>When an undo restores a script component, Unity creates a new C# object for it.</summary>
        [Test]
        public void DeletedTarget_ResolvesAgain_AfterAnUndo()
        {
            var script = _cube.AddComponent<NestedReferenceHolder>();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            GUID cubeGuid = AssignReference(_holder, "gameObjectRef", _cube);
            GUID scriptGuid = GuidUtility.ComputeDeterministicGuid(script, 0);
            Assert.AreSame(script, GuidLookup.ResolveAs(scriptGuid, typeof(Object), cachedTarget: CachedTarget.FormatReferenceLine(scriptGuid, script)));
            Assert.AreSame(script, GuidManager.ResolveGuid(scriptGuid));
            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);

            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(_cube);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.IsFalse(GuidManager.ResolveGuid(scriptGuid));

            Undo.PerformUndo();
            Assert.AreEqual(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreEqual(_cube.GetComponent<NestedReferenceHolder>(), GuidManager.ResolveGuid(scriptGuid));
            Assert.IsTrue(GuidManager.IsRegistered(cubeGuid));

            Undo.PerformRedo();
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
        }

        [UnityTest]
        public IEnumerator ChildThatAPrefabRevertBringsBack_Resolves()
        {
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            GameObject instance = InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            AssignAndSave("gameObjectRef", instance.transform.GetChild(0).gameObject);
            Assert.IsNotNull(_holder.gameObjectRef.GameObject);

            Undo.DestroyObjectImmediate(instance.transform.GetChild(0).gameObject);
            yield return null;
            Assert.IsFalse(_holder.gameObjectRef.GameObject);

            RevertInstance(instance);
            yield return null;
            Assert.AreSame(instance.transform.GetChild(0).gameObject, _holder.gameObjectRef.GameObject);
        }

        [Test]
        public void ClosingTheScene_Unregisters_AndReopeningItResolvesAgain()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            string path = _targets.path;
            int unregistered = 0;
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid, () => unregistered++));

            CloseScene(_targets);
            Assert.AreEqual(1, unregistered);
            Assert.IsNull(_holder.gameObjectRef.GameObject);
            Assert.IsFalse(GuidManager.IsRegistered(guid));

            Scene reopened = OpenAdditive(path);
            Assert.AreSame(FindRoot(reopened, "Cube"), _holder.gameObjectRef.GameObject);
        }

        [Test]
        public void SaveAs_LeavesTheGuidWithTheOriginal()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            string original = _targets.path;
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));

            SaveSceneAs(_targets, "Copy");
            Assert.IsNull(GuidManager.ResolveGuid(guid), "The copy's object has the original's GUID.");

            Assert.AreSame(FindRoot(OpenAdditive(original), "Cube"), GuidManager.ResolveGuid(guid));
        }

        [Test]
        public void DeletingTheLastReference_RemovesTheGuid()
        {
            GUID guid = SaveReferenceAsset("A", _cube);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));

            AssetDatabase.DeleteAsset(AssetPath("A"));
            Assert.IsFalse(GuidManager.IsRegistered(guid));
        }

        /// <summary>
        ///     When a component is removed and another one is added to the same GameObject, Unity gives the new
        ///     component the fileID of the removed one.
        /// </summary>
        [Test]
        public void ComponentOfAnotherType_WithTheSameFileId_DoesntResolve()
        {
            var collider = Undo.AddComponent<BoxCollider>(_cube);
            GUID guid = AssignAndSave("colliderRef", collider);
            ulong fileId = GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(collider));

            Object.DestroyImmediate(collider);
            _cube.AddComponent<SphereCollider>();
            EditorSceneManager.MarkSceneDirty(_targets);
            ReopenScenes();

            var other = _cube.GetComponent<SphereCollider>();
            Assert.AreEqual(fileId, GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(other)), "Unity no longer reuses the fileID.");
            Assert.IsNull(GuidManager.ResolveGuid(guid));
            Assert.IsFalse(GuidManager.TryGetGuid(other, out _));

            // The scene was already searched for this fileID, but not for this type.
            GUID merged = ParseGuid(MergedGuidText);
            Assert.AreSame(other, GuidLookup.ResolveAs(merged, typeof(Object), cachedTarget: CachedTarget.FormatReferenceLine(merged, other)));
        }

        /// <summary>
        ///     A reference isn't in any saved file if it was just pasted or changed by a script. It still has to
        ///     resolve with the target that it stores.
        /// </summary>
        [Test]
        public void ReferenceThatNoFileHas_ResolvesByItsStoredTarget()
        {
            GUID guid = AssignReference(_holder, "gameObjectRef", _cube);
            ReferencedObjects.ClearAll();
            Assert.IsFalse(GuidManager.IsRegistered(guid));

            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
        }

        [Test]
        public void StoredTargetAddedLater_Resolves()
        {
            AssignReference(_holder, "gameObjectRef", _cube);
            ReferencedObjects.ClearAll();
            SerializedProperty line = new SerializedObject(_holder).FindProperty("gameObjectRef." + GuidReferenceBase.CachedTargetField);
            string stored = line.stringValue;
            line.stringValue = "";
            line.serializedObject.ApplyModifiedProperties();
            Assert.IsNull(_holder.gameObjectRef.GameObject);

            line.stringValue = stored;
            line.serializedObject.ApplyModifiedProperties();
            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
        }

        [UnityTest]
        public IEnumerator SavingOrDeletingAnotherObject_DoesntSearchAgain()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            GameObject other = CreateGameObject(_targets, "Other");
            yield return null;
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            int version = GuidLookup.Version;

            Undo.DestroyObjectImmediate(other);
            yield return null;
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            Assert.AreEqual(version, GuidLookup.Version);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
        }

        [Test]
        public void AssigningInTheTargetsScene_AddsTheSameGuidToTheRegistry()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets));

            var inSameScene = CreateGameObject(_targets, "Holder").AddComponent<GuidReferenceHolder>();
            Assert.AreEqual(guid, AssignReference(inSameScene, "gameObjectRef", _cube));
            Assert.AreEqual(_cube, GetEntry(_targets, guid).target);
        }

        [Test]
        public void TargetMovedRightAfterOpeningItsScene_StillResolves()
        {
            GUID guid = SaveReferenceAsset("Reference", _cube);
            CreateScene("Destination");
            Scene source = OpenAdditive(ScenePath("Targets"));
            Scene destination = SceneManager.GetSceneByPath(ScenePath("Destination"));
            SceneManager.MoveGameObjectToScene(FindRoot(source, "Cube"), destination);
            EditorSceneManager.MarkAllScenesDirty();

            destination = SaveAndReopen(destination);

            Assert.AreSame(FindRoot(destination, "Cube"), GuidManager.ResolveGuid(guid));
        }

        [UnityTest]
        public IEnumerator TargetMovedDuringTheScan_StillResolves([Values] bool saveBeforeTheScanEnds)
        {
            GUID guid = SaveReferenceAsset("Reference", _cube);
            Scene destination = CreateScene("Destination", true);
            ReferencedObjects.ClearAll();

            // A scan with 0 threads doesn't read anything until something waits for it.
            GuidReferenceIndex.StartBackgroundScan(0);
            MoveToScene(_cube, destination);
            yield return null;
            Assert.IsNotNull(GuidReferenceIndex.BackgroundScan, "The move waited for the scan.");
            if (!saveBeforeTheScanEnds)
            {
                Assert.IsNotNull(GuidReferenceIndex.Current);
                yield return null;
                yield return null;
                Assert.AreEqual(_cube, GetEntry(destination, guid).target);
            }

            EditorSceneManager.MarkAllScenesDirty();
            destination = SaveAndReopen(destination);
            Assert.AreSame(FindRoot(destination, "Cube"), GuidManager.ResolveGuid(guid));
        }

        /// <summary>
        ///     The first reference still stores the scene that the object was moved out of, and no registry lists the
        ///     object any more.
        /// </summary>
        [Test]
        public void ReferenceWithAnOldTarget_ResolvesLikeANewerOne()
        {
            GUID guid = AssignAndSave("gameObjectRef", _cube);
            Scene destination = CreateScene("Destination", true);
            SceneManager.MoveGameObjectToScene(_cube, destination);
            EditorSceneManager.MarkAllScenesDirty();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            _holder.array = new[] { new GuidReference() };
            Assert.AreEqual(guid, AssignAndSave("array.Array.data[0]", _cube));
            GuidRegistryRemover.RemoveAll(new List<string>());

            Scene owner = SaveAndReopen(_owner);

            var holder = FindRoot(owner, "Holder").GetComponent<GuidReferenceHolder>();
            GameObject cube = FindRoot(SceneManager.GetSceneByPath(ScenePath("Destination")), "Cube");
            Assert.AreSame(cube, holder.gameObjectRef.GameObject);
            Assert.AreSame(cube, holder.array[0].GameObject);
        }

        /// <summary>
        ///     A saved file and an unsaved reference have the same target, and then the file is deleted. The target of a
        ///     reference that was cleared again must still be forgotten.
        /// </summary>
        [UnityTest]
        public IEnumerator TargetOfAnUnsavedReference_IsKept_AfterASavedOneIsDeleted([Values] bool clearReference)
        {
            SaveReferenceAsset("Saved", _cube);
            GUID guid = AssignReference(_holder, "gameObjectRef", _cube);
            EditorSceneManager.MarkSceneDirty(_owner);
            if (clearReference)
            {
                AssignReference(_holder, "gameObjectRef", null);
            }

            AssetDatabase.DeleteAsset(AssetPath("Saved"));
            yield return null;
            yield return null;

            Assert.AreEqual(!clearReference, ReferencedObjects.IsReferenced(guid));
            Scene destination = CreateScene("Destination", true);
            MoveToScene(_cube, destination);
            yield return null;
            Assert.AreEqual(!clearReference, (bool)GuidRegistryUtility.FindRegistry(destination));
        }
    }
}
