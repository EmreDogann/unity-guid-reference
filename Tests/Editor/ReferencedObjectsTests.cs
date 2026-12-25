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

        /// <summary>Assigns <paramref name="target" />, saves, and leaves its GUID only in the reference.</summary>
        private GUID AssignWithoutEntry(string path, Object target)
        {
            GUID guid = Assign(_holder, path, target);
            DestroyRegistry(_targets);
            Assert.IsTrue(EditorSceneManager.SaveScene(_owner));
            return guid;
        }

        private void Reopen()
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
            GUID cubeGuid = Assign(_holder, "gameObjectRef", _cube);
            GUID colliderGuid = Assign(_holder, "colliderRef", _cube.GetComponent<BoxCollider>());
            GUID lidGuid = AssignWithoutEntry("array.Array.data[0]", FindRoot(_targets, "Crate").transform.GetChild(0).gameObject);
            Reopen();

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
        public void FirstLookupByObject_FindsItsGuid_WithoutAPass()
        {
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
            Reopen();
            int passes = ReferencedObjects.Passes;

            Assert.IsTrue(GuidManager.TryGetGuid(_cube, out GUID found));
            Assert.AreEqual(guid, found);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            Assert.AreEqual(passes, ReferencedObjects.Passes);
        }

        /// <summary>A scan on no threads runs until something waits for it.</summary>
        [Test]
        public void ReadingAReference_DoesntWaitForTheScan()
        {
            _holder.array = new[] { new GuidReference() };
            GUID colliderGuid = Assign(_holder, "colliderRef", _cube.GetComponent<BoxCollider>());
            GUID cubeGuid = Assign(_holder, "array.Array.data[0]", _cube);
            AssignWithoutEntry("gameObjectRef", _cube);
            GuidReferenceIndex.StartScan(0);
            Reopen();
            ReferencedObjects.Forget();

            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreSame(_cube, _holder.array[0].GameObject);
            Assert.AreSame(_cube.GetComponent<BoxCollider>(), _holder.colliderRef.Component);
            Assert.IsNotNull(GuidReferenceIndex.Scan, "Reading a stored target waited.");

            // Now the lookups that need the index, which must not use the tables from before.
            Assert.IsTrue(GuidManager.TryGetGuid(_cube, out GUID guid));
            Assert.AreEqual(cubeGuid, guid);
            Assert.IsNull(GuidReferenceIndex.Scan);
            Assert.AreSame(_cube.GetComponent<BoxCollider>(), GuidManager.ResolveGuid(colliderGuid));
        }

        /// <summary>Another GUID than the hash, so that only the file can give it.</summary>
        [Test]
        public void LookupsThatNeedTheIndex_WaitForTheScan()
        {
            GUID merged = Parse(MergedGuidText);
            string path = $"{TempFolder}/A.asset";
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, path);
            using (var serializedObject = new SerializedObject(asset))
            {
                serializedObject.FindProperty("reference." + GuidReferenceBase.GuidField).stringValue = MergedGuidText;
                serializedObject.FindProperty("reference." + GuidReferenceBase.CachedTargetField).stringValue = CachedTarget.Describe(merged, _cube);
                serializedObject.ApplyModifiedProperties();
            }

            AssetDatabase.SaveAssets();

            GuidReferenceIndex.StartScan(0);
            ReferencedObjects.Forget();
            Assert.AreSame(_cube, GuidManager.ResolveGuid(merged));
            Assert.IsNull(GuidReferenceIndex.Scan);

            GuidReferenceIndex.StartScan(0);
            ReferencedObjects.Forget();
            Assert.AreEqual(merged, Assign(_holder, "gameObjectRef", _cube), "The object got a second GUID.");
            Assert.IsNull(GuidReferenceIndex.Scan);
        }

        [Test]
        public void MissesThatNoOpenSceneCanSolve_RunNoPass()
        {
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
            ReferencedObjects.Forget();
            int passes = ReferencedObjects.Passes;
            Assert.IsNull(GuidManager.ResolveGuid(Parse(MergedGuidText)), "Nothing names this GUID.");
            Assert.AreEqual(passes, ReferencedObjects.Passes);

            CloseScene(_targets);
            Assert.IsNull(_holder.gameObjectRef.GameObject);
            Assert.IsNull(GuidManager.ResolveGuid(guid));
            Assert.AreEqual(passes, ReferencedObjects.Passes, "The target's scene isn't open.");
        }

        [Test]
        public void ObjectsFoundBefore_NeedNoNewPass_AfterASavedFileChanges()
        {
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            int passes = ReferencedObjects.Passes;

            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            Assign(asset, "reference", _cube);
            DestroyRegistry(_targets);
            AssetDatabase.SaveAssets();
            Assert.AreSame(_cube, asset.reference.GameObject);

            ReferencedObjects.OnReferencesChanged();
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
            Assert.AreEqual(passes, ReferencedObjects.Passes);
        }

        [Test]
        public void MissAfterAnUndo_OnlyWalksTheTargetsScene()
        {
            Scene other = CreateScene("Other", true);
            GameObject inOther = CreateGameObject(other, "InOther");
            Assert.IsTrue(EditorSceneManager.SaveScene(other));
            _holder.array = new[] { new GuidReference() };
            Assign(_holder, "array.Array.data[0]", inOther);
            DestroyRegistry(other);
            AssignWithoutEntry("gameObjectRef", _cube);

            Undo.DestroyObjectImmediate(_cube);
            Undo.DestroyObjectImmediate(inOther);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.IsFalse(_holder.array[0].GameObject);
            CreateGameObject(_owner, "Unrelated");
            Undo.PerformUndo();

            int passes = ReferencedObjects.Passes;
            Assert.IsFalse(_holder.array[0].GameObject);
            Assert.AreEqual(passes + 1, ReferencedObjects.Passes);
            Assert.IsFalse(_holder.gameObjectRef.GameObject);
            Assert.AreEqual(passes + 2, ReferencedObjects.Passes);
        }

        /// <summary>Reading the first reference marks the reopened scene as seen, which must not leave out the second.</summary>
        [Test]
        public void EveryUnresolvedReference_LooksAgain_OnceASceneIsNew()
        {
            _holder.array = new[] { new GuidReference(Parse(MergedGuidText)) };
            AssignWithoutEntry("gameObjectRef", _cube);
            string path = _targets.path;
            CloseScene(_targets);
            Assert.IsNull(_holder.array[0].GameObject);
            Assert.IsNull(_holder.gameObjectRef.GameObject);

            // Unlike OpenScene, this sends no sceneOpened event.
            SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
            ArrayUtility.Add(ref setup, new SceneSetup { path = path, isLoaded = true });
            string ownerPath = _owner.path;
            EditorSceneManager.RestoreSceneManagerSetup(setup);
            _holder = FindRoot(SceneManager.GetSceneByPath(ownerPath), "Holder").GetComponent<GuidReferenceHolder>();
            Assert.IsNull(_holder.array[0].GameObject);
            Assert.AreSame(FindRoot(SceneManager.GetSceneByPath(path), "Cube"), _holder.gameObjectRef.GameObject);
        }

        /// <summary>An undo restores a script component as a new C# object.</summary>
        [Test]
        public void DeletedTarget_ResolvesAgain_AfterAnUndo()
        {
            var script = _cube.AddComponent<NestedReferenceHolder>();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            GUID cubeGuid = Assign(_holder, "gameObjectRef", _cube);
            GUID scriptGuid = CreateGuid(script);
            DestroyRegistry(_targets);
            Assert.AreSame(script, GuidLookup.Resolve(scriptGuid, typeof(Object), cachedTarget: CachedTarget.Describe(scriptGuid, script)));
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
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, $"{TempFolder}/A.asset");
            GUID guid = Assign(asset, "reference", _cube);
            AssetDatabase.SaveAssets();
            DestroyRegistry(_targets);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));

            AssetDatabase.DeleteAsset($"{TempFolder}/A.asset");
            Assert.IsFalse(GuidManager.IsRegistered(guid));
        }

        /// <summary>A new component takes over the fileID of the last one added, if that was removed.</summary>
        [Test]
        public void ComponentOfAnotherType_WithTheSameFileId_DoesntResolve()
        {
            var collider = Undo.AddComponent<BoxCollider>(_cube);
            GUID guid = AssignWithoutEntry("colliderRef", collider);
            ulong fileId = GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(collider));

            Object.DestroyImmediate(collider);
            _cube.AddComponent<SphereCollider>();
            EditorSceneManager.MarkSceneDirty(_targets);
            Reopen();

            var other = _cube.GetComponent<SphereCollider>();
            Assert.AreEqual(fileId, GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(other)), "Unity no longer reuses the fileID.");
            Assert.IsNull(GuidManager.ResolveGuid(guid));
            Assert.IsFalse(GuidManager.TryGetGuid(other, out _));
        }

        /// <summary>Such as a reference that was pasted or changed by a script, in a file that isn't saved.</summary>
        [Test]
        public void ReferenceThatNoFileHas_ResolvesByItsStoredTarget()
        {
            GUID guid = Assign(_holder, "gameObjectRef", _cube);
            DestroyRegistry(_targets);
            ReferencedObjects.Forget();
            Assert.IsFalse(GuidManager.IsRegistered(guid));

            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject);
            Assert.AreSame(_cube, GuidManager.ResolveGuid(guid));
        }

        [Test]
        public void StoredTargetAddedLater_Resolves()
        {
            Assign(_holder, "gameObjectRef", _cube);
            DestroyRegistry(_targets);
            ReferencedObjects.Forget();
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

        /// <summary>Builds only know registries.</summary>
        [Test]
        public void AssigningAgain_AddsTheSameGuidToTheRegistry()
        {
            GUID guid = AssignWithoutEntry("gameObjectRef", _cube);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets));

            Assert.AreEqual(guid, Assign(_holder, "gameObjectRef", _cube));
            Assert.AreEqual(_cube, GetEntry(_targets, guid).target);
        }
    }
}
