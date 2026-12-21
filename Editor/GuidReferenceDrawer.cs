using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Draws every <see cref="GuidReferenceBase" /> field, in lists and subclasses too, as a <see cref="GuidReferenceField" />.
    /// </summary>
    [CustomPropertyDrawer(typeof(GuidReferenceBase), true)]
    internal sealed class GuidReferenceDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            return new GuidReferenceField(property, preferredLabel ?? property.displayName);
        }
    }

    /// <summary>
    ///     An object field for one GUID reference. It keeps the property's path, not the property, so list elements
    ///     never share state.
    /// </summary>
    internal sealed class GuidReferenceField : VisualElement
    {
        internal const string UssClassName = "guid-reference-field";

        private const string DisplayLabelClass = "unity-object-field-display__label";
        private const string DisplayIconClass = "unity-object-field-display__icon";

        private readonly SerializedObject _serializedObject;
        private readonly string _path;
        private readonly HelpBox _help;
        private readonly Button _createButton;

        // The picked object that has no GUID yet; nothing is stored until Create GUID is clicked.
        private Object _pending;
        private bool _refreshQueued;

        internal GuidReferenceField(SerializedProperty property, string label)
        {
            _serializedObject = property.serializedObject;
            _path = property.propertyPath;
            TargetType = GuidReferenceUtility.GetTargetType(property);
            AddToClassList(UssClassName);

            Field = new ObjectField(label) { objectType = TargetType, allowSceneObjects = true };
            Field.AddToClassList(ObjectField.alignedFieldUssClassName);
            Field.RegisterValueChangedCallback(evt => Pick(evt.newValue));
            Field.AddManipulator(new ContextualMenuManipulator(BuildContextMenu));
            ReplaceSelector();
            Add(Field);

            _help = new HelpBox { style = { display = DisplayStyle.None } };
            _createButton = new Button(CreatePendingGuid) { text = "Create GUID" };
            _help.Add(_createButton);
            Add(_help);

            this.TrackPropertyValue(property, _ => QueueRefresh());
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                GuidLookup.Changed += QueueRefresh;
                Refresh();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => GuidLookup.Changed -= QueueRefresh);
        }

        internal ObjectField Field { get; }

        /// <summary>The path of the property this field draws.</summary>
        internal string Path => _path;

        internal Type TargetType { get; }

        /// <summary>The message under the field, or null when it's hidden.</summary>
        internal string Message => _help.style.display == DisplayStyle.None ? null : _help.text;

        /// <summary>Whether the field offers Create GUID for a picked object.</summary>
        internal bool OffersCreateGuid => Message != null && _createButton.style.display != DisplayStyle.None;

        /// <summary>Clicks Create GUID.</summary>
        internal void CreatePendingGuid()
        {
            SerializedProperty property = FindProperty();
            if (property == null || !_pending)
            {
                return;
            }

            if (GuidReferenceUtility.TryCreateAndAssign(property, _pending, out string reason))
            {
                _pending = null;
                HideMessage();
                Refresh();
            }
            else
            {
                ShowMessage(reason, HelpBoxMessageType.Error, false);
            }
        }

        /// <summary>Picks <paramref name="obj" /> as dragging it onto the field does, even if the field already shows it.</summary>
        internal void SetValue(Object obj)
        {
            Field.SetValueWithoutNotify(obj);
            Pick(obj);
        }

        private void Pick(Object obj)
        {
            _pending = null;
            HideMessage();
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            if (GuidReferenceUtility.TryAssign(property, obj, out string reason, out bool needsGuid))
            {
                Refresh();
                return;
            }

            if (needsGuid)
            {
                // The field keeps showing the picked object, with the button that creates its GUID.
                _pending = obj;
                bool canCreate = GuidUtility.CanCreateGuid(obj, out string refusal);
                ShowMessage(canCreate ? reason : $"{reason} {refusal}", HelpBoxMessageType.Info, canCreate);
                return;
            }

            ShowMessage(reason, HelpBoxMessageType.Error, false);
            Refresh();
        }

        private void QueueRefresh()
        {
            if (_refreshQueued || panel == null)
            {
                return;
            }

            _refreshQueued = true;
            schedule.Execute(() =>
            {
                _refreshQueued = false;
                Refresh();
            });
        }

        /// <summary>Shows what the stored GUID resolves to, or what it pointed at when its scene isn't loaded.</summary>
        internal void Refresh()
        {
            SerializedProperty property = FindProperty();
            if (property == null || _pending)
            {
                return;
            }

            GUID guid = GuidReferenceUtility.GetGuid(property);
            Object resolved = guid == default ? null : GuidManager.ResolveGuid(guid, TargetType);
            Field.showMixedValue = property.hasMultipleDifferentValues;
            Field.SetValueWithoutNotify(resolved ? resolved : null);
            Field.tooltip = guid == default ? null : $"GUID {guid}";

            if (guid != default && !resolved && !property.hasMultipleDifferentValues)
            {
                ShowUnresolved(property, guid);
            }
        }

        /// <summary>Writes the cached name and scene into the field's display, which shows "None" for a null value.</summary>
        private void ShowUnresolved(SerializedProperty property, GUID guid)
        {
            string name = GuidReferenceUtility.GetCachedName(property);
            SceneAsset sceneAsset = GuidReferenceUtility.GetCachedScene(property);
            bool sceneLoaded = sceneAsset && SceneManager.GetSceneByPath(AssetDatabase.GetAssetPath(sceneAsset)).isLoaded;
            string target = string.IsNullOrEmpty(name) ? guid.ToString() : name;
            string text = sceneLoaded || !sceneAsset ? $"{target} (missing)" : $"{target} (in {sceneAsset.name}, not loaded)";

            if (Field.Q<Label>(className: DisplayLabelClass) is { } display)
            {
                display.text = text;
            }

            if (Field.Q<Image>(className: DisplayIconClass) is { } icon)
            {
                icon.image = EditorGUIUtility.IconContent(sceneLoaded ? "console.erroricon.sml" : "console.warnicon.sml").image;
            }

            Field.tooltip = sceneLoaded
                ? $"GUID {guid} doesn't resolve: its object was deleted or lost its GUID."
                : $"GUID {guid}. Open {(sceneAsset ? sceneAsset.name : "its scene")} to resolve it.";
        }

        private void ShowMessage(string text, HelpBoxMessageType type, bool offerCreate)
        {
            _help.text = text;
            _help.messageType = type;
            _createButton.style.display = offerCreate ? DisplayStyle.Flex : DisplayStyle.None;
            _help.style.display = DisplayStyle.Flex;
        }

        private void HideMessage()
        {
            _help.style.display = DisplayStyle.None;
        }

        /// <summary>Swaps Unity's object picker, which lists every scene object, for one that lists registry entries.</summary>
        private void ReplaceSelector()
        {
            VisualElement selector = Field.Q(className: ObjectField.selectorUssClassName);
            if (selector?.parent == null)
            {
                return;
            }

            selector.style.display = DisplayStyle.None;
            var picker = new VisualElement { tooltip = "Pick an object that has a GUID, in the loaded scenes" };
            picker.AddToClassList(ObjectField.selectorUssClassName);
            picker.RegisterCallback<ClickEvent>(evt =>
            {
                evt.StopPropagation();
                UnityEditor.PopupWindow.Show(picker.worldBound, new GuidTargetPicker(TargetType, Field.value, SetValue));
            });
            selector.parent.Add(picker);
        }

        private void BuildContextMenu(ContextualMenuPopulateEvent evt)
        {
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            GUID guid = GuidReferenceUtility.GetGuid(property);
            evt.menu.AppendAction("Copy GUID", _ => EditorGUIUtility.systemCopyBuffer = guid.ToString(),
                guid == default ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);

            SceneAsset sceneAsset = GuidReferenceUtility.GetCachedScene(property);
            string scenePath = sceneAsset ? AssetDatabase.GetAssetPath(sceneAsset) : null;
            bool canOpen = guid != default && scenePath != null && !SceneManager.GetSceneByPath(scenePath).isLoaded &&
                           !EditorApplication.isPlaying;
            evt.menu.AppendAction("Open Scene Additively", _ => EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive),
                canOpen ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            evt.menu.AppendAction("Clear", _ => SetValue(null),
                guid == default && !_pending ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
        }

        /// <summary>The property this field draws, or null once its object or element is gone.</summary>
        private SerializedProperty FindProperty()
        {
            try
            {
                if (!_serializedObject.targetObject)
                {
                    return null;
                }

                _serializedObject.Update();
                return _serializedObject.FindProperty(_path);
            }
            catch (Exception e) when (e is ArgumentNullException or ObjectDisposedException)
            {
                // The inspector disposed the SerializedObject.
                return null;
            }
        }
    }
}
