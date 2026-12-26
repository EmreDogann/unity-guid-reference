using System;
using Unity.Scripting.LifecycleManagement;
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
    ///     in lists and fields of derived types. Inspectors that use IMGUI get a simpler object field.
    /// </summary>
    [CustomPropertyDrawer(typeof(GuidReferenceBase), true)]
    internal sealed class GuidReferenceDrawer : PropertyDrawer
    {
        private const string PickerPrefix = "ObjectSelector";
        private const float PickerButtonWidth = 19;

        // The object picker reports every object that is clicked in it, so the last one is kept here and assigned when
        // the picker closes. All elements of a list share one drawer, so it also has to be known which one is picking.
        private Object _picked;
        private Object _pickingOwner;
        private string _pickingPath;

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            return new GuidReferenceField(property, GuidReferenceUtility.GetLabel(property, preferredLabel ?? property.displayName));
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            Type targetType = GuidReferenceUtility.GetTargetType(property);
            Object resolved = GuidReferenceUtility.ResolveTarget(property, targetType);
            bool isPicking = _pickingPath == property.propertyPath && _pickingOwner == property.serializedObject.targetObject;
            Event current = Event.current;
            string command = current.type == EventType.ExecuteCommand ? current.commandName : string.Empty;
            bool drawsUnresolved = current.type == EventType.Repaint && !resolved && !isPicking && !property.hasMultipleDifferentValues &&
                                   GuidReferenceUtility.GetGuid(property) != default;

            label.text = GuidReferenceUtility.GetLabel(property, label.text);
            label = EditorGUI.BeginProperty(position, label, property);

            // Without an ID, Unity draws the label together with the field, and DrawUnresolvedTarget hides most of the field.
            Rect field = drawsUnresolved ? EditorGUI.PrefixLabel(position, -1, label) : EditorGUI.PrefixLabel(position, label);
            using (new EditorGUI.IndentLevelScope(-EditorGUI.indentLevel))
            {
                EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                Object selected = drawsUnresolved
                    ? DrawUnresolvedTarget(field, property, targetType)
                    : EditorGUI.ObjectField(field, isPicking ? _picked : resolved, targetType, true);
                bool changed = EditorGUI.EndChangeCheck();
                EditorGUI.showMixedValue = false;

                if (command.StartsWith(PickerPrefix, StringComparison.Ordinal))
                {
                    HandlePicker(property, command, changed, selected, isPicking);
                }
                else if (changed)
                {
                    Assign(property, selected);
                }
            }

            EditorGUI.EndProperty();
        }

        private void HandlePicker(SerializedProperty property, string command, bool changed, Object selected, bool isPicking)
        {
            if (changed)
            {
                _picked = selected;
                _pickingOwner = property.serializedObject.targetObject;
                _pickingPath = property.propertyPath;
            }
            else if (isPicking && command is "ObjectSelectorClosed" or "ObjectSelectorCanceled")
            {
                _pickingPath = null;
                if (command == "ObjectSelectorClosed")
                {
                    Assign(property, _picked);
                }
            }
        }

        private static void Assign(SerializedProperty property, Object obj)
        {
            if (!GuidReferenceUtility.TryAssignTarget(property, obj, out string reason))
            {
                Debug.LogWarning($"[Cross Scene References] {reason}", obj);
            }
        }

        /// <summary>
        ///     Draws the saved name and scene instead of the field's own text, which is "None" for a null value. Only the
        ///     picker button of Unity's field is visible.
        /// </summary>
        private static Object DrawUnresolvedTarget(Rect field, SerializedProperty property, Type targetType)
        {
            (string text, string icon, string tooltip) = GuidReferenceUtility.DescribeUnresolvedTarget(property);
            using (new EditorGUIUtility.IconSizeScope(new Vector2(12, 12)))
            using (new GUI.ClipScope(new Rect(field.x, field.y, field.width - PickerButtonWidth, field.height)))
            {
                var content = new GUIContent(text, EditorGUIUtility.IconContent(icon).image);
                EditorStyles.objectField.Draw(new Rect(0, 0, field.width, field.height), content, false, false, false, false);
            }

            GUI.Label(field, new GUIContent(string.Empty, tooltip));
            using (new GUI.ClipScope(new Rect(field.xMax - PickerButtonWidth, field.y, PickerButtonWidth, field.height)))
            {
                return EditorGUI.ObjectField(new Rect(PickerButtonWidth - field.width, 0, field.width, field.height), null, targetType, true);
            }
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
        ///     This is the internal type of Unity's object picker window, which usually only exists while the picker is
        ///     open.
        /// </summary>
        [NoAutoStaticsCleanup]
        private static readonly Type PickerType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ObjectSelector");

        private readonly SerializedObject _serializedObject;
        private readonly string _path;
        private readonly HelpBox _help;
        private bool _refreshQueued;
        private bool _handlesInput;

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
            Field.RegisterCallback<DragPerformEvent>(OnInput, TrickleDown.TrickleDown);
            Field.RegisterCallback<KeyDownEvent>(OnInput, TrickleDown.TrickleDown);
            Field.RegisterCallback<ExecuteCommandEvent>(OnInput, TrickleDown.TrickleDown);
            Field.AddManipulator(new ContextualMenuManipulator(BuildContextMenu));
            Add(Field);

            _help = new HelpBox { messageType = HelpBoxMessageType.Error, style = { display = DisplayStyle.None } };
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

        /// <summary>
        ///     Gets the reason why the last object couldn't be assigned, which is shown under the field, or null if there
        ///     is none.
        /// </summary>
        internal string ErrorMessage => _help.style.display == DisplayStyle.None ? null : _help.text;

        /// <summary>
        ///     Assigns <paramref name="obj" /> as if it was dragged onto the field, even if the field already shows it.
        /// </summary>
        internal void SetValueAndAssign(Object obj)
        {
            Field.SetValueWithoutNotify(obj);
            AssignToProperty(obj);
        }

        /// <summary>
        ///     Remembers for this update that the field handles a drop or a key, so that a change doesn't come from the
        ///     picker.
        /// </summary>
        private void OnInput(EventBase evt)
        {
            _handlesInput = true;
            schedule.Execute(() => _handlesInput = false);
        }

        private void OnValueChanged(ChangeEvent<Object> evt)
        {
            // Another tool can leave a hidden picker behind, so a drop must not wait until there is none.
            if (_handlesInput || !IsPickerOpen())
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
            _help.style.display = DisplayStyle.None;
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            if (!GuidReferenceUtility.TryAssignTarget(property, obj, out string reason))
            {
                _help.text = reason;
                _help.style.display = DisplayStyle.Flex;
            }

            RefreshDisplay();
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

            Object resolved = GuidReferenceUtility.ResolveTarget(property, TargetType);
            Field.showMixedValue = property.hasMultipleDifferentValues;
            Field.SetValueWithoutNotify(resolved);
            Field.tooltip = null;

            if (GuidReferenceUtility.GetGuid(property) != default && !resolved && !property.hasMultipleDifferentValues)
            {
                ShowUnresolvedTarget(property);
            }
        }

        /// <summary>
        ///     Writes the saved name and scene directly into the field's label, because the field shows "None" for a
        ///     null value.
        /// </summary>
        private void ShowUnresolvedTarget(SerializedProperty property)
        {
            (string text, string iconName, string tooltip) = GuidReferenceUtility.DescribeUnresolvedTarget(property);
            if (Field.Q<Label>(className: DisplayLabelClass) is { } display)
            {
                display.text = text;
            }

            if (Field.Q<Image>(className: DisplayIconClass) is { } icon)
            {
                icon.image = EditorGUIUtility.IconContent(iconName).image;
            }

            Field.tooltip = tooltip;
        }

        private void BuildContextMenu(ContextualMenuPopulateEvent evt)
        {
            SerializedProperty property = FindProperty();
            if (property == null)
            {
                return;
            }

            GUID guid = GuidReferenceUtility.GetGuid(property);
            string scenePath = GuidReferenceUtility.GetTargetScenePath(property);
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
