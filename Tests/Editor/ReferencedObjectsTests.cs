using System.Collections;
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

        /// <summary>
        ///     Assigns the target and removes its registry entry, so that only the reference has its GUID.
        /// </summary>
        private GUID AssignWithoutEntry(string path, Object target)
        {
            GUID guid = AssignReference(_holder, path, target);
            DestroyRegistry(_targets);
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
        public void SavedReferences_Resolve_AfterReopening()
        {
            var crate = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crate.transform);
            InstantiatePrefab(CreatePrefabAsset(crate, "Crate"), _targets);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            _holder.array = new[] { new GuidReference() };
            GUID cubeGuid = AssignReference(_holder, "gameObjectRef", _cube);
            GUID colliderGuid = AssignReference(_holder, "colliderRef", _cube.GetComponent<BoxCollider>());
            GUID lidGuid = AssignWithoutEntry("array.Array.data[0]", FindRoot(_targets, "Crate").transform.GetChild(0).gameObject);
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
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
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
            AssignWithoutEntry("gameObjectRef", _cube);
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
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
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
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            int searches = ReferencedObjects.SceneSearchCount;

            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            AssignReference(asset, "reference", _cube);
            DestroyRegistry(_targets);
            AssetDatabase.SaveAssets();
            Assert.AreSame(_cube, asset.reference.GameObject);

            ReferencedObjects.ClearTargets();
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            Assert.AreEqual(searches, ReferencedObjects.SceneSearchCount);
        }

        [Test]
        public void MissAfterAnUndo_OnlyWalksTheTargetsScene()
        {
            Scene other = CreateScene("Other", true);
            GameObject inOther = CreateGameObject(other, "InOther");
            Assert.IsTrue(EditorSceneManager.SaveScene(other));
            _holder.array = new[] { new GuidReference() };
            AssignReference(_holder, "array.Array.data[0]", inOther);
            DestroyRegistry(other);
            AssignWithoutEntry("gameObjectRef", _cube);

            Undo.DestroyObjectImmediate(_cube);
            Undo.DestroyObjectImmediate(inOther);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.IsFalse(_holder.array[0].GameObject);
            CreateGameObject(_owner, "Unrelated");
            Undo.PerformUndo();

            int searches = ReferencedObjects.SceneSearchCount;
            Assert.IsFalse(_holder.array[0].GameObject);
            Assert.AreEqual(searches + 1, ReferencedObjects.SceneSearchCount);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.AreEqual(searches + 2, ReferencedObjects.SceneSearchCount);
        }

        /// <summary>
        ///     Reading the first reference already tracks the reopened scene. The second reference must still be looked
        ///     up again afterwards.
        /// </summary>
        [Test]
        public void EveryUnresolvedReference_LooksAgain_OnceASceneIsNew()
        {
            _holder.array = new[] { new GuidReference(ParseGuid(MergedGuidText)) };
            AssignWithoutEntry("gameObjectRef", _cube);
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
            GUID scriptGuid = CreateGuid(script);
            DestroyRegistry(_targets);
            Assert.AreSame(script, GuidLookup.ResolveAs(scriptGuid, typeof(Object), cachedTarget: CachedTarget.FormatReferenceLine(scriptGuid, script)));
            Assert.AreSame(script, GuidManager.ResolveGuid(scriptGuid));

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
            AssignWithoutEntry("gameObjectRef", instance.transform.GetChild(0).gameObject);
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
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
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
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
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
            GUID guid = AssignWithoutEntry("colliderRef", collider);
            ulong fileId = GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(collider));

            Object.DestroyImmediate(collider);
            _cube.AddComponent<SphereCollider>();
            EditorSceneManager.MarkSceneDirty(_targets);
            ReopenScenes();

            var other = _cube.GetComponent<SphereCollider>();
            Assert.AreEqual(fileId, GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(other)), "Unity no longer reuses the fileID.");
            Assert.IsNull(GuidManager.ResolveGuid(guid));
            Assert.IsFalse(GuidManager.TryGetGuid(other, out _));
        }

        /// <summary>
        ///     A reference isn't in any saved file if it was just pasted or changed by a script. It still has to
        ///     resolve with the target that it stores.
        /// </summary>
        [Test]
        public void ReferenceThatNoFileHas_ResolvesByItsStoredTarget()
        {
            GUID guid = AssignReference(_holder, "gameObjectRef", _cube);
            DestroyRegistry(_targets);
            ReferencedObjects.ClearAll();
            Assert.IsFalse(GuidManager.IsRegistered(guid));

            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
        }

        [Test]
        public void StoredTargetAddedLater_Resolves()
        {
            AssignReference(_holder, "gameObjectRef", _cube);
            DestroyRegistry(_targets);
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
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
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
        public void AssigningAgain_AddsTheSameGuidToTheRegistry()
        {
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets));

            Assert.AreEqual(guid, AssignReference(_holder, "gameObjectRef", _cube));
            Assert.AreEqual(_cube, GetEntry(_targets, guid).target);
        }
    }
}
