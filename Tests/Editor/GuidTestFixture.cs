using System.Collections.Generic;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     This is the base class for tests that need saved scenes and prefabs, which are created in
    ///     <see cref="TempFolder" />. The test runner starts in an untitled scene, where objects have no
    ///     <see cref="GlobalObjectId" />, so tests that need GUIDs must call <see cref="CreateScene" /> first.
    /// </summary>
    public abstract class GuidTestFixture
    {
        protected const string TempFolder = "Assets/__GuidTests";

        /// <summary>Contains the number of deleted objects for each warning that was shown during the test.</summary>
        [NoAutoStaticsCleanup]
        protected static readonly List<int> DeleteWarnings = new List<int>();

        /// <summary>Set this to true to undo the deletion when the warning is shown.</summary>
        [NoAutoStaticsCleanup]
        protected static bool UndoOnDeleteWarning;

        [SetUp]
        public void SetUpTempFolder()
        {
            DeleteTempFolder();
            AssetDatabase.CreateFolder("Assets", "__GuidTests");

            // Unity gives a new scene the same asset GUID as an earlier one at the same path, so the results of earlier
            // tests have to be cleared.
            ReferencedObjects.ClearAll();

            // A background scan could still be running. It has to finish first, because it would change which lookups
            // wait and how often scenes are searched.
            Assert.IsNotNull(GuidReferenceIndex.Current);

            // The warning is answered here, because a modal dialog would stop the test run.
            DeleteWarnings.Clear();
            UndoOnDeleteWarning = false;
            GuidDeleteWarning.Ask = count =>
            {
                DeleteWarnings.Add(count);
                return UndoOnDeleteWarning;
            };
        }

        [TearDown]
        public void TearDownTempFolder()
        {
            // The test scenes must be closed before their files are deleted. Opening a single new scene closes them
            // without asking to save.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Undo.ClearAll();
            DeleteTempFolder();

            // From now on, the real dialog is shown again.
            GuidDeleteWarning.DiscardQueuedWarning();
            GuidDeleteWarning.Ask = null;
        }

        private static void DeleteTempFolder()
        {
            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }

        /// <summary>
        ///     This GUID isn't computed from an object. A version control merge can leave GUIDs that don't match their
        ///     object anymore.
        /// </summary>
        protected const string MergedGuidText = "00000000000000000000000000000abc";

        /// <summary>
        ///     Lists the target's GUID in its scene's registry, which is also what happens when a reference in the same
        ///     scene is assigned.
        /// </summary>
        protected static GUID CreateGuid(Object target)
        {
            Assert.IsTrue(GuidUtility.TryGetOrComputeGuid(target, out GUID guid, out string reason), reason);
            GuidUtility.AddGuidToRegistry(target, guid);
            return guid;
        }

        /// <summary>
        ///     Assigns the target to the reference at the property path, in the same way as the field in the Inspector.
        /// </summary>
        internal static GUID AssignReference(Object holder, string path, Object target)
        {
            using var serializedObject = new SerializedObject(holder);
            SerializedProperty property = serializedObject.FindProperty(path);
            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(property, target, out string reason), reason);
            return GuidReferenceUtility.GetGuid(property);
        }

        /// <summary>
        ///     Saves a new asset with a reference to the target. Only this asset has the target's GUID, because
        ///     assigning doesn't change the target's scene.
        /// </summary>
        protected static GUID SaveReferenceAsset(string name, Object target)
        {
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, AssetPath(name));
            GUID guid = AssignReference(asset, "reference", target);
            AssetDatabase.SaveAssets();
            return guid;
        }

        internal static GUID ParseGuid(string text)
        {
            return RuntimeTestData.ParseGuid(text);
        }

        /// <summary>
        ///     Adds a registry without repairing it, because the repair would merge it into the scene's first registry.
        /// </summary>
        protected static void AddUnrepairedRegistry(Scene scene, GUID guid, GameObject target)
        {
            System.Func<GuidRegistry, bool> repair = GuidRegistry.EditorRepair;
            GuidRegistry.EditorRepair = _ => false;
            try
            {
                var go = new GameObject(GuidRegistry.ObjectName);
                SceneManager.MoveGameObjectToScene(go, scene);
                var registry = go.AddComponent<GuidRegistry>();
                registry.sceneGuid = AssetDatabase.AssetPathToGUID(scene.path);
                AddEntryUnchecked(registry, guid, target);
            }
            finally
            {
                GuidRegistry.EditorRepair = repair;
            }
        }

        /// <summary>
        ///     Adds a second GUID for the target, which wasn't computed from the object. A merge can leave such an
        ///     entry, and this GUID is lower than any computed one, so it becomes the main GUID.
        /// </summary>
        protected static GUID AddMergedGuid(Scene scene, Object target)
        {
            GUID merged = ParseGuid(MergedGuidText);
            GuidRegistryUtility.AddEntry(GuidRegistryUtility.GetOrCreateRegistry(scene), merged, target);
            return merged;
        }

        /// <summary>
        ///     Appends an entry without sorting or checking it, which is what a merge can leave in the scene file.
        /// </summary>
        internal static void AddEntryUnchecked(GuidRegistry registry, GUID guid, Object target)
        {
            registry.entries.Add(GuidRegistryUtility.CreateEntry(guid, target));
        }

        internal static void AddOrphanEntry(GuidRegistry registry, GUID guid)
        {
            GameObject doomed = CreateGameObject(registry.gameObject.scene, "Doomed");
            GuidRegistryUtility.AddEntry(registry, guid, doomed);
            Object.DestroyImmediate(doomed);
        }

        internal static GuidRegistry.Entry GetEntry(Scene scene, GUID guid)
        {
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            Assert.IsNotNull(registry, $"{scene.path} has no registry.");
            return registry.entries.Single(entry => entry.guid == guid.ToString());
        }

        protected static GameObject FindRoot(Scene scene, string name)
        {
            GameObject go = scene.GetRootGameObjects().FirstOrDefault(root => root.name == name);
            Assert.IsNotNull(go, $"{scene.path} has no root object {name}.");
            return go;
        }

        protected static string ScenePath(string name)
        {
            return $"{TempFolder}/{name}.unity";
        }

        protected static string AssetPath(string name)
        {
            return $"{TempFolder}/{name}.asset";
        }

        protected static string PrefabPath(string name)
        {
            return $"{TempFolder}/{name}.prefab";
        }

        /// <summary>
        ///     Creates an empty scene and saves it in <see cref="TempFolder" />. The scene replaces the open scenes
        ///     unless <paramref name="additive" /> is true.
        /// </summary>
        protected static Scene CreateScene(string name = "TestScene", bool additive = false)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                additive ? NewSceneMode.Additive : NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, ScenePath(name)), $"Could not save scene {name}.");
            return scene;
        }

        protected static GameObject CreateGameObject(Scene scene, string name = "GameObject")
        {
            Undo.IncrementCurrentGroup();
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, scene);
            Undo.RegisterCreatedObjectUndo(go, $"Create {name}");
            return go;
        }

        /// <summary>
        ///     Saves all open scenes and opens them again from disk. Returns the reopened version of
        ///     <paramref name="scene" />.
        /// </summary>
        protected static Scene SaveAndReopen(Scene scene)
        {
            string path = scene.path;
            Assert.IsFalse(string.IsNullOrEmpty(path), "Only saved scenes can be reopened.");

            Assert.IsTrue(EditorSceneManager.SaveOpenScenes(), "Could not save the open scenes.");
            SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.RestoreSceneManagerSetup(setup);

            Scene reopened = SceneManager.GetSceneByPath(path);
            Assert.IsTrue(reopened.IsValid() && reopened.isLoaded, $"Scene {path} did not reopen.");
            return reopened;
        }

        /// <summary>
        ///     Does the same as File &gt; Save As, so the open scene belongs to the new file afterwards. The original
        ///     file stays as it was last saved.
        /// </summary>
        protected static string SaveSceneAs(Scene scene, string newName)
        {
            string newPath = ScenePath(newName);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, newPath, false), $"Could not save as {newPath}.");
            Assert.AreEqual(newPath, scene.path);
            return newPath;
        }

        /// <summary>
        ///     Duplicates a scene file in the same way as the Project window, which gives the copy a new asset GUID.
        /// </summary>
        protected static string CopySceneFile(string scenePath, string newName)
        {
            string newPath = ScenePath(newName);
            Assert.IsTrue(AssetDatabase.CopyAsset(scenePath, newPath), $"Could not copy {scenePath}.");
            return newPath;
        }

        /// <summary>
        ///     Creates a prefab in the same way as dragging a GameObject into the Project window, so the GameObject
        ///     becomes an instance of the new prefab.
        /// </summary>
        protected static GameObject CreatePrefabByDragging(GameObject go, string name)
        {
            Undo.IncrementCurrentGroup();
            GameObject asset = PrefabUtility.SaveAsPrefabAssetAndConnect(go, PrefabPath(name), InteractionMode.UserAction);
            Assert.IsNotNull(asset, $"Could not create prefab {name}.");
            return asset;
        }

        /// <summary>
        ///     Saves a hierarchy as a prefab and destroys the original, so no instance is left in the scene.
        /// </summary>
        protected static GameObject CreatePrefabAsset(GameObject root, string name)
        {
            GameObject asset = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath(name));
            Assert.IsNotNull(asset, $"Could not create prefab {name}.");
            Object.DestroyImmediate(root);
            return asset;
        }

        protected static GameObject InstantiatePrefab(GameObject prefabAsset, Scene scene)
        {
            Undo.IncrementCurrentGroup();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefabAsset, scene);
            Undo.RegisterCreatedObjectUndo(instance, $"Instantiate {prefabAsset.name}");
            return instance;
        }

        protected static void RevertInstance(GameObject instanceRoot)
        {
            Undo.IncrementCurrentGroup();
            PrefabUtility.RevertPrefabInstance(instanceRoot, InteractionMode.UserAction);
        }

        protected static void ApplyInstance(GameObject instanceRoot)
        {
            Undo.IncrementCurrentGroup();
            PrefabUtility.ApplyPrefabInstance(instanceRoot, InteractionMode.UserAction);
        }

        protected static void UnpackInstance(GameObject instanceRoot, PrefabUnpackMode mode)
        {
            Undo.IncrementCurrentGroup();
            PrefabUtility.UnpackPrefabInstance(instanceRoot, mode, InteractionMode.UserAction);
        }

        protected static void MoveToScene(GameObject root, Scene scene)
        {
            Assert.IsNull(root.transform.parent, "Only root GameObjects can move between scenes.");
            Undo.IncrementCurrentGroup();
            Undo.MoveGameObjectToScene(root, scene, $"Move {root.name}");
        }

        protected static Scene OpenAdditive(string scenePath)
        {
            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            Assert.IsTrue(scene.isLoaded, $"Could not open {scenePath}.");
            return scene;
        }

        protected static void CloseScene(Scene scene)
        {
            Assert.IsTrue(EditorSceneManager.CloseScene(scene, true), $"Could not close {scene.path}.");
        }
    }
}
