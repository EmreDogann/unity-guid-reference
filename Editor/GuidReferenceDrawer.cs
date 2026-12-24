using System;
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

        /// <summary>Unity's object picker window, which exists only while it's open.</summary>
        private static readonly Type PickerType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ObjectSelector");

        private readonly SerializedObject _serializedObject;
        private readonly string _path;
        private readonly HelpBox _help;
        private bool _refreshQueued;

        // The picker sets the field's value for every object clicked in it, so only the last one is assigned.
        private bool _waitingForPicker;
        private Object _beforePicker;
        private Object _picked;

        internal GuidReferenceField(SerializedProperty property, string label)
        {
            _serializedObject = property.serializedObject;
            _path = property.propertyPath;
            TargetType = GuidReferenceUtility.GetTargetType(property);
            AddToClassList(UssClassName);

            Field = new ObjectField(label) { objectType = TargetType, allowSceneObjects = true };
            Field.AddToClassList(ObjectField.alignedFieldUssClassName);
            Field.RegisterValueChangedCallback(OnValueChanged);
            Field.AddManipulator(new ContextualMenuManipulator(BuildContextMenu));
            Add(Field);

            _help = new HelpBox { style = { display = DisplayStyle.None } };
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

        /// <summary>Picks <paramref name="obj" /> as dragging it onto the field does, even if the field already shows it.</summary>
        internal void SetValue(Object obj)
        {
            Field.SetValueWithoutNotify(obj);
            Pick(obj);
        }

        private void OnValueChanged(ChangeEvent<Object> evt)
        {
            if (!IsPickerOpen())
            {
                Pick(evt.newValue);
                return;
            }

            _picked = evt.newValue;
            if (_waitingForPicker)
            {
                return;
            }

            _waitingForPicker = true;
            _beforePicker = evt.previousValue;
            schedule.Execute(() =>
            {
                if (IsPickerOpen())
                {
                    return;
                }

                _waitingForPicker = false;

                // A canceled picker puts the old value back, which for a target in an unloaded scene is null.
                if (_picked == _beforePicker)
                {
                    Refresh();
                }
                else
                {
                    Pick(_picked);
                }
            }).Every(100).Until(() => !_waitingForPicker);
        }

        private static bool IsPickerOpen()
        {
            return PickerType != null && Resources.FindObjectsOfTypeAll(PickerType).Length > 0;
        }

        private void Pick(Object obj)
        {
            HideMessage();
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            bool hadGuid = !obj || GuidUtility.HasGuid(obj);
            if (!GuidReferenceUtility.TryAssign(property, obj, out string reason))
            {
                ShowMessage(reason, HelpBoxMessageType.Error);
            }
            else if (!hadGuid && SceneObjects.TryGetScene(obj, out Scene scene) && scene != GetOwnerScene())
            {
                // Otherwise it's easy to save only the scene with the reference, and lose the GUID it refers to.
                ShowMessage($"'{obj.name}' got a GUID in scene '{scene.name}'. Save that scene too.", HelpBoxMessageType.Info);
            }

            Refresh();
        }

        /// <summary>The scene of the object that has the reference, or none for an asset.</summary>
        private Scene GetOwnerScene()
        {
            return _serializedObject.targetObject is Component component ? component.gameObject.scene : default;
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
            if (property == null || _waitingForPicker)
            {
                return;
            }

            GUID guid = GuidReferenceUtility.GetGuid(property);
            Object resolved = guid == default
                ? null
                : GuidLookup.Resolve(guid, TargetType, cachedTarget: GuidReferenceUtility.GetCachedTarget(property));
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
            string scenePath = GuidReferenceUtility.GetCachedScenePath(property);
            string sceneName = System.IO.Path.GetFileNameWithoutExtension(scenePath);
            bool sceneLoaded = scenePath != null && SceneManager.GetSceneByPath(scenePath).isLoaded;
            string target = string.IsNullOrEmpty(name) ? guid.ToString() : name;
            string text = sceneLoaded || scenePath == null ? $"{target} (missing)" : $"{target} (in {sceneName}, not loaded)";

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
                : $"GUID {guid}. Open {sceneName ?? "its scene"} to resolve it.";
        }

        private void ShowMessage(string text, HelpBoxMessageType type)
        {
            _help.text = text;
            _help.messageType = type;
            _help.style.display = DisplayStyle.Flex;
        }

        private void HideMessage()
        {
            _help.style.display = DisplayStyle.None;
        }

        private void BuildContextMenu(ContextualMenuPopulateEvent evt)
        {
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            GUID guid = GuidReferenceUtility.GetGuid(property);
            string scenePath = GuidReferenceUtility.GetCachedScenePath(property);
            bool canOpen = guid != default && scenePath != null && !SceneManager.GetSceneByPath(scenePath).isLoaded &&
                           !EditorApplication.isPlaying;
            evt.menu.AppendAction("Open Scene Additively", _ => EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive),
                canOpen ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            evt.menu.AppendAction("Clear", _ => SetValue(null),
                guid == default ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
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
