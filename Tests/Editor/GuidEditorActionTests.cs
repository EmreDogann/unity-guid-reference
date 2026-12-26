using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
    ///     Tests that GUIDs still resolve after common actions in the Editor, such as saving, undoing and assigning
    ///     across scenes. Prefab actions are tested in <see cref="GuidCreationTests" />, and moving objects between
    ///     scenes is tested in <see cref="GuidSceneMoveTests" />.
    /// </summary>
    public class GuidEditorActionTests : GuidTestFixture
    {
        public enum DeletedTarget
        {
            GameObject,
            BuiltInComponent,
            ScriptComponent
        }

        [Test]
        public void SevenKindsOfTarget_SurviveSaveAndReopen()
        {
            Scene scene = CreateScene();
            var crateRoot = new GameObject("Crate");
            var lid = new GameObject("Lid");
            lid.transform.SetParent(crateRoot.transform);
            lid.AddComponent<GuidReferenceHolder>();
            GameObject crate = InstantiatePrefab(CreatePrefabAsset(crateRoot, "Crate"), scene);
            GameObject plain = CreateGameObject(scene, "Plain");
            plain.AddComponent<BoxCollider>();
            plain.AddComponent<GuidReferenceHolder>();
            CreateGameObject(scene, "Inactive").SetActive(false);

            GUID[] guids = GetSevenTargets(scene).Select(CreateGuid).ToArray();
            scene = SaveAndReopen(scene);

            Object[] reopened = GetSevenTargets(scene);
            for (int i = 0; i < guids.Length; i++)
            {
                Assert.AreEqual(reopened[i], GuidManager.ResolveGuid(guids[i]), $"Target {i} ({reopened[i]}) was lost.");
            }
        }

        /// <summary>
        ///     Returns the root and a child of a prefab instance, a built-in component, two script components, a plain
        ///     GameObject and an inactive one.
        /// </summary>
        private static Object[] GetSevenTargets(Scene scene)
        {
            GameObject crate = FindRoot(scene, "Crate");
            GameObject lid = crate.transform.GetChild(0).gameObject;
            GameObject plain = FindRoot(scene, "Plain");
            return new Object[]
            {
                crate, lid, lid.GetComponent<GuidReferenceHolder>(), plain, plain.GetComponent<BoxCollider>(),
                plain.GetComponent<GuidReferenceHolder>(), FindRoot(scene, "Inactive")
            };
        }

        /// <summary>
        ///     The target's file is read-only here, because some version control systems keep files like that until they
        ///     are checked out.
        /// </summary>
        [Test]
        public void AssignAcrossTwoScenes_ChangesOnlyTheReferencingScene()
        {
            Scene owner = CreateScene("Owner");
            var holder = CreateGameObject(owner, "Holder").AddComponent<GuidReferenceHolder>();
            Scene targets = CreateScene("Targets", true);
            GameObject cube = CreateGameObject(targets, "Cube");
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            string ownerPath = owner.path;
            string path = targets.path;
            byte[] file = File.ReadAllBytes(path);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                Undo.IncrementCurrentGroup();
                GUID guid = AssignReference(holder, nameof(GuidReferenceHolder.gameObjectRef), cube);
                Assert.IsTrue(owner.isDirty, "The referencing scene isn't dirty.");
                Assert.IsFalse(targets.isDirty, "The target's scene is dirty.");
                Assert.IsNull(GuidRegistryUtility.FindRegistry(targets));

                Undo.PerformUndo();
                Assert.IsFalse(owner.isDirty, "Undo left the referencing scene dirty.");
                Undo.PerformRedo();
                Assert.IsFalse(targets.isDirty, "Undo or redo changed the target's scene.");

                Assert.IsTrue(EditorSceneManager.SaveScene(owner));
                owner = EditorSceneManager.OpenScene(ownerPath, OpenSceneMode.Single);
                targets = OpenAdditive(path);
                holder = FindRoot(owner, "Holder").GetComponent<GuidReferenceHolder>();
                Assert.AreSame(FindRoot(targets, "Cube"), holder.gameObjectRef.GameObject);
                Assert.AreEqual(guid, holder.gameObjectRef.Guid);
                CollectionAssert.AreEqual(file, File.ReadAllBytes(path));
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        [UnityTest]
        public IEnumerator DeletedTarget_ComesBackWithUndo([Values] DeletedTarget kind)
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene, "Target");
            Object target = kind switch
            {
                DeletedTarget.BuiltInComponent => go.AddComponent<BoxCollider>(),
                DeletedTarget.ScriptComponent => go.AddComponent<GuidReferenceHolder>(),
                _ => go
            };
            System.Type type = target.GetType();
            GUID guid = CreateGuid(target);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            Assert.AreEqual(guid, SaveReferenceAsset("A", target));

            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(target);
            yield return null;
            Assert.IsFalse(GuidManager.ResolveGuid(guid), "The deleted target still resolves.");

            Undo.PerformUndo();
            AssertResolvesToRestored(scene, guid, type, "after the undo");

            Undo.PerformRedo();
            Assert.IsFalse(GuidManager.ResolveGuid(guid), "The target still resolves after the redo.");

            Undo.PerformUndo();
            AssertResolvesToRestored(scene, guid, type, "after the second undo");

            yield return null;
            CollectionAssert.AreEqual(new[] { 1 }, DeleteWarnings, "Only the delete warns, not its undo and redo.");
        }

        private static void AssertResolvesToRestored(Scene scene, GUID guid, System.Type type, string when)
        {
            GameObject go = FindRoot(scene, "Target");
            Object restored = type == typeof(GameObject) ? go : go.GetComponent(type);
            Object resolved = GuidManager.ResolveGuid(guid);
            Assert.IsTrue(resolved, $"The GUID doesn't resolve {when}.");
            Assert.AreEqual(restored, resolved, $"The GUID resolves to the wrong object {when}.");
            CollectionAssert.AreEqual(new[] { guid }, GuidUtility.GetGuids(restored));
        }

        [UnityTest]
        public IEnumerator RemovedFromAnInstance_RevertLeavesAnOrphan_OnlyUndoRestoresIt([Values] bool child)
        {
            Scene scene = CreateScene();
            var crateRoot = new GameObject("Crate");
            new GameObject("Lid").transform.SetParent(crateRoot.transform);
            crateRoot.transform.GetChild(0).gameObject.AddComponent<BoxCollider>();
            GameObject crate = InstantiatePrefab(CreatePrefabAsset(crateRoot, "Crate"), scene);
            GUID guid = CreateGuid(GetLidTarget(crate, child));
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(GetLidTarget(crate, child));
            yield return null;
            RevertInstance(crate);
            yield return null;

            Object reverted = GetLidTarget(crate, child);
            Assert.IsTrue(reverted, "The revert didn't restore the target.");
            Assert.IsFalse(GetEntry(scene, guid).target, "The entry should stay an orphan after the revert.");
            Assert.IsFalse(GuidManager.ResolveGuid(guid), "The orphaned GUID resolves.");
            CollectionAssert.IsEmpty(GuidUtility.GetGuids(reverted), "The reverted object took the GUID by itself.");

            // The first undo takes back the revert, and the second one takes back the removal.
            Undo.PerformUndo();
            Undo.PerformUndo();
            Object restored = GetLidTarget(crate, child);
            Assert.IsTrue(GuidManager.ResolveGuid(guid), "Undo didn't bring the GUID back.");
            Assert.AreEqual(restored, GuidManager.ResolveGuid(guid));
        }

        private static Object GetLidTarget(GameObject crate, bool child)
        {
            Transform lid = crate.transform.Find("Lid");
            if (!lid)
            {
                return null;
            }

            return child ? lid.gameObject : lid.GetComponent<BoxCollider>();
        }

        [Test]
        public void RegistryFile_HasOneLinePerField()
        {
            Scene scene = CreateScene();
            GameObject plain = CreateGameObject(scene, "Plain");
            CreateGuid(plain);
            CreateGuid(plain.AddComponent<BoxCollider>());
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));

            string[] lines = File.ReadAllLines(scene.path);
            int start = System.Array.IndexOf(lines, "  entries:");
            Assert.GreaterOrEqual(start, 0, "The scene has no registry entries.");
            string[] entryLines = lines.Skip(start + 1).TakeWhile(line => line.StartsWith("  - ") || line.StartsWith("    ")).ToArray();

            Assert.AreEqual(6, entryLines.Length, string.Join("\n", entryLines));
            var expected = new[]
            {
                new Regex(@"^  - guid: [0-9a-f]{32}$"),
                new Regex(@"^    target: \{fileID: \d+\}$"),
                new Regex(@"^    cachedTarget: guidref/entry/[0-9a-f]{32}/[\w.]+/$")
            };
            for (int i = 0; i < entryLines.Length; i++)
            {
                StringAssert.IsMatch(expected[i % expected.Length].ToString(), entryLines[i]);
            }
        }
    }
}
