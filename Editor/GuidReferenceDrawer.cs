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
    ///     Draws every <see cref="GuidReferenceBase" /> field as a <see cref="GuidReferenceField" />, including fields
    ///     in lists and fields of derived types.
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
    ///     Shows an object field for one GUID reference. It stores the path of the property instead of the property
    ///     itself, so that the elements of a list never share state.
    /// </summary>
    internal sealed class GuidReferenceField : VisualElement
    {
        internal const string UssClassName = "guid-reference-field";

        private const string DisplayLabelClass = "unity-object-field-display__label";
        private const string DisplayIconClass = "unity-object-field-display__icon";

        /// <summary>
        ///     This is the internal type of Unity's object picker window, which only exists while the picker is open.
        /// </summary>
        private static readonly Type PickerType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ObjectSelector");

        private readonly SerializedObject _serializedObject;
        private readonly string _path;
        private readonly HelpBox _help;
        private bool _refreshQueued;

        // The object picker sets the field's value for every object that is clicked in it, so the last one is kept here
        // and assigned when the picker closes.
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

            this.TrackPropertyValue(property, _ => QueueDisplayRefresh());
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                GuidLookup.Changed += QueueDisplayRefresh;
                RefreshDisplay();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => GuidLookup.Changed -= QueueDisplayRefresh);
        }

        internal ObjectField Field { get; }

        internal string Path => _path;

        internal Type TargetType { get; }

        /// <summary>Gets the message that is shown under the field, or null if there is none.</summary>
        internal string Message => _help.style.display == DisplayStyle.None ? null : _help.text;

        /// <summary>
        ///     Assigns <paramref name="obj" /> as if it was dragged onto the field, even if the field already shows it.
        /// </summary>
        internal void SetValueAndAssign(Object obj)
        {
            Field.SetValueWithoutNotify(obj);
            AssignToProperty(obj);
        }

        private void OnValueChanged(ChangeEvent<Object> evt)
        {
            if (!IsPickerOpen())
            {
                AssignToProperty(evt.newValue);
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

                // Canceling the picker restores the old value, which is null for a target in an unloaded scene.
                // Assigning that value would clear the reference.
                if (_picked == _beforePicker)
                {
                    RefreshDisplay();
                }
                else
                {
                    AssignToProperty(_picked);
                }
            }).Every(100).Until(() => !_waitingForPicker);
        }

        private static bool IsPickerOpen()
        {
            return PickerType != null && Resources.FindObjectsOfTypeAll(PickerType).Length > 0;
        }

        private void AssignToProperty(Object obj)
        {
            HideMessage();
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            bool hadGuid = !obj || GuidUtility.HasRegisteredGuid(obj);
            if (!GuidReferenceUtility.TryAssignTarget(property, obj, out string reason))
            {
                ShowMessage(reason, HelpBoxMessageType.Error);
            }
            else if (!hadGuid && SceneObjects.TryGetScene(obj, out Scene scene) && scene != GetOwnerScene())
            {
                // Without this message, it is easy to save only the scene with the reference and lose the GUID that was
                // added to the other scene.
                ShowMessage($"'{obj.name}' got a GUID in scene '{scene.name}'. Save that scene too.", HelpBoxMessageType.Info);
            }

            RefreshDisplay();
        }

        /// <summary>
        ///     Returns the scene of the object that has the reference, or an invalid scene if the reference is in an
        ///     asset.
        /// </summary>
        private Scene GetOwnerScene()
        {
            return _serializedObject.targetObject is Component component ? component.gameObject.scene : default;
        }

        private void QueueDisplayRefresh()
        {
            if (_refreshQueued || panel == null)
            {
                return;
            }

            _refreshQueued = true;
            schedule.Execute(() =>
            {
                _refreshQueued = false;
                RefreshDisplay();
            });
        }

        /// <summary>
        ///     Shows the object that the GUID resolves to, or the name that was saved with the reference if it doesn't
        ///     resolve.
        /// </summary>
        internal void RefreshDisplay()
        {
            SerializedProperty property = FindProperty();
            if (property == null || _waitingForPicker)
            {
                return;
            }

            GUID guid = GuidReferenceUtility.GetGuid(property);
            Object resolved = guid == default
                ? null
                : GuidLookup.ResolveAs(guid, TargetType, cachedTarget: GuidReferenceUtility.GetCachedTarget(property));
            Field.showMixedValue = property.hasMultipleDifferentValues;
            Field.SetValueWithoutNotify(resolved ? resolved : null);
            Field.tooltip = guid == default ? null : $"GUID {guid}";

            if (guid != default && !resolved && !property.hasMultipleDifferentValues)
            {
                ShowUnresolvedTarget(property, guid);
            }
        }

        /// <summary>
        ///     Writes the saved name and scene directly into the field's label, because the field shows "None" for a
        ///     null value.
        /// </summary>
        private void ShowUnresolvedTarget(SerializedProperty property, GUID guid)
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
            evt.menu.AppendAction("Clear", _ => SetValueAndAssign(null),
                guid == default ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
        }

        /// <summary>
        ///     Returns the property that this field draws, or null if its object or list element no longer exists.
        /// </summary>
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
                // The Inspector has already disposed the SerializedObject.
                return null;
            }
        }
    }
}
