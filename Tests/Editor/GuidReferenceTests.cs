using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Tests assigning GUID references in the Editor, both with <see cref="GuidReferenceUtility" /> and with the
    ///     field in the Inspector. It also tests that a copied scene loses its references to the original scene's
    ///     GUIDs.
    /// </summary>
    public class GuidReferenceTests : GuidTestFixture
    {
        private Scene _owner;
        private Scene _targets;
        private GuidReferenceHolder _holder;
        private GameObject _cube;
        private BoxCollider _collider;

        [SetUp]
        public void SetUpScenes()
        {
            _owner = CreateScene("Owner");
            _holder = CreateGameObject(_owner, "Holder").AddComponent<GuidReferenceHolder>();
            _targets = CreateScene("Targets", true);
            _cube = CreateGameObject(_targets, "Cube");
            _collider = _cube.AddComponent<BoxCollider>();
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());
            Undo.ClearAll();
        }

        private SerializedProperty FindHolderProperty(string path)
        {
            SerializedProperty property = new SerializedObject(_holder).FindProperty(path);
            Assert.IsNotNull(property, $"The holder has no property {path}.");
            return property;
        }

        [Test]
        public void Assign_ObjectWithGuids_StoresItsMainGuid_AndTheDisplayCache()
        {
            CreateGuid(_cube);
            GUID main = AddMergedGuid(_targets, _cube);
            SerializedProperty property = FindHolderProperty(nameof(GuidReferenceHolder.gameObjectRef));

            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(property, _cube, out string reason), reason);

            Assert.AreEqual(main, _holder.gameObjectRef.Guid, "New references use the lowest GUID.");
            Assert.AreEqual("Cube", GuidReferenceUtility.GetCachedName(property));
            Assert.AreEqual(_targets.path, GuidReferenceUtility.GetCachedScenePath(property));
            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject, "The reference doesn't resolve in the Editor.");
            Assert.AreEqual(main, new GuidReference(_cube).Guid, "A reference built in code uses the main GUID too.");

            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(property, null, out reason), reason);
            Assert.IsFalse(_holder.gameObjectRef.HasGuid);
            Assert.IsEmpty(GuidReferenceUtility.GetCachedName(property));
            Assert.IsNull(GuidReferenceUtility.GetCachedScenePath(property));
        }

        [Test]
        public void SettingTheGuidInCode_ForgetsTheOldTarget()
        {
            SerializedProperty property = FindHolderProperty(nameof(GuidReferenceHolder.gameObjectRef));
            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(property, _cube, out string reason), reason);

            _holder.gameObjectRef.Guid = _holder.gameObjectRef.Guid;
            property.serializedObject.Update();
            Assert.AreEqual("Cube", GuidReferenceUtility.GetCachedName(property), "The same GUID still has the same target.");

            _holder.gameObjectRef.Guid = CreateGuid(_collider);
            property.serializedObject.Update();
            Assert.IsEmpty(GuidReferenceUtility.GetCachedName(property));
            Assert.IsNull(GuidReferenceUtility.GetCachedScenePath(property));
        }

        /// <summary>
        ///     The lowest GUID that the registry lists for the object resolves to an object in another scene, so it
        ///     can't be the main GUID.
        /// </summary>
        [Test]
        public void MainGuid_IsTheSameInTheEditorAndInCode_WhenTheLowestResolvesElsewhere()
        {
            AddMergedGuid(_owner, _holder.gameObject);
            AddMergedGuid(_targets, _cube);
            GUID main = CreateGuid(_cube);
            GuidRegistryUtility.AddEntry(GuidRegistryUtility.FindRegistry(_targets),
                ParseGuid("ffffffffffffffffffffffffffffffff"), _cube);

            Assert.IsTrue(GuidUtility.TryGetMainGuid(_cube, out GUID inEditor));
            Assert.AreEqual(main, inEditor);
            Assert.AreEqual(main, new GuidReference(_cube).Guid);
            Assert.AreEqual(main, new GuidReference<Transform>(_cube.transform).Guid);
        }

        [Test]
        public void Assign_ObjectWithoutGuid_ComputesIt_InOneUndoStep([Values] bool inSameScene)
        {
            BoxCollider target = inSameScene ? _holder.gameObject.AddComponent<BoxCollider>() : _collider;
            SerializedProperty property = FindHolderProperty(nameof(GuidReferenceHolder.colliderRef));
            Undo.IncrementCurrentGroup();

            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(property, target, out string reason), reason);
            Assert.IsTrue(GuidUtility.TryGetMainGuid(target, out GUID guid));
            Assert.AreEqual(guid, _holder.colliderRef.Guid);
            Assert.AreSame(target, _holder.colliderRef.Component);
            Assert.AreEqual(inSameScene, GuidLookup.HasRegisteredGuid(target), "Only a reference in the same scene needs an entry.");

            Undo.PerformUndo();
            Assert.IsFalse(_holder.colliderRef.HasGuid, "One undo leaves the reference set.");
            Assert.IsFalse(GuidLookup.HasRegisteredGuid(target), "One undo leaves the entry.");

            Undo.PerformRedo();
            Assert.AreEqual(guid, _holder.colliderRef.Guid);
            Assert.AreSame(target, _holder.colliderRef.Component);
        }

        /// <summary>
        ///     Once the assigned references are gone, the ones that were made in code can only be found by the target
        ///     that they store.
        /// </summary>
        [Test]
        public void ReferenceMadeInCode_StoresItsTarget()
        {
            GUID cubeGuid = AssignReference(_holder, "gameObjectRef", _cube);
            GUID colliderGuid = AssignReference(_holder, "colliderRef", _collider);
            _holder.array = new[] { new GuidReference(_cube) };
            _holder.list = new List<GuidReference<BoxCollider>> { new GuidReference<BoxCollider>(_collider) };
            foreach ((string assigned, string made) in new[] { ("gameObjectRef", "array.Array.data[0]"), ("colliderRef", "list.Array.data[0]") })
            {
                SerializedProperty expected = FindHolderProperty(assigned);
                SerializedProperty actual = FindHolderProperty(made);
                Assert.AreEqual(GuidReferenceUtility.GetCachedTarget(expected), GuidReferenceUtility.GetCachedTarget(actual));
                Assert.AreEqual(GuidReferenceUtility.GetCachedName(expected), GuidReferenceUtility.GetCachedName(actual));
            }

            AssignReference(_holder, "gameObjectRef", null);
            AssignReference(_holder, "colliderRef", null);
            Assert.IsTrue(EditorSceneManager.SaveScene(_owner));
            ReferencedObjects.ClearAll();
            Assert.AreSame(_cube, GuidManager.ResolveGuid(cubeGuid));
            Assert.AreSame(_collider, GuidManager.ResolveGuid(colliderGuid));
        }

        [Test]
        public void Assign_Asset_IsRefused()
        {
            GameObject prefab = CreatePrefabAsset(new GameObject("Prefab"), "Prefab");
            SerializedProperty property = FindHolderProperty(nameof(GuidReferenceHolder.gameObjectRef));

            Assert.IsFalse(GuidReferenceUtility.TryAssignTarget(property, prefab, out string reason));
            Assert.AreEqual(GuidUtility.AssetMessage, reason);
            Assert.IsFalse(_holder.gameObjectRef.HasGuid);
        }

        [Test]
        public void ArraysAndLists_WriteToTheRightElement()
        {
            _holder.array = new[] { new GuidReference(), new GuidReference(), new GuidReference() };
            _holder.list = new List<GuidReference<BoxCollider>> { new GuidReference<BoxCollider>(), new GuidReference<BoxCollider>() };
            GUID cubeGuid = CreateGuid(_cube);
            GUID colliderGuid = CreateGuid(_collider);

            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(FindHolderProperty("array.Array.data[1]"), _cube, out string reason), reason);
            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(FindHolderProperty("list.Array.data[0]"), _collider, out reason), reason);

            CollectionAssert.AreEqual(new[] { default, cubeGuid, default }, _holder.array.Select(r => r.Guid));
            CollectionAssert.AreEqual(new[] { colliderGuid, default }, _holder.list.Select(r => r.Guid));
            Assert.AreEqual(typeof(BoxCollider), GuidReferenceUtility.GetTargetType(FindHolderProperty("list.Array.data[0]")));
            Assert.AreEqual(typeof(BoxCollider), GuidReferenceUtility.GetTargetType(FindHolderProperty(nameof(GuidReferenceHolder.subclassRef))));
        }

        [UnityTest]
        public IEnumerator Inspector_DrawsEveryReference_AndEachFieldWritesItsOwnElement()
        {
            _holder.array = new[] { new GuidReference(), new GuidReference() };
            _holder.list = new List<GuidReference<BoxCollider>> { new GuidReference<BoxCollider>(), new GuidReference<BoxCollider>() };
            GUID colliderGuid = CreateGuid(_collider);

            List<GuidReferenceField> fields = null;
            yield return ShowInspector(found => fields = found);
            try
            {
                CollectionAssert.AreEquivalent(
                    new[] { "gameObjectRef", "colliderRef", "array.Array.data[0]", "array.Array.data[1]", "list.Array.data[0]", "list.Array.data[1]", "subclassRef" },
                    fields.Select(f => f.Path));
                Assert.AreEqual(typeof(GameObject), fields.Single(f => f.Path == "array.Array.data[1]").TargetType);
                Assert.AreEqual(typeof(BoxCollider), fields.Single(f => f.Path == "list.Array.data[1]").TargetType);
                Assert.AreEqual(typeof(BoxCollider), fields.Single(f => f.Path == "subclassRef").TargetType);

                fields.Single(f => f.Path == "list.Array.data[1]").SetValueAndAssign(_collider);

                CollectionAssert.AreEqual(new[] { default, colliderGuid }, _holder.list.Select(r => r.Guid));
                Assert.IsFalse(_holder.subclassRef.HasGuid);
            }
            finally
            {
                CloseWindows();
            }
        }

        [UnityTest]
        public IEnumerator Field_ShowsARefusal_AndAnUnloadedTarget()
        {
            GameObject prefab = CreatePrefabAsset(new GameObject("Prefab"), "Prefab");
            List<GuidReferenceField> fields = null;
            yield return ShowInspector(found => fields = found);
            try
            {
                GuidReferenceField field = fields.Single(f => f.Path == "gameObjectRef");
                field.SetValueAndAssign(prefab);
                Assert.IsFalse(_holder.gameObjectRef.HasGuid);
                Assert.IsNull(field.Field.value);
                Assert.AreEqual(GuidUtility.AssetMessage, field.ErrorMessage);

                field.SetValueAndAssign(_cube);
                Assert.IsTrue(_holder.gameObjectRef.HasGuid);
                Assert.AreSame(_cube, field.Field.value);
                Assert.IsNull(field.ErrorMessage);

                CloseScene(_targets);
                yield return null;
                yield return null;

                Assert.IsNull(field.Field.value);
                StringAssert.Contains("Cube (in Targets, not loaded)", field.Field.Q<Label>(className: "unity-object-field-display__label").text);
            }
            finally
            {
                CloseWindows();
            }
        }

        [UnityTest]
        public IEnumerator CopiedScene_ClearsReferencesToItsOwnGuids_AndKeepsOthers()
        {
            GameObject local = CreateGameObject(_owner, "Local");
            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(FindHolderProperty(nameof(GuidReferenceHolder.gameObjectRef)), local, out string reason), reason);
            Assert.IsTrue(GuidReferenceUtility.TryAssignTarget(FindHolderProperty(nameof(GuidReferenceHolder.colliderRef)), _collider, out reason), reason);
            _holder.array = new[] { new GuidReference(_holder.gameObjectRef.Guid) };
            GUID localGuid = _holder.gameObjectRef.Guid;
            GUID colliderGuid = _holder.colliderRef.Guid;
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            string copyPath = CopySceneFile(_owner.path, "OwnerCopy");
            Scene copy = EditorSceneManager.OpenScene(copyPath, OpenSceneMode.Single);
            yield return null;
            yield return null;

            var copyHolder = FindRoot(copy, "Holder").GetComponent<GuidReferenceHolder>();
            Assert.IsFalse(copyHolder.gameObjectRef.HasGuid, "The copy still references the original's GUID.");
            Assert.IsFalse(copyHolder.array[0].HasGuid, "A reference in an array kept the original's GUID.");
            Assert.AreEqual(colliderGuid, copyHolder.colliderRef.Guid, "A reference into another scene was cleared.");

            Scene original = EditorSceneManager.OpenScene(ScenePath("Owner"), OpenSceneMode.Single);
            Assert.AreEqual(localGuid, FindRoot(original, "Holder").GetComponent<GuidReferenceHolder>().gameObjectRef.Guid);
        }

        [UnityTest]
        public IEnumerator CopiedScene_ClearsNestedReferences()
        {
            GUID guid = CreateGuid(CreateGameObject(_owner, "Local"));
            GuidReference New() => new GuidReference(guid);
            var holder = CreateGameObject(_owner, "Nested").AddComponent<NestedReferenceHolder>();
            holder.guid = guid.ToString();
            holder.array = new[] { New(), New() };
            holder.list = new List<GuidReference> { New() };
            holder.nested.reference = New();
            holder.nestedList = new List<NestedReferenceHolder.Nested> { new NestedReferenceHolder.Nested { reference = New() } };

            // These two nodes refer to each other, which makes a cycle.
            holder.node = new NestedReferenceHolder.Node { reference = New(), next = new NestedReferenceHolder.Node { reference = New() } };
            holder.node.next.next = holder.node;
            EditorSceneManager.MarkSceneDirty(_owner);
            Assert.IsTrue(EditorSceneManager.SaveOpenScenes());

            Scene copy = EditorSceneManager.OpenScene(CopySceneFile(_owner.path, "OwnerCopy"), OpenSceneMode.Single);
            holder = FindRoot(copy, "Nested").GetComponent<NestedReferenceHolder>();
            Assert.IsTrue(holder.node.next.reference.HasGuid, "The references weren't saved.");
            yield return null;
            yield return null;

            Assert.IsFalse(holder.array.Any(r => r.HasGuid), "array");
            Assert.IsFalse(holder.list[0].HasGuid, "list");
            Assert.IsFalse(holder.nested.reference.HasGuid, "nested class");
            Assert.IsFalse(holder.nestedList[0].reference.HasGuid, "list of nested classes");
            Assert.IsFalse(holder.node.reference.HasGuid, "managed reference");
            Assert.IsFalse(holder.node.next.reference.HasGuid, "managed reference in a managed reference");
            Assert.AreEqual(guid.ToString(), holder.guid, "A string that isn't a reference was cleared.");
        }

        /// <summary>
        ///     Unity's object picker sets the field's value for every object that is clicked in it, but only the last
        ///     one should get a GUID.
        /// </summary>
        [UnityTest]
        public IEnumerator Field_WaitsForThePickerToClose()
        {
            GameObject other = CreateGameObject(_targets, "Other");
            List<GuidReferenceField> fields = null;
            yield return ShowInspector(found => fields = found);
            try
            {
                GuidReferenceField field = fields.Single(f => f.Path == "gameObjectRef");
                ShowPicker(field.Field);
                field.Field.value = _cube;
                field.Field.value = other;
                Assert.IsFalse(GuidUtility.TryGetMainGuid(_cube, out _) || GuidUtility.TryGetMainGuid(other, out _), "Browsing the picker assigned an object.");
                Assert.IsFalse(_holder.gameObjectRef.HasGuid);

                ClosePicker();
                yield return WaitUntilOrTimeout(() => _holder.gameObjectRef.HasGuid);
                Assert.IsTrue(GuidUtility.TryGetMainGuid(other, out GUID guid));
                Assert.AreEqual(guid, _holder.gameObjectRef.Guid);
                Assert.IsFalse(GuidUtility.TryGetMainGuid(_cube, out _));

                // Canceling the picker restores the old value, so nothing should change.
                ShowPicker(field.Field);
                field.Field.value = _cube;
                field.Field.value = other;
                ClosePicker();
                yield return WaitUntilOrTimeout(() => false, 0.3);
                Assert.AreEqual(guid, _holder.gameObjectRef.Guid);
                Assert.IsFalse(GuidUtility.TryGetMainGuid(_cube, out _));
            }
            finally
            {
                ClosePicker();
                CloseWindows();
            }
        }

        private static void ShowPicker(ObjectField field)
        {
            typeof(ObjectField).GetMethod("ShowObjectSelector", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(field, null);
        }

        private static void ClosePicker()
        {
            foreach (Object picker in Resources.FindObjectsOfTypeAll(typeof(EditorWindow).Assembly.GetType("UnityEditor.ObjectSelector")))
            {
                ((EditorWindow)picker).Close();
            }
        }

        private static IEnumerator WaitUntilOrTimeout(Func<bool> condition, double seconds = 2)
        {
            double end = EditorApplication.timeSinceStartup + seconds;
            while (!condition() && EditorApplication.timeSinceStartup < end)
            {
                yield return null;
            }
        }

        /// <summary>
        ///     Shows the holder's Inspector in a window, and passes on its GUID reference fields once they are drawn.
        /// </summary>
        private IEnumerator ShowInspector(Action<List<GuidReferenceField>> found)
        {
            var serializedObject = new SerializedObject(_holder);
            serializedObject.FindProperty(nameof(GuidReferenceHolder.array)).isExpanded = true;
            serializedObject.FindProperty(nameof(GuidReferenceHolder.list)).isExpanded = true;

            var window = ScriptableObject.CreateInstance<GuidReferenceTestWindow>();
            window.position = new Rect(100, 100, 500, 800);
            window.Show();
            var inspector = new InspectorElement(_holder);
            window.rootVisualElement.Add(inspector);
            for (int i = 0; i < 5; i++)
            {
                yield return null;
            }

            found(inspector.Query<GuidReferenceField>().ToList());
        }

        private static void CloseWindows()
        {
            foreach (GuidReferenceTestWindow window in Resources.FindObjectsOfTypeAll<GuidReferenceTestWindow>())
            {
                window.Close();
            }
        }
    }
}
