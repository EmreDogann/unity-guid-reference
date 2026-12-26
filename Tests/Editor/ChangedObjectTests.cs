using System;
using System.Collections;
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
    /// <summary>
    ///     Tests that references still find their object after its scene or its fileID has changed, although no registry
    ///     listed the object before. Unity reports changes on the next update, so these tests wait for a frame.
    /// </summary>
    public class ChangedObjectTests : GuidTestFixture
    {
        public enum Change
        {
            MoveObject,
            MovePrefabInstance,
            CreatePrefab,
            CreateVariant,
            ApplyAddedChild,
            ApplyAddedComponent,
            ConvertToPrefabInstance,
            ReplacePrefab
        }

        private Scene _owner;
        private Scene _targets;
        private Scene _other;
        private GuidReferenceHolder _holder;
        private GameObject _crate;
        private GameObject _replacement;

        private Object[] Targets => new Object[] { _crate, _crate.GetComponent<BoxCollider>(), _crate.transform.Find("Lid").gameObject };

        private static GameObject CreateCrate(string name, bool withCollider = true, bool withLid = true)
        {
            var crate = new GameObject(name);
            if (withCollider)
            {
                crate.AddComponent<BoxCollider>();
            }

            if (withLid)
            {
                AddLid(crate);
            }

            return crate;
        }

        private static void AddLid(GameObject crate)
        {
            new GameObject("Lid", typeof(SphereCollider)).transform.SetParent(crate.transform);
        }

        /// <summary>
        ///     Creates a crate that is ready for the change, and saves references to the crate, its collider and its
        ///     child. Only the references have the GUIDs, and nothing has read them since the scenes were opened.
        /// </summary>
        private GUID[] CreateReferencedCrate(Change change)
        {
            _owner = CreateScene("Owner");
            CreateGameObject(_owner, "Holder").AddComponent<GuidReferenceHolder>();
            _targets = CreateScene("Targets", true);
            _other = CreateScene("Other", true);
            _replacement = CreatePrefabAsset(CreateCrate("Replacement"), "Replacement");
            if (change is Change.MoveObject or Change.CreatePrefab or Change.ConvertToPrefabInstance)
            {
                SceneManager.MoveGameObjectToScene(CreateCrate("Crate"), _targets);
            }
            else
            {
                bool addCollider = change == Change.ApplyAddedComponent;
                bool addLid = change == Change.ApplyAddedChild;
                GameObject instance = InstantiatePrefab(CreatePrefabAsset(CreateCrate("Crate", !addCollider, !addLid), "Crate"), _targets);
                if (addCollider)
                {
                    instance.AddComponent<BoxCollider>();
                }

                if (addLid)
                {
                    AddLid(instance);
                }
            }

            FindObjects();
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            _holder.array = new[] { new GuidReference() };
            GUID[] guids = Targets.Zip(new[] { "gameObjectRef", "colliderRef", "array.Array.data[0]" },
                (target, path) => AssignReference(_holder, path, target)).ToArray();
            Reopen();
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets));
            return guids;
        }

        private void FindObjects()
        {
            _owner = SceneManager.GetSceneByPath(ScenePath("Owner"));
            _targets = SceneManager.GetSceneByPath(ScenePath("Targets"));
            _other = SceneManager.GetSceneByPath(ScenePath("Other"));
            _holder = FindRoot(_owner, "Holder").GetComponent<GuidReferenceHolder>();
            _crate = _targets.GetRootGameObjects().Concat(_other.GetRootGameObjects()).Single(root => root.TryGetComponent(out BoxCollider _));
        }

        private void Reopen()
        {
            SaveAndReopen(_targets);
            FindObjects();
        }

        private void Apply(Change change, InteractionMode mode)
        {
            Undo.IncrementCurrentGroup();
            switch (change)
            {
                case Change.MoveObject or Change.MovePrefabInstance when mode == InteractionMode.UserAction:
                    MoveToScene(_crate, _other);
                    break;
                case Change.MoveObject or Change.MovePrefabInstance:
                    SceneManager.MoveGameObjectToScene(_crate, _other);
                    break;
                case Change.CreatePrefab or Change.CreateVariant:
                    PrefabUtility.SaveAsPrefabAssetAndConnect(_crate, PrefabPath("New"), mode);
                    break;
                case Change.ApplyAddedChild:
                    PrefabUtility.ApplyAddedGameObject(_crate.transform.Find("Lid").gameObject, PrefabPath("Crate"), mode);
                    break;
                case Change.ApplyAddedComponent:
                    PrefabUtility.ApplyAddedComponent(_crate.GetComponent<BoxCollider>(), PrefabPath("Crate"), mode);
                    break;
                case Change.ConvertToPrefabInstance:
                    PrefabUtility.ConvertToPrefabInstance(_crate, _replacement, new ConvertToPrefabInstanceSettings(), mode);
                    break;
                case Change.ReplacePrefab:
                    PrefabUtility.ReplacePrefabAssetOfPrefabInstance(_crate, _replacement, mode);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(change));
            }
        }

        /// <summary>
        ///     Waits until the open scenes were searched. The test continues before other callbacks of the same update,
        ///     so a single frame isn't enough.
        /// </summary>
        private static IEnumerator WaitForSearch()
        {
            yield return null;
            yield return null;
        }

        private static int GetChangedCount(Change change)
        {
            return change is Change.ApplyAddedChild or Change.ApplyAddedComponent ? 1 : 3;
        }

        /// <summary>
        ///     Checks that every reference finds its object, and that exactly the objects that no longer match their
        ///     GUID have an entry in their current scene.
        /// </summary>
        private void AssertReferencesResolve(GUID[] guids, int expectedEntries, string when)
        {
            Object[] targets = Targets;
            CollectionAssert.AreEqual(targets, guids.Select(guid => GuidManager.ResolveGuid(guid)), $"A GUID is lost {when}.");
            CollectionAssert.AreEqual(targets, new Object[] { _holder.gameObjectRef.GameObject, _holder.colliderRef.Component, _holder.array[0].GameObject },
                $"A reference is broken {when}.");

            string[] changed = guids.Where((guid, i) => GuidUtility.ComputeDeterministicGuid(targets[i], 0) != guid)
                .Select(guid => guid.ToString()).ToArray();
            Assert.AreEqual(expectedEntries, changed.Length, $"Unity changed other objects than expected {when}.");
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(_crate.scene);
            CollectionAssert.AreEquivalent(changed, registry ? registry.entries.Select(entry => entry.guid) : Array.Empty<string>(),
                $"The registry has the wrong entries {when}.");
        }

        [UnityTest]
        public IEnumerator ChangedObjects_KeepTheirGuids_InTheChangesUndoStep([Values] Change change)
        {
            GUID[] guids = CreateReferencedCrate(change);
            yield return WaitForSearch();

            Apply(change, InteractionMode.UserAction);
            yield return null;
            AssertReferencesResolve(guids, GetChangedCount(change), "after the change");

            Undo.PerformUndo();
            yield return null;
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets), "One Undo didn't undo both.");
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_other), "One Undo didn't undo both.");
            AssertReferencesResolve(guids, 0, "after the undo");

            Undo.PerformRedo();
            yield return null;
            AssertReferencesResolve(guids, GetChangedCount(change), "after the redo");

            Reopen();
            AssertReferencesResolve(guids, GetChangedCount(change), "after reopening");
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator ChangesWithoutUndo_AreFollowed_WhenTheSceneIsSaved([Values] Change change)
        {
            GUID[] guids = CreateReferencedCrate(change);
            yield return WaitForSearch();

            Apply(change, InteractionMode.AutomatedAction);
            EditorSceneManager.MarkAllScenesDirty();
            Reopen();
            AssertReferencesResolve(guids, GetChangedCount(change), "after reopening");
        }

        /// <summary>
        ///     A changed object has an entry and is also known from its reference, but it only counts once.
        /// </summary>
        [UnityTest]
        public IEnumerator DeletingChangedObjects_CountsEachOnce([Values] Change change)
        {
            CreateReferencedCrate(change);
            yield return WaitForSearch();

            Apply(change, InteractionMode.UserAction);
            yield return null;
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(_crate);
            yield return WaitForSearch();
            CollectionAssert.AreEqual(new[] { 3 }, DeleteWarnings);
        }

        [UnityTest]
        public IEnumerator ChangeAfterAnUndo_IsFollowed()
        {
            GUID[] guids = CreateReferencedCrate(Change.MoveObject);
            yield return WaitForSearch();

            Apply(Change.CreatePrefab, InteractionMode.UserAction);
            yield return null;
            Undo.PerformUndo();
            yield return WaitForSearch();
            Apply(Change.MoveObject, InteractionMode.UserAction);
            yield return null;
            AssertReferencesResolve(guids, 3, "after the move");
            Reopen();
            AssertReferencesResolve(guids, 3, "after reopening");
        }

        [UnityTest]
        public IEnumerator RestoredObject_IsFollowed()
        {
            GUID[] guids = CreateReferencedCrate(Change.MoveObject);
            yield return WaitForSearch();

            Undo.DestroyObjectImmediate(_crate);
            yield return null;
            Undo.PerformUndo();
            yield return WaitForSearch();
            FindObjects();
            Apply(Change.MoveObject, InteractionMode.UserAction);
            yield return null;
            Reopen();
            AssertReferencesResolve(guids, 3, "after reopening");
        }

        [UnityTest]
        public IEnumerator ObjectThatChangesTwice_TakesItsEntriesAlong()
        {
            GUID[] guids = CreateReferencedCrate(Change.MoveObject);
            yield return WaitForSearch();

            Apply(Change.CreatePrefab, InteractionMode.UserAction);
            yield return null;
            Apply(Change.MoveObject, InteractionMode.UserAction);
            yield return null;
            AssertReferencesResolve(guids, 3, "after both changes");
            CollectionAssert.IsEmpty(GuidRegistryUtility.FindRegistry(_targets).entries);
            Reopen();
            AssertReferencesResolve(guids, 3, "after reopening");
        }

        [UnityTest]
        public IEnumerator ObjectReferencedLater_IsFollowed()
        {
            _targets = CreateScene("Targets");
            _other = CreateScene("Other", true);
            _crate = CreateGameObject(_targets, "Crate");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            yield return null;

            GUID guid = SaveReferenceAsset("A", _crate);
            ReferencedObjects.ClearAll();
            yield return WaitForSearch();
            Apply(Change.MoveObject, InteractionMode.UserAction);
            yield return null;
            Assert.AreEqual(_crate, GetEntry(_other, guid).target);
        }

        public enum Interruption
        {
            None,
            SaveAnotherReference,
            SaveOwnerAs
        }

        /// <summary>
        ///     Nothing reads the reference again after it is assigned, so its target has to be remembered until the
        ///     reference is saved.
        /// </summary>
        [UnityTest]
        public IEnumerator TargetOfAnUnsavedReference_IsFollowed([Values] Interruption interruption)
        {
            CreateReferencedCrate(Change.MoveObject);
            GameObject target = CreateGameObject(_targets, "Target");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            yield return WaitForSearch();

            var holder = CreateGameObject(_other, "Holder").AddComponent<GuidReferenceHolder>();
            GUID guid = AssignReference(holder, "gameObjectRef", target);
            switch (interruption)
            {
                case Interruption.SaveAnotherReference:
                    SaveReferenceAsset("A", _crate);
                    break;
                case Interruption.SaveOwnerAs:
                    SaveSceneAs(_owner, "Copy");
                    break;
            }

            yield return WaitForSearch();
            MoveToScene(target, _owner);
            yield return null;
            Assert.AreEqual(target, GetEntry(_owner, guid).target);
            Assert.AreSame(target, holder.gameObjectRef.GameObject);
        }

        [UnityTest]
        public IEnumerator Objects_AreFollowed_OnceTheScanHasEnded()
        {
            GUID[] guids = CreateReferencedCrate(Change.MoveObject);
            GuidReferenceIndex.StartBackgroundScan(0);
            ReferencedObjects.ClearAll();
            yield return WaitForSearch();
            Assert.IsNotNull(GuidReferenceIndex.BackgroundScan, "Looking for referenced objects waited for the scan.");

            Assert.IsNotNull(GuidReferenceIndex.Current);
            yield return WaitForSearch();
            Apply(Change.MoveObject, InteractionMode.UserAction);
            yield return null;
            AssertReferencesResolve(guids, 3, "after the move");
        }

        [UnityTest]
        public IEnumerator UnreferencedObjects_GetNoEntries()
        {
            CreateReferencedCrate(Change.MoveObject);
            GameObject unreferenced = CreateGameObject(_targets, "Unreferenced");
            CreateGameObject(_targets, "Child").transform.SetParent(unreferenced.transform);
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            yield return WaitForSearch();

            CreatePrefabByDragging(unreferenced, "Unreferenced");
            yield return null;
            MoveToScene(unreferenced, _other);
            yield return null;
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_targets));
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_other));
        }

        /// <summary>
        ///     Unity gives the new component the fileID of the removed one, but a reference to the removed one must not
        ///     lead to it.
        /// </summary>
        [UnityTest]
        public IEnumerator ComponentOfAnotherType_WithTheSameFileId_IsntFollowed()
        {
            _targets = CreateScene("Targets");
            _other = CreateScene("Other", true);
            _crate = CreateGameObject(_targets, "Crate");
            Assert.IsTrue(EditorSceneManager.SaveScene(_targets));
            var removed = Undo.AddComponent<BoxCollider>(_crate);
            GUID guid = SaveReferenceAsset("A", removed);
            ulong fileId = GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(removed));

            Undo.DestroyObjectImmediate(removed);
            var other = Undo.AddComponent<SphereCollider>(_crate);
            yield return WaitForSearch();
            Assert.AreEqual(fileId, GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(other)), "Unity no longer reuses the fileID.");

            Apply(Change.MoveObject, InteractionMode.UserAction);
            yield return null;
            Assert.IsNull(GuidRegistryUtility.FindRegistry(_other));
            Assert.IsNull(GuidManager.ResolveGuid(guid));
        }
    }
}
