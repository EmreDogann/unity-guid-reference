using System.IO;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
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
            Assert.AreEqual(GuidHash.ComputeGuid(sceneGuid, fileId, 0), guid);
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

            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.IsTrue(GuidUtility.RemoveGuid(go, guid));
            Assert.IsTrue(scene.isDirty, "Remove");
        }

        [Test]
        public void Create_Twice_ReturnsSameGuid_InOneUndoStep()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);

            GUID first = CreateGuid(go);
            GUID second = CreateGuid(go);

            Assert.AreEqual(first, second);
            Assert.AreEqual(1, GuidRegistryUtility.FindRegistry(scene).entries.Count);
            Undo.PerformUndo();
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(go), "The second Create GUID added an Undo step.");
        }

        [Test]
        public void Create_Transform_IsTheGameObject()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);

            GUID guid = CreateGuid(go.transform);

            Assert.AreEqual(go, GuidRegistryUtility.FindRegistry(scene).entries[0].target);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));
        }

        [Test]
        public void Create_Component()
        {
            Scene scene = CreateScene();
            var collider = CreateGameObject(scene).AddComponent<BoxCollider>();

            GUID guid = CreateGuid(collider);

            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(collider, 0), guid);
            Assert.AreEqual(collider, GuidRegistryUtility.FindRegistry(scene).entries[0].target);
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(collider.gameObject));
        }

        /// <summary>
        ///     A copy that is made with Duplicate or Paste Component As New has no registry entry, so it has no GUID.
        /// </summary>
        [Test]
        public void Duplicate_HasNoGuid_UntilOneIsCreated()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            var collider = go.AddComponent<BoxCollider>();
            GUID guid = CreateGuid(go);
            GUID colliderGuid = CreateGuid(collider);

            Selection.activeGameObject = go;
            Unsupported.DuplicateGameObjectsUsingPasteboard();
            GameObject copy = Selection.activeGameObject;
            Assert.IsTrue(ComponentUtility.CopyComponent(collider) && ComponentUtility.PasteComponentAsNew(go));
            BoxCollider[] colliders = go.GetComponents<BoxCollider>();

            Assert.AreNotSame(go, copy, "Duplicate made no copy.");
            Assert.AreEqual(scene, copy.scene);
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(copy));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(copy.GetComponent<BoxCollider>()));
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(colliders[1]));
            Assert.AreEqual(2, GuidRegistryUtility.FindRegistry(scene).entries.Count);
            Assert.AreSame(go, GuidManager.ResolveGuid(guid));
            Assert.AreSame(collider, GuidManager.ResolveGuid(colliderGuid));

            GUID copyGuid = CreateGuid(copy);
            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(copy, 0), copyGuid, "The copy's own file ID gives its GUID.");
            Assert.AreNotEqual(guid, copyGuid);
        }

        [Test]
        public void Create_CollidingWithALiveEntry_UsesNextSalt()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GameObject other = CreateGameObject(scene, "Other");
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GUID hash = GuidUtility.ComputeDeterministicGuid(go, 0);
            Assert.AreEqual(GuidRegistryUtility.AddEntryResult.Added, GuidRegistryUtility.AddEntry(registry, hash, other));
            Assert.AreEqual(GuidRegistryUtility.AddEntryResult.AlreadyListed, GuidRegistryUtility.AddEntry(registry, hash, other));
            Assert.AreEqual(GuidRegistryUtility.AddEntryResult.Refused, GuidRegistryUtility.AddEntry(registry, hash, go));

            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(go, 1), CreateGuid(go));
            Assert.AreEqual(2, registry.entries.Count);
        }

        /// <summary>
        ///     The other object could have been moved there from the first scene, for example, and taken its GUID along.
        /// </summary>
        [Test]
        public void Compute_CollidingWithAnEntryInAnotherScene_UsesNextSalt()
        {
            Scene scene = CreateScene();
            Scene second = CreateScene("Second", true);
            GameObject go = CreateGameObject(scene);
            GUID hash = GuidUtility.ComputeDeterministicGuid(go, 0);
            GuidRegistryUtility.AddEntry(GuidRegistryUtility.GetOrCreateRegistry(second), hash, CreateGameObject(second, "Other"));

            Assert.IsTrue(GuidUtility.TryGetOrComputeGuid(go, out GUID guid, out string reason), reason);
            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(go, 1), guid);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene), "Computing a GUID changed the scene.");
        }

        /// <summary>
        ///     The new component has the fileID of the removed one, so its first GUID is the one that the reference to
        ///     the removed component still has.
        /// </summary>
        [Test]
        public void Compute_ForAReplacedComponent_UsesNextSalt_IfAReferenceStillHasItsGuid()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Door");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            var removed = Undo.AddComponent<BoxCollider>(go);
            GUID guid = SaveReferenceAsset("A", removed);
            Undo.DestroyObjectImmediate(removed);

            var added = Undo.AddComponent<SphereCollider>(go);
            Assert.AreEqual(guid, GuidUtility.ComputeDeterministicGuid(added, 0), "Unity gave the new component another fileID.");
            GUID addedGuid = SaveReferenceAsset("B", added);
            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(added, 1), addedGuid);
            Assert.AreSame(added, GuidManager.ResolveGuid(addedGuid));
            Assert.IsNull(GuidManager.ResolveGuid(guid), "The reference to the removed component leads to the new one.");
        }

        /// <summary>
        ///     With salt 1, the GUID for salt 0 is already used by a live object, so the orphan has the next one.
        /// </summary>
        [Test]
        public void Create_HashHeldByAnOrphan_TakesTheOrphanBack([Values(0u, 1u)] uint salt)
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Kept");
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            if (salt == 1)
            {
                GuidRegistryUtility.AddEntry(registry, GuidUtility.ComputeDeterministicGuid(go, 0), CreateGameObject(scene, "Other"));
            }

            GUID hash = GuidUtility.ComputeDeterministicGuid(go, salt);
            AddOrphanEntry(registry, hash);

            Assert.AreEqual(hash, CreateGuid(go));
            Assert.AreEqual((int)salt + 1, registry.entries.Count, "Create GUID added an entry.");
            Assert.AreEqual(go, GetEntry(scene, hash).target);

            Undo.PerformUndo();
            Assert.IsFalse(GetEntry(scene, hash).target, "Undo leaves the entry an orphan again.");
            Assert.IsFalse(GuidManager.IsRegistered(hash));
        }

        /// <summary>
        ///     When a component is removed and another one is added to the same GameObject, Unity gives the new
        ///     component the fileID of the removed one.
        /// </summary>
        [Test]
        public void Create_ForAReplacedComponent_TakesItsGuidBack_OnlyWithTheSameType([Values] bool sameType,
            [Values] bool onPrefabInstance, [Values] bool reopen)
        {
            Scene scene = CreateScene();
            GameObject go = onPrefabInstance
                ? InstantiatePrefab(CreatePrefabAsset(new GameObject("Door"), "Door"), scene)
                : CreateGameObject(scene, "Door");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            var removed = Undo.AddComponent<BoxCollider>(go);
            GUID guid = CreateGuid(removed);
            Undo.DestroyObjectImmediate(removed);
            if (reopen)
            {
                scene = SaveAndReopen(scene);
                go = FindRoot(scene, "Door");
            }

            Collider added = sameType ? Undo.AddComponent<BoxCollider>(go) : Undo.AddComponent<SphereCollider>(go);
            Assert.AreEqual(guid, GuidUtility.ComputeDeterministicGuid(added, 0), "Unity gave the new component another fileID.");
            GUID addedGuid = CreateGuid(added);

            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(added, sameType ? 0u : 1u), addedGuid);
            scene = SaveAndReopen(scene);
            added = FindRoot(scene, "Door").GetComponent<Collider>();
            Assert.AreEqual(added, GuidManager.ResolveGuid(addedGuid));
            Assert.AreEqual(sameType ? added : null, GuidManager.ResolveGuid(guid));
            StringAssert.Contains(typeof(BoxCollider).FullName, GetEntry(scene, guid).cachedTarget, "The removed one's entry changed.");
        }

        [Test]
        public void Main_IsTheLowestGuid()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GUID first = CreateGuid(go);
            GUID highest = ParseGuid("ffffffffffffffffffffffffffffffff");
            GuidRegistryUtility.AddEntry(GuidRegistryUtility.FindRegistry(scene), highest, go);
            AssertMainGuid(go, first, "A higher GUID took main.");

            GUID merged = AddMergedGuid(scene, go);
            Assert.AreEqual(3, GuidUtility.GetGuids(go).Count);
            AssertMainGuid(go, merged, "A lower GUID didn't take main.");
            Assert.AreEqual(merged, CreateGuid(go), "Create GUID gives back the main GUID.");

            Assert.IsTrue(GuidUtility.RemoveGuid(go, highest));
            AssertMainGuid(go, merged, "Removing a higher GUID changed main.");

            Assert.IsTrue(GuidUtility.RemoveGuid(go, merged));
            AssertMainGuid(go, first, "Removing main didn't make the lowest remaining GUID main.");
        }

        [Test]
        public void Main_IsTheLowestEvenWhenEntriesAreOutOfOrder()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);
            GUID high = ParseGuid("f0000000000000000000000000000001");
            GUID low = ParseGuid("10000000000000000000000000000002");

            // After a merge, the entries can be unsorted until the scene is repaired.
            AddEntryUnchecked(registry, high, go);
            AddEntryUnchecked(registry, low, go);
            GuidLookup.RefreshRegistries(new[] { registry });

            Assert.IsTrue(GuidUtility.TryGetMainGuid(go, out GUID main));
            Assert.AreEqual(low, main);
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

            AssertCreationRefused(go, GuidUtility.UntitledSceneMessage, scene);
        }

        [Test]
        public void Refuse_TargetsThatCantHaveAGuid()
        {
            Scene scene = CreateScene();
            GameObject dontSave = CreateGameObject(scene);
            dontSave.hideFlags = HideFlags.DontSave;
            var notInScene = ScriptableObject.CreateInstance<ScriptableObject>();
            try
            {
                AssertCreationRefused(CreatePrefabAsset(new GameObject("Asset"), "Asset"), GuidUtility.AssetMessage, scene);
                AssertCreationRefused(dontSave, GuidUtility.DontSaveMessage, scene);
                AssertCreationRefused(notInScene, GuidUtility.UnsupportedMessage, scene);
                AssertCreationRefused(null, GuidUtility.UnsupportedMessage, scene);
            }
            finally
            {
                Object.DestroyImmediate(notInScene);
            }
        }

        [Test]
        public void Refuse_PrefabStage()
        {
            Scene scene = CreateScene();
            CreatePrefabAsset(new GameObject("Staged"), "Staged");

            PrefabStage stage = PrefabStageUtility.OpenPrefab(PrefabPath("Staged"));
            try
            {
                AssertCreationRefused(stage.prefabContentsRoot, GuidUtility.PrefabStageMessage, stage.scene);
            }
            finally
            {
                StageUtility.GoToMainStage();
            }

            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene));
        }

        [Test]
        public void Refuse_Registry()
        {
            Scene scene = CreateScene();
            GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(scene);

            Assert.IsFalse(GuidUtility.TryGetOrComputeGuid(registry, out _, out string reason));
            Assert.AreEqual(GuidUtility.RegistryMessage, reason);
            Assert.IsFalse(GuidUtility.TryGetOrComputeGuid(registry.gameObject, out _, out reason));
            Assert.AreEqual(GuidUtility.RegistryMessage, reason);
            Assert.AreEqual(0, registry.entries.Count);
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
                    UnpackInstance(crate, PrefabUnpackMode.Completely);
                    break;
            }

            scene = SaveAndReopen(scene);
            crate = FindRoot(scene, "Crate");
            instanceLid = crate.transform.GetChild(0);

            CollectionAssert.AreEqual(new[] { crateGuid }, GuidUtility.GetGuids(crate));
            CollectionAssert.AreEqual(new[] { lidGuid }, GuidUtility.GetGuids(instanceLid.gameObject));
            CollectionAssert.AreEqual(new[] { colliderGuid }, GuidUtility.GetGuids(instanceLid.GetComponent<BoxCollider>()));

            // The normalised fileID doesn't change when a prefab instance is unpacked, so the computed GUID is still
            // the same.
            Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(instanceLid.gameObject, 0), lidGuid);
            AssertNoGuidData(PrefabPath("Crate"), crateGuid, lidGuid, colliderGuid);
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

            // This stands for a second person who creates GUIDs in the same scene file, but in another order.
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
        public void PrefabFile_HasNoGuidData_AfterCreatePrefab()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Dragged");
            GUID guid = CreateGuid(go);

            CreatePrefabByDragging(go, "Dragged");

            AssertNoGuidData(PrefabPath("Dragged"), guid);
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(go));
        }

        private static void AssertMainGuid(Object target, GUID expected, string message)
        {
            Assert.IsTrue(GuidUtility.TryGetMainGuid(target, out GUID main), message);
            Assert.AreEqual(expected, main, message);
        }

        private static void AssertCreationRefused(Object target, string message, Scene scene)
        {
            Assert.IsFalse(GuidUtility.TryGetOrComputeGuid(target, out _, out string reason));
            Assert.AreEqual(message, reason);
            Assert.IsNull(GuidRegistryUtility.FindRegistry(scene), "A refused GUID must write nothing.");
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

        /// <summary>
        ///     Returns the text of the registry's entries in the scene file, from "entries:" to the next object.
        /// </summary>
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
