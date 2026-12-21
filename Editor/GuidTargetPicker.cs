using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Picker that shows the loaded scenes' objects that have a GUID, as a hierarchy.
    /// </summary>
    internal sealed class GuidTargetPicker : PopupWindowContent
    {
        private const string StyleSheetPath =
            "Packages/com.emreedev.unityguidreference/Editor/Styles/GuidTargetPicker.uss";

        // Reused by BuildRows.
        private static readonly List<Component> Components = new List<Component>();

        private readonly Type _type;
        private readonly Object _current;
        private readonly Action<Object> _picked;
        private readonly List<Row> _rows;

        private TreeView _tree;
        private Label _empty;

        internal GuidTargetPicker(Type type, Object current, Action<Object> picked)
        {
            _type = type;
            _current = current;
            _picked = picked;
            _rows = BuildRows(type);
        }

        /// <summary>One line of the tree.</summary>
        internal sealed class Row
        {
            internal string Label;

            /// <summary>The object whose icon the row shows; null for None and scenes.</summary>
            internal Object Source;

            /// <summary>The object picking this row assigns; null for None.</summary>
            internal Object Target;

            /// <summary>False for scenes and for GameObjects shown only as parents.</summary>
            internal bool Pickable;

            internal bool IsScene;
            internal int Order;
            internal readonly List<Row> Children = new List<Row>();
        }

        public override VisualElement CreateGUI()
        {
            var root = new VisualElement();
            root.AddToClassList("guid-picker");
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (styleSheet)
            {
                root.styleSheets.Add(styleSheet);
            }

            var search = new ToolbarSearchField();
            search.AddToClassList("guid-picker__search");
            search.RegisterValueChangedCallback(evt => Fill(evt.newValue));
            search.RegisterCallback<KeyDownEvent>(OnSearchKey, TrickleDown.TrickleDown);
            root.Add(search);

            _tree = new TreeView
            {
                fixedItemHeight = 20,
                selectionType = SelectionType.Single,
                makeItem = MakeRow,
                bindItem = BindRow
            };
            _tree.AddToClassList("guid-picker__tree");
            _tree.itemsChosen += items => Pick(items.OfType<Row>().FirstOrDefault());
            root.Add(_tree);

            _empty = new Label($"No {ObjectNames.NicifyVariableName(_type.Name)} in the loaded scenes has a GUID.");
            _empty.AddToClassList("guid-picker__empty");
            root.Add(_empty);

            root.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                {
                    editorWindow.Close();
                }
            });

            Fill(string.Empty);
            SelectCurrent();
            search.schedule.Execute(() => search.Q<TextField>()?.Focus());
            return root;
        }

        private void Fill(string query)
        {
            List<TreeViewItemData<Row>> items = ToItems(_rows, query);
            _tree.SetRootItems(items);
            _tree.Rebuild();
            _tree.ExpandAll();

            bool empty = !items.Any(item => item.data.Target || item.hasChildren);
            _empty.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void SelectCurrent()
        {
            if (!_current || FindId(_rows, row => row.Target == _current) is not { } id)
            {
                return;
            }

            _tree.SetSelectionByIdWithoutNotify(new[] { id });
            _tree.schedule.Execute(() => _tree.ScrollToItemById(id));
        }

        private void OnSearchKey(KeyDownEvent evt)
        {
            switch (evt.keyCode)
            {
                case KeyCode.DownArrow:
                    _tree.Focus();
                    SelectFirstPickable();
                    evt.StopPropagation();
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (SelectFirstPickable() is { } row)
                    {
                        Pick(row);
                    }

                    evt.StopPropagation();
                    break;
            }
        }

        private Row SelectFirstPickable()
        {
            for (int i = 0; i < _tree.viewController.GetItemsCount(); i++)
            {
                if (_tree.GetItemDataForIndex<Row>(i) is { Pickable: true } row && row.Target)
                {
                    _tree.SetSelection(i);
                    return row;
                }
            }

            return null;
        }

        private void Pick(Row row)
        {
            if (row is not { Pickable: true })
            {
                return;
            }

            _picked(row.Target);
            editorWindow?.Close();
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("guid-picker__row");
            var icon = new Image();
            icon.AddToClassList("guid-picker__icon");
            row.Add(icon);
            var label = new Label();
            label.AddToClassList("guid-picker__label");
            row.Add(label);

            // The foldout arrow isn't part of the row, so clicking it doesn't pick.
            row.RegisterCallback<ClickEvent>(_ => Pick(row.userData as Row));
            return row;
        }

        private void BindRow(VisualElement element, int index)
        {
            var row = _tree.GetItemDataForIndex<Row>(index);
            element.userData = row;
            element.Q<Image>().image = GetIcon(row);
            element.Q<Label>().text = row.Label;
            element.EnableInClassList("guid-picker__row--scene", row.IsScene);
            element.EnableInClassList("guid-picker__row--context", !row.Pickable && !row.IsScene);
        }

        private static Texture GetIcon(Row row)
        {
            if (row.IsScene)
            {
                return EditorGUIUtility.IconContent("SceneAsset Icon").image;
            }

            if (!row.Source)
            {
                return null;
            }

            return row.Source is GameObject
                ? EditorGUIUtility.ObjectContent(row.Source, typeof(GameObject)).image
                : AssetPreview.GetMiniThumbnail(row.Source);
        }

        /// <summary>The rows for a reference to <paramref name="type" />.</summary>
        internal static List<Row> BuildRows(Type type)
        {
            var rows = new List<Row> { new Row { Label = "None", Pickable = true, Order = -1 } };
            var seen = new HashSet<Object>();
            var sceneRows = new Dictionary<Scene, Row>();
            var objectRows = new Dictionary<GameObject, Row>();
            foreach (Object resolved in GuidLookup.GetTargets())
            {
                Object target = SceneObjects.As(resolved, type);
                if (!target || !seen.Add(target))
                {
                    continue;
                }

                GameObject go = target as GameObject ?? ((Component)target).gameObject;
                if (!sceneRows.TryGetValue(go.scene, out Row sceneRow))
                {
                    sceneRow = new Row
                    {
                        Label = string.IsNullOrEmpty(go.scene.name) ? "Untitled" : go.scene.name,
                        IsScene = true
                    };
                    sceneRows.Add(go.scene, sceneRow);
                    rows.Add(sceneRow);
                }

                Row objectRow = GetObjectRow(go, sceneRow, objectRows);

                // A Transform stands for its GameObject.
                if (target is GameObject or Transform)
                {
                    objectRow.Target = target;
                    objectRow.Pickable = true;
                    continue;
                }

                objectRow.Children.Add(new Row
                {
                    Label = ObjectNames.GetInspectorTitle(target),
                    Source = target,
                    Target = target,
                    Pickable = true
                });
            }

            // Components come before the children, which are ordered from 0.
            foreach (KeyValuePair<GameObject, Row> objectRow in objectRows)
            {
                if (!objectRow.Value.Children.Exists(child => child.Source is Component))
                {
                    continue;
                }

                objectRow.Key.GetComponents(Components);
                foreach (Row child in objectRow.Value.Children)
                {
                    if (child.Source is Component component)
                    {
                        child.Order = Components.IndexOf(component) - Components.Count;
                    }
                }
            }

            Components.Clear();
            foreach (Row sceneRow in sceneRows.Values)
            {
                Sort(sceneRow.Children);
            }

            return rows;
        }

        /// <summary>The row for <paramref name="go" />, created with its parents' rows.</summary>
        private static Row GetObjectRow(GameObject go, Row sceneRow, Dictionary<GameObject, Row> objectRows)
        {
            if (objectRows.TryGetValue(go, out Row row))
            {
                return row;
            }

            row = new Row
            {
                Label = go.name,
                Source = go,
                Order = go.transform.GetSiblingIndex()
            };
            objectRows.Add(go, row);
            Transform parent = go.transform.parent;
            (parent ? GetObjectRow(parent.gameObject, sceneRow, objectRows) : sceneRow).Children.Add(row);
            return row;
        }

        /// <summary>Components first, in Inspector order, then children in Hierarchy order.</summary>
        private static void Sort(List<Row> rows)
        {
            rows.Sort((a, b) => a.Order.CompareTo(b.Order));
            foreach (Row row in rows)
            {
                Sort(row.Children);
            }
        }

        /// <summary>The rows matching <paramref name="query" />, with their parents and children.</summary>
        internal static List<TreeViewItemData<Row>> ToItems(List<Row> rows, string query)
        {
            int id = 0;
            return ToItems(rows, query, ref id);
        }

        private static List<TreeViewItemData<Row>> ToItems(List<Row> rows, string query, ref int id)
        {
            var items = new List<TreeViewItemData<Row>>();
            foreach (Row row in rows)
            {
                int rowId = id++;
                bool matches = string.IsNullOrEmpty(query) ||
                               (!row.IsScene && row.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

                // None is only offered without a search.
                if (row.Pickable && !row.Target && !string.IsNullOrEmpty(query))
                {
                    continue;
                }

                List<TreeViewItemData<Row>> children = ToItems(row.Children, matches ? null : query, ref id);
                bool keep = children.Count > 0 || (matches && row.Pickable && !row.IsScene);
                if (keep)
                {
                    items.Add(new TreeViewItemData<Row>(rowId, row, children));
                }
            }

            return items;
        }

        private static int? FindId(List<Row> rows, Func<Row, bool> predicate)
        {
            foreach (TreeViewItemData<Row> item in Flatten(ToItems(rows, null)))
            {
                if (predicate(item.data))
                {
                    return item.id;
                }
            }

            return null;
        }

        private static IEnumerable<TreeViewItemData<Row>> Flatten(IEnumerable<TreeViewItemData<Row>> items)
        {
            foreach (TreeViewItemData<Row> item in items)
            {
                yield return item;
                foreach (TreeViewItemData<Row> child in Flatten(item.children))
                {
                    yield return child;
                }
            }
        }
    }
}
