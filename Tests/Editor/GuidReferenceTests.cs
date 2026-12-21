using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
    ///     Assigning GUID references in the Editor, through <see cref="GuidReferenceUtility" /> and the drawer, and
    ///     copied scenes resetting their references (design rule 7).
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

        private SerializedProperty Property(string path)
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
            SerializedProperty property = Property(nameof(GuidReferenceHolder.gameObjectRef));

            Assert.IsTrue(GuidReferenceUtility.TryAssign(property, _cube, out string reason, out _), reason);

            Assert.AreEqual(main, _holder.gameObjectRef.Guid, "New references use the lowest GUID.");
            Assert.AreEqual("Cube", GuidReferenceUtility.GetCachedName(property));
            Assert.AreEqual(_targets.path, AssetDatabase.GetAssetPath(GuidReferenceUtility.GetCachedScene(property)));
            Assert.AreSame(_cube, _holder.gameObjectRef.GameObject, "The reference doesn't resolve in the Editor.");
            Assert.AreEqual(main, new GuidReference(_cube).Guid, "A reference built in code uses the main GUID too.");

            Assert.IsTrue(GuidReferenceUtility.TryAssign(property, null, out reason, out _), reason);
            Assert.IsFalse(_holder.gameObjectRef.HasGuid);
            Assert.IsEmpty(GuidReferenceUtility.GetCachedName(property));
        }

        /// <summary>The object's lowest GUID resolves to another scene's object, so it isn't its main one.</summary>
        [Test]
        public void MainGuid_IsTheSameInTheEditorAndInCode_WhenTheLowestResolvesElsewhere()
        {
            AddMergedGuid(_owner, _holder.gameObject);
            AddMergedGuid(_targets, _cube);
            GUID main = CreateGuid(_cube);
            GuidRegistryUtility.Put(GuidRegistryUtility.FindRegistry(_targets),
                Parse("ffffffffffffffffffffffffffffffff"), _cube);

            Assert.IsTrue(GuidUtility.TryGetMainGuid(_cube, out GUID inEditor));
            Assert.AreEqual(main, inEditor);
            Assert.AreEqual(main, new GuidReference(_cube).Guid);
            Assert.AreEqual(main, new GuidReference<Transform>(_cube.transform).Guid);
        }

        [Test]
        public void Assign_ObjectWithoutGuid_StoresNothing_UntilCreateGuid_ThenUndoesInOneStep()
        {
            SerializedProperty property = Property(nameof(GuidReferenceHolder.colliderRef));

            Assert.IsFalse(GuidReferenceUtility.TryAssign(property, _collider, out _, out bool needsGuid));
            Assert.IsTrue(needsGuid);
            Assert.IsFalse(_holder.colliderRef.HasGuid);
            Assert.IsFalse(GuidUtility.HasGuid(_collider));
            Assert.IsFalse(_owner.isDirty || _targets.isDirty, "Picking an object with no GUID changed a scene.");

            Assert.IsTrue(GuidReferenceUtility.TryCreateAndAssign(property, _collider, out string reason), reason);
            Assert.IsTrue(GuidUtility.TryGetMainGuid(_collider, out GUID guid));
            Assert.AreEqual(guid, _holder.colliderRef.Guid);
            Assert.AreSame(_collider, _holder.colliderRef.Component);
            Assert.IsTrue(_owner.isDirty && _targets.isDirty);

            Undo.PerformUndo();
            Assert.IsFalse(_holder.colliderRef.HasGuid, "One undo leaves the reference set.");
            Assert.IsFalse(GuidUtility.HasGuid(_collider), "One undo leaves the GUID.");

            Undo.PerformRedo();
            Assert.AreEqual(guid, _holder.colliderRef.Guid);
            Assert.AreSame(_collider, _holder.colliderRef.Component);
        }

        [Test]
        public void Assign_Asset_IsRefused()
        {
            GameObject prefab = CreatePrefabAsset(new GameObject("Prefab"), "Prefab");
            SerializedProperty property = Property(nameof(GuidReferenceHolder.gameObjectRef));

            Assert.IsFalse(GuidReferenceUtility.TryAssign(property, prefab, out string reason, out bool needsGuid));
            Assert.IsFalse(needsGuid);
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

            Assert.IsTrue(GuidReferenceUtility.TryAssign(Property("array.Array.data[1]"), _cube, out string reason, out _), reason);
            Assert.IsTrue(GuidReferenceUtility.TryAssign(Property("list.Array.data[0]"), _collider, out reason, out _), reason);

            CollectionAssert.AreEqual(new[] { default, cubeGuid, default }, _holder.array.Select(r => r.Guid));
            CollectionAssert.AreEqual(new[] { colliderGuid, default }, _holder.list.Select(r => r.Guid));
            Assert.AreEqual(typeof(BoxCollider), GuidReferenceUtility.GetTargetType(Property("list.Array.data[0]")));
            Assert.AreEqual(typeof(BoxCollider), GuidReferenceUtility.GetTargetType(Property(nameof(GuidReferenceHolder.subclassRef))));
        }

        [UnityTest]
        public IEnumerator Inspector_DrawsEveryReference_AndEachFieldWritesItsOwnElement()
        {
            _holder.array = new[] { new GuidReference(), new GuidReference() };
            _holder.list = new List<GuidReference<BoxCollider>> { new GuidReference<BoxCollider>(), new GuidReference<BoxCollider>() };
            GUID colliderGuid = CreateGuid(_collider);

            List<GuidReferenceField> fields = null;
            yield return WithInspector(found => fields = found);
            try
            {
                CollectionAssert.AreEquivalent(
                    new[] { "gameObjectRef", "colliderRef", "array.Array.data[0]", "array.Array.data[1]", "list.Array.data[0]", "list.Array.data[1]", "subclassRef" },
                    fields.Select(f => f.Path));
                Assert.AreEqual(typeof(GameObject), fields.Single(f => f.Path == "array.Array.data[1]").TargetType);
                Assert.AreEqual(typeof(BoxCollider), fields.Single(f => f.Path == "list.Array.data[1]").TargetType);
                Assert.AreEqual(typeof(BoxCollider), fields.Single(f => f.Path == "subclassRef").TargetType);

                fields.Single(f => f.Path == "list.Array.data[1]").SetValue(_collider);

                CollectionAssert.AreEqual(new[] { default, colliderGuid }, _holder.list.Select(r => r.Guid));
                Assert.IsFalse(_holder.subclassRef.HasGuid);
            }
            finally
            {
                CloseWindows();
            }
        }

        [UnityTest]
        public IEnumerator Field_OffersCreateGuid_AndShowsAnUnloadedTarget()
        {
            List<GuidReferenceField> fields = null;
            yield return WithInspector(found => fields = found);
            try
            {
                GuidReferenceField field = fields.Single(f => f.Path == "gameObjectRef");
                field.SetValue(_cube);
                Assert.IsTrue(field.OffersCreateGuid, field.Message);
                Assert.IsFalse(_holder.gameObjectRef.HasGuid, "The field stored a reference before Create GUID.");

                field.CreatePendingGuid();
                Assert.IsNull(field.Message);
                Assert.IsTrue(_holder.gameObjectRef.HasGuid);
                Assert.AreSame(_cube, field.Field.value);

                EditorSceneManager.SaveScene(_targets);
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
            Assert.IsTrue(GuidReferenceUtility.TryCreateAndAssign(Property(nameof(GuidReferenceHolder.gameObjectRef)), local, out string reason), reason);
            Assert.IsTrue(GuidReferenceUtility.TryCreateAndAssign(Property(nameof(GuidReferenceHolder.colliderRef)), _collider, out reason), reason);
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

            // Two nodes that refer to each other.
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

        [Test]
        public void Picker_ListsObjectsWithGuids_UnderTheirParents()
        {
            GameObject parent = CreateGameObject(_targets, "Parent");
            _cube.transform.SetParent(parent.transform);
            CreateGameObject(_targets, "NoGuid");
            CreateGuid(_cube);
            CreateGuid(_collider);

            List<GuidTargetPicker.Row> rows = GuidTargetPicker.BuildRows(typeof(GameObject));
            Assert.AreEqual("None", rows[0].Label);
            GuidTargetPicker.Row scene = rows.Single(r => r.IsScene);
            Assert.AreEqual("Targets", scene.Label);
            GuidTargetPicker.Row parentRow = scene.Children.Single();
            Assert.AreEqual("Parent", parentRow.Label);
            Assert.IsFalse(parentRow.Pickable, "A parent without a GUID can be picked.");
            GuidTargetPicker.Row cubeRow = parentRow.Children.Single();
            Assert.AreSame(_cube, cubeRow.Target);
            Assert.IsTrue(cubeRow.Pickable);
            Assert.IsEmpty(cubeRow.Children, "A GameObject field lists components.");

            GuidTargetPicker.Row colliderCube = GuidTargetPicker.BuildRows(typeof(BoxCollider)).Single(r => r.IsScene)
                .Children.Single().Children.Single();
            Assert.IsFalse(colliderCube.Pickable, "A collider field offers the GameObject.");
            Assert.AreSame(_collider, colliderCube.Children.Single().Target);
            Assert.AreSame(_cube.transform,
                GuidTargetPicker.BuildRows(typeof(Transform)).Single(r => r.IsScene).Children.Single().Children.Single().Target,
                "A Transform field offers the GameObject's GUID.");
        }

        [Test]
        public void Picker_LeavesOutAnObjectWhoseGuidResolvesElsewhere()
        {
            AddMergedGuid(_owner, _holder.gameObject);
            AddMergedGuid(_targets, _cube);

            List<GuidTargetPicker.Row> rows = GuidTargetPicker.BuildRows(typeof(GameObject));

            GuidTargetPicker.Row scene = rows.Single(r => r.IsScene);
            Assert.AreEqual("Owner", scene.Label);
            Assert.AreSame(_holder.gameObject, scene.Children.Single().Target);
        }

        [Test]
        public void Picker_Search_KeepsTheParentsOfMatches_AndTheChildrenOfMatchingParents()
        {
            GameObject parent = CreateGameObject(_targets, "Parent");
            _cube.transform.SetParent(parent.transform);
            CreateGuid(_collider);
            List<GuidTargetPicker.Row> rows = GuidTargetPicker.BuildRows(typeof(BoxCollider));

            string Labels(string query)
            {
                IEnumerable<string> Walk(IEnumerable<TreeViewItemData<GuidTargetPicker.Row>> items) =>
                    items.SelectMany(item => new[] { item.data.Label }.Concat(Walk(item.children)));
                return string.Join("/", Walk(GuidTargetPicker.ToItems(rows, query)));
            }

            Assert.AreEqual("None/Targets/Parent/Cube/Box Collider", Labels(""));
            Assert.AreEqual("Targets/Parent/Cube/Box Collider", Labels("box"), "A search drops None and keeps the parents.");
            Assert.AreEqual("Targets/Parent/Cube/Box Collider", Labels("CUBE"), "A matching parent keeps what's under it.");
            Assert.AreEqual("", Labels("Targets"), "Scene names don't match on their own.");
            Assert.AreEqual("", Labels("nothing"));
        }

        /// <summary>Shows the holder's inspector in a window and hands over its GUID reference fields once they're drawn.</summary>
        private IEnumerator WithInspector(Action<List<GuidReferenceField>> found)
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
