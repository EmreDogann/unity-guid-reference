using System.Collections.Generic;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Base class for tests that need saved scenes. Every scene and prefab a test makes lives in
    ///     <see cref="TempFolder" />. Each helper that stands for a user action records it in its own Undo group.
    /// </summary>
    /// <remarks>
    ///     The test runner starts in an untitled scene, where objects have no <see cref="GlobalObjectId" />.
    ///     Tests that touch GUIDs must call <see cref="CreateScene" /> first.
    /// </remarks>
    public abstract class GuidTestFixture
    {
        protected const string TempFolder = "Assets/__GuidTests";

        /// <summary>The counts of every delete warning since the test started.</summary>
        protected static readonly List<int> DeleteWarnings = new List<int>();

        /// <summary>The answer the delete warning gets: true to undo.</summary>
        protected static bool UndoOnDeleteWarning;

        [SetUp]
        public void SetUpTempFolder()
        {
            DeleteTempFolder();
            AssetDatabase.CreateFolder("Assets", "__GuidTests");

            // Unity gives a scene made at the same path the same asset GUID again.
            ReferencedObjects.Forget();

            // A background scan would change what waits, and how many passes run.
            Assert.IsNotNull(GuidReferenceIndex.Current);

            // A modal dialog would stop the test run.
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
            // Unload the test scenes before their files go. A single new scene replaces all open scenes
            // without asking to save them.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Undo.ClearAll();
            DeleteTempFolder();

            // Shows the dialog again.
            GuidDeleteWarning.Discard();
            GuidDeleteWarning.Ask = null;
        }

        private static void DeleteTempFolder()
        {
            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }

        /// <summary>A GUID no hash produces, as a version control merge can leave one.</summary>
        protected const string MergedGuidText = "00000000000000000000000000000abc";

        /// <summary>Creates a GUID for <paramref name="target" />, which must be allowed one.</summary>
        protected static GUID CreateGuid(Object target)
        {
            Assert.IsTrue(GuidUtility.TryCreateGuid(target, out GUID guid, out string reason), reason);
            return guid;
        }

        /// <summary>Assigns <paramref name="target" /> to the reference at <paramref name="path" />, as its field does.</summary>
        internal static GUID Assign(Object holder, string path, Object target)
        {
            using var serializedObject = new SerializedObject(holder);
            SerializedProperty property = serializedObject.FindProperty(path);
            Assert.IsTrue(GuidReferenceUtility.TryAssign(property, target, out string reason), reason);
            return GuidReferenceUtility.GetGuid(property);
        }

        /// <summary>
        ///     Saves a new asset with a reference to <paramref name="target" />, whose GUID only the asset then has.
        /// </summary>
        protected static GUID SaveReference(string name, Object target)
        {
            var asset = ScriptableObject.CreateInstance<GuidReferenceAsset>();
            AssetDatabase.CreateAsset(asset, AssetPath(name));
            GUID guid = Assign(asset, "reference", target);
            Assert.IsTrue(SceneObjects.TryGetScene(target, out Scene scene));
            DestroyRegistry(scene);
            AssetDatabase.SaveAssets();
            return guid;
        }

        internal static GUID Parse(string text)
        {
            return RuntimeTestData.Parse(text);
        }

        /// <summary>
        ///     Adds a second GUID for <paramref name="target" />, as a version control merge leaves one: an entry the
        ///     hash didn't make. It sorts below any hash.
        /// </summary>
        protected static GUID AddMergedGuid(Scene scene, Object target)
        {
            GUID merged = Parse(MergedGuidText);
            GuidRegistryUtility.Put(GuidRegistryUtility.GetOrCreateRegistry(scene), merged, target);
            return merged;
        }

        /// <summary>Appends an entry as a merge would, unsorted and unchecked.</summary>
        internal static void AddRaw(GuidRegistry registry, GUID guid, Object target)
        {
            registry.entries.Add(GuidRegistryUtility.CreateEntry(guid, target));
        }

        /// <summary>Adds an entry for <paramref name="guid" /> whose target is then destroyed.</summary>
        internal static void AddOrphan(GuidRegistry registry, GUID guid)
        {
            GameObject doomed = CreateGameObject(registry.gameObject.scene, "Doomed");
            GuidRegistryUtility.Put(registry, guid, doomed);
            Object.DestroyImmediate(doomed);
        }

        internal static GuidRegistry.Entry GetEntry(Scene scene, GUID guid)
        {
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            Assert.IsNotNull(registry, $"{scene.path} has no registry.");
            return registry.entries.Single(entry => entry.guid == guid.ToString());
        }

        /// <summary>Leaves the scene's GUIDs only in the references to them.</summary>
        internal static void DestroyRegistry(Scene scene)
        {
            Object.DestroyImmediate(GuidRegistryUtility.FindRegistry(scene).gameObject);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene));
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
        ///     Creates an empty scene and saves it to <see cref="TempFolder" />. The first scene of a test
        ///     replaces whatever is open; later ones open next to it.
        /// </summary>
        protected static Scene CreateScene(string name = "TestScene", bool additive = false)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                additive ? NewSceneMode.Additive : NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, ScenePath(name)), $"Could not save scene {name}.");
            return scene;
        }

        /// <summary>Creates a GameObject in <paramref name="scene" />, recorded for Undo like a user creation.</summary>
        protected static GameObject CreateGameObject(Scene scene, string name = "GameObject")
        {
            Undo.IncrementCurrentGroup();
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, scene);
            Undo.RegisterCreatedObjectUndo(go, $"Create {name}");
            return go;
        }

        /// <summary>
        ///     Saves every open scene, closes them all and opens them again from disk, keeping which scene is
        ///     active. Returns the reloaded copy of <paramref name="scene" />.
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
        ///     File &gt; Save As: writes <paramref name="scene" /> to a new file, and the open scene then refers
        ///     to that file. The original file stays as it was last saved.
        /// </summary>
        protected static string SaveSceneAs(Scene scene, string newName)
        {
            string newPath = ScenePath(newName);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, newPath, false), $"Could not save as {newPath}.");
            Assert.AreEqual(newPath, scene.path);
            return newPath;
        }

        /// <summary>Duplicates a scene file as the Project window does. The copy gets a new asset GUID.</summary>
        protected static string CopySceneFile(string scenePath, string newName)
        {
            string newPath = ScenePath(newName);
            Assert.IsTrue(AssetDatabase.CopyAsset(scenePath, newPath), $"Could not copy {scenePath}.");
            return newPath;
        }

        /// <summary>
        ///     Turns a scene GameObject into a prefab asset and connects it, as dragging it into the Project
        ///     window does. <paramref name="go" /> becomes an instance of the returned asset.
        /// </summary>
        protected static GameObject CreatePrefabByDragging(GameObject go, string name)
        {
            Undo.IncrementCurrentGroup();
            GameObject asset = PrefabUtility.SaveAsPrefabAssetAndConnect(go, PrefabPath(name), InteractionMode.UserAction);
            Assert.IsNotNull(asset, $"Could not create prefab {name}.");
            return asset;
        }

        /// <summary>Saves a hierarchy as a prefab asset without connecting it. The scene copy is destroyed.</summary>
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

        protected static void Unpack(GameObject instanceRoot, PrefabUnpackMode mode)
        {
            Undo.IncrementCurrentGroup();
            PrefabUtility.UnpackPrefabInstance(instanceRoot, mode, InteractionMode.UserAction);
        }

        /// <summary>Moves a root GameObject to another open scene, recorded for Undo.</summary>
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
