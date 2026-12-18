using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     The popup window a GUID badge opens. Styled by <c>Styles/GuidBadgePopup.uss</c>.
    /// </summary>
    internal sealed class GuidBadgePopup : PopupWindowContent
    {
        private const string StyleSheetPath =
            "Packages/com.emreedev.unityguidreference/Editor/Styles/GuidBadgePopup.uss";

        // Keep in sync with the stylesheet: .guid-popup width, header and row heights, list padding, border.
        private const float Width = 380;
        private const float HeaderHeight = 32;
        private const float RowHeight = 24;
        private const float ListPadding = 10;
        private const float Border = 1;

        // The element PopupWindow wraps the content in. Unity's theme gives it the popup's border.
        private const string PopupWrapperClass = "unity-popup-window-root";

        private readonly Object[] _targets;
        private VisualElement _root;

        internal GuidBadgePopup(Object[] targets)
        {
            _targets = targets;
        }

        /// <summary>
        ///     Used only where PopupWindow draws with IMGUI. With UI Toolkit content it sizes the window from the
        ///     content's layout instead.
        /// </summary>
        public override Vector2 GetWindowSize()
        {
            int rows = _targets.Length == 1 ? GuidUtility.GetGuids(_targets[0]).Count + 1 : 1;
            return new Vector2(Width, HeaderHeight + ListPadding + rows * RowHeight + 2 * Border);
        }

        public override VisualElement CreateGUI()
        {
            _root = new VisualElement();
            _root.AddToClassList("guid-popup");
            _root.AddToClassList(EditorGUIUtility.isProSkin ? "guid-popup--dark" : "guid-popup--light");
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (styleSheet)
            {
                _root.styleSheets.Add(styleSheet);
            }

            _root.RegisterCallback<GeometryChangedEvent>(TakeOverBorder);
            Rebuild();
            return _root;
        }

        public override void OnOpen()
        {
            Undo.undoRedoEvent += OnUndoRedo;
        }

        public override void OnClose()
        {
            Undo.undoRedoEvent -= OnUndoRedo;
        }

        private void OnUndoRedo(in UndoRedoInfo info)
        {
            Rebuild();
        }

        /// <summary>
        ///     Moves the popup's border from PopupWindow's wrapper onto the content.
        /// </summary>
        /// <remarks>
        ///     PopupWindow sizes the window from the wrapper when it opens, but later from the content if it changes,
        ///     which leaves no room for the wrapper's border.
        /// </remarks>
        private void TakeOverBorder(GeometryChangedEvent evt)
        {
            _root.UnregisterCallback<GeometryChangedEvent>(TakeOverBorder);
            VisualElement wrapper = _root.parent;
            if (wrapper == null || !wrapper.ClassListContains(PopupWrapperClass))
            {
                return;
            }

            IResolvedStyle border = wrapper.resolvedStyle;
            _root.style.borderTopWidth = border.borderTopWidth;
            _root.style.borderRightWidth = border.borderRightWidth;
            _root.style.borderBottomWidth = border.borderBottomWidth;
            _root.style.borderLeftWidth = border.borderLeftWidth;
            _root.style.borderTopColor = border.borderTopColor;
            _root.style.borderRightColor = border.borderRightColor;
            _root.style.borderBottomColor = border.borderBottomColor;
            _root.style.borderLeftColor = border.borderLeftColor;

            wrapper.style.borderTopWidth = 0;
            wrapper.style.borderRightWidth = 0;
            wrapper.style.borderBottomWidth = 0;
            wrapper.style.borderLeftWidth = 0;
        }

        private void Rebuild()
        {
            if (_root == null)
            {
                return;
            }

            _root.Clear();
            foreach (Object target in _targets)
            {
                if (!target)
                {
                    editorWindow?.Close();
                    return;
                }
            }

            if (_targets.Length == 1)
            {
                BuildSingle(_targets[0]);
            }
            else
            {
                BuildMultiple();
            }
        }

        private void BuildSingle(Object target)
        {
            bool isGameObject = target is Transform;
            string title = isGameObject ? ((Component)target).gameObject.name : ObjectNames.GetInspectorTitle(target);
            string subtitle = isGameObject ? "GameObject" : ((Component)target).gameObject.name;
            _root.Add(CreateHeader(title, subtitle, AssetPreview.GetMiniThumbnail(target)));

            var list = new VisualElement();
            list.AddToClassList("guid-popup__list");
            _root.Add(list);

            List<GUID> guids = GuidUtility.GetGuids(target);
            GuidUtility.TryGetMainGuid(target, out GUID main);
            foreach (GUID guid in guids)
            {
                list.Add(CreateRow(target, guid, guid == main, guids.Count > 1));
            }

            if (!GuidUtility.CanCreateGuid(target, out string reason))
            {
                list.Add(CreateAddRow(reason, reason, null));
            }
            else if (guids.Count == 0)
            {
                list.Add(CreateAddRow("No GUID", "Create GUID", () => Create(target)));
            }
        }

        private void BuildMultiple()
        {
            int withGuid = 0;
            foreach (Object target in _targets)
            {
                if (GuidUtility.HasGuid(target))
                {
                    withGuid++;
                }
            }

            _root.Add(CreateHeader($"{_targets.Length} selected", "Components", EditorGUIUtility.IconContent("Linked").image));

            var list = new VisualElement();
            list.AddToClassList("guid-popup__list");
            _root.Add(list);

            string placeholder = $"{withGuid} of {_targets.Length} have a GUID";
            Action create = withGuid == _targets.Length
                ? null
                : () =>
                {
                    // One Undo step for the whole selection. Objects that have a GUID add nothing.
                    using (new UndoGroup("Create GUIDs"))
                    {
                        foreach (Object target in _targets)
                        {
                            Create(target);
                        }
                    }
                };
            string tooltip = create == null
                ? "Every selected object has a GUID."
                : "Create missing GUIDs.";
            list.Add(CreateAddRow(placeholder, tooltip, create));
        }

        private VisualElement CreateHeader(string title, string subtitle, Texture icon)
        {
            var header = new VisualElement();
            header.AddToClassList("guid-popup__header");

            var image = new Image { image = icon };
            image.AddToClassList("guid-popup__header-icon");
            header.Add(image);

            var titleLabel = new Label(title);
            titleLabel.AddToClassList("guid-popup__title");
            header.Add(titleLabel);

            var subtitleLabel = new Label(subtitle);
            subtitleLabel.AddToClassList("guid-popup__subtitle");
            header.Add(subtitleLabel);

            var settings = new Button { tooltip = "Settings" };
            settings.AddToClassList("guid-popup__icon-button");
            settings.AddToClassList("guid-popup__settings");
            settings.Add(CreateIcon(EditorGUIUtility.IconContent("Settings").image));
            settings.clicked += () => ShowSettingsMenu(settings);
            header.Add(settings);
            return header;
        }

        private void ShowSettingsMenu(VisualElement anchor)
        {
            int count = 0;
            foreach (Object target in _targets)
            {
                count += GuidUtility.GetGuids(target).Count;
            }

            var menu = new GenericMenu();
            var removeAll = new GUIContent(_targets.Length > 1 ? "Remove All GUIDs from the Selection" : "Remove All GUIDs");
            if (count == 0)
            {
                menu.AddDisabledItem(removeAll);
            }
            else
            {
                menu.AddItem(removeAll, false, () => RemoveAll(count));
            }

            menu.DropDown(anchor.worldBound);
        }

        private void RemoveAll(int count)
        {
            string owner = _targets.Length > 1 ? $"the {_targets.Length} selected objects" : "this object";
            if (!EditorUtility.DisplayDialog("Remove All GUIDs",
                    $"Remove all {count} GUID(s) from {owner}?\n\nAny references to them will break.",
                    "Remove", "Cancel"))
            {
                return;
            }

            using (new UndoGroup("Remove All GUIDs"))
            {
                foreach (Object target in _targets)
                {
                    GuidUtility.RemoveAllGuids(target);
                }
            }

            Rebuild();
        }

        private VisualElement CreateRow(Object target, GUID guid, bool isMain, bool showTag)
        {
            var row = new VisualElement();
            row.AddToClassList("guid-popup__row");

            var value = new Label(guid.ToString());
            value.AddToClassList("guid-popup__guid");
            row.Add(value);

            if (isMain && showTag)
            {
                var tag = new Label("main") { tooltip = "Main GUID: New references to this object will use this." };
                tag.AddToClassList("guid-popup__tag");
                row.Add(tag);
            }

            row.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                evt.menu.AppendAction("Copy GUID", _ => EditorGUIUtility.systemCopyBuffer = guid.ToString());
                evt.menu.AppendAction("Make Main GUID", _ =>
                    {
                        GuidUtility.SetMainGuid(target, guid);
                        Rebuild();
                    },
                    _ => isMain ? DropdownMenuAction.Status.Checked | DropdownMenuAction.Status.Disabled
                        : DropdownMenuAction.Status.Normal);
            }));

            const string removeTooltip = "Remove GUID";
            var remove = new Button { tooltip = removeTooltip };
            remove.AddToClassList("guid-popup__icon-button");
            remove.AddToClassList("guid-popup__remove");
            remove.Add(CreateIcon(EditorGUIUtility.IconContent("Toolbar Minus").image));
            remove.clicked += () =>
            {
                if (!remove.ClassListContains("guid-popup__remove--confirm"))
                {
                    remove.AddToClassList("guid-popup__remove--confirm");
                    remove.tooltip = "Click again to remove this GUID. Will break references.";
                    return;
                }

                GuidUtility.RemoveGuid(target, guid);
                Rebuild();
            };
            remove.RegisterCallback<MouseLeaveEvent>(_ =>
            {
                remove.RemoveFromClassList("guid-popup__remove--confirm");
                remove.tooltip = removeTooltip;
            });
            row.Add(remove);
            return row;
        }

        private VisualElement CreateAddRow(string placeholder, string tooltip, Action create)
        {
            var row = new VisualElement();
            row.AddToClassList("guid-popup__row");
            row.AddToClassList("guid-popup__row--add");

            var text = new Label(placeholder);
            text.AddToClassList("guid-popup__placeholder");
            row.Add(text);

            var add = new Button(() =>
            {
                create?.Invoke();
                Rebuild();
            }) { tooltip = tooltip };
            add.AddToClassList("guid-popup__icon-button");
            add.AddToClassList("guid-popup__add");
            add.Add(CreateIcon(EditorGUIUtility.IconContent("Toolbar Plus").image));
            add.SetEnabled(create != null);
            row.Add(add);
            return row;
        }

        private static Image CreateIcon(Texture texture)
        {
            var icon = new Image { image = texture };
            icon.AddToClassList("guid-popup__icon");
            return icon;
        }

        private static void Create(Object target)
        {
            if (!GuidUtility.TryCreateGuid(target, out _, out string reason))
            {
                Debug.LogWarning($"Create GUID: {reason}", target);
            }
        }
    }
}
