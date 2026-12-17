#if COMPONENT_NAMES
using Sisus.ComponentNames;
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

[CustomEditor(typeof(GuidComponent))]
public class GuidComponentDrawer : Editor
{
    private GuidComponent _guidComp;
    private InspectorHeader _inspectorHeader;
    private VisualElement _componentGUIDsContainer;
    private DragAndDrop.HierarchyDropHandlerV2 _hierarchyDropHandler;

    // Hierarchy Drop handler to prevent dragging and dropping GuidComponent onto other Game Objects.
    private DragAndDropVisualMode HeaderHierarchyDropHandler(
        EntityId dropTargetEntityId,
        HierarchyDropFlags dropMode,
        Transform parentForDraggedObjects,
        bool perform)
    {
        GuidComponent draggedObject = DragAndDrop.objectReferences[0] as GuidComponent;
        if (draggedObject)
        {
            return DragAndDropVisualMode.Rejected;
        }

        return DragAndDropVisualMode.None;
    }

    // SerializedProperty here only used for remembering the state of foldout:
    // https://discussions.unity.com/t/editorguilayout-foldout-no-way-to-remember-state/36422/6
    private SerializedProperty _transformGuidProp;
    private SerializedProperty _componentGuidsProp;

    public override VisualElement CreateInspectorGUI()
    {
        VisualElement root = new VisualElement();

        if (EditorApplication.isCompiling)
        {
            return root;
        }

        if (_hierarchyDropHandler == null ||
            !DragAndDrop.HasHandler(DragAndDropWindowTarget.hierarchy, _hierarchyDropHandler))
        {
            _hierarchyDropHandler = HeaderHierarchyDropHandler;
            DragAndDrop.AddDropHandlerV2(_hierarchyDropHandler);
        }

        root.RegisterCallback<AttachToPanelEvent>(_ => ObjectChangeEvents.changesPublished += ChangesPublished);
        root.RegisterCallback<DetachFromPanelEvent>(_ => ObjectChangeEvents.changesPublished -= ChangesPublished);

        _transformGuidProp = serializedObject.FindProperty(nameof(GuidComponent.transformGuid));
        _componentGuidsProp = serializedObject.FindProperty(nameof(GuidComponent.componentGuids));
        _guidComp = (GuidComponent)serializedObject.targetObject;

        CreateHeaderGUI(root);

        if (!_guidComp)
        {
            return root;
        }

        if (PrefabCheckerUtility.IsPartOfPrefabAssetOnly(_guidComp) || PrefabCheckerUtility.IsInPrefabStage(_guidComp))
        {
            HelpBox helpBox = new HelpBox(
                "Guid Components do not work in prefab assets.\nHowever, instances of prefabs in a scene will receive the correct guid information.",
                HelpBoxMessageType.Warning);
            root.Add(helpBox);
        }
        else
        {
            root.styleSheets.Add(StyleSheetUtility.GuidComponentStyle);

            VisualElement element = new VisualElement
            {
                focusable = true,
                delegatesFocus = true,
                style =
                {
                    flexDirection = FlexDirection.Row
                }
            };

            element.RegisterCallback<GeometryChangedEvent>(_ => { element.MarkDirtyRepaint(); });

            TextField textField = new TextField("Game Object")
            {
                isReadOnly = true,
                style =
                {
                    // This is required when parented to an empty Visual Element, otherwise the children inside that
                    // will not change layout when it resizes, and therefore not compute the new aligned field values.
                    flexGrow = 1
                }
            };
            textField.AddToClassList(TextField.alignedFieldUssClassName);
            textField.AddToClassList("guid-component__guid-text-field");
            textField.SetValueWithoutNotify(_guidComp.transformGuid.serializableGuid.ToString());

            Image icon = new Image { image = EditorGUIUtility.ObjectContent(null, typeof(GameObject)).image };
            icon.name = "guid-component-icon";
            element.Add(icon);
            element.Add(textField);

            root.Add(element);

            // "-2" will account for the two components we always know will be present, but do not want to check for,
            // those being: Transform & GuidComponent
            if (_guidComp.GetComponentGuids().Count > 0 || _guidComp.gameObject.GetComponentCount() - 2 > 0)
            {
                Foldout foldout = new Foldout
                {
                    text = "Components",
                    value = _transformGuidProp.isExpanded,
                    toggleOnLabelClick = true,
                    style = { unityFontStyleAndWeight = FontStyle.Bold }
                };
                foldout.contentContainer.style.unityFontStyleAndWeight = FontStyle.Normal;
                root.Add(foldout);

                _componentGUIDsContainer = foldout.contentContainer;

                // Populate rows
                RebuildGuidList(foldout.contentContainer);

                // Persist expansion state
                foldout.RegisterValueChangedCallback(evt =>
                {
                    if (evt.newValue)
                    {
                        _transformGuidProp.isExpanded = evt.newValue;

                        foldout.contentContainer.Clear();
                        RebuildGuidList(foldout.contentContainer);
                    }
                });
            }
        }

        return root;
    }

    private void ChangesPublished(ref ObjectChangeEventStream stream)
    {
        // Orphaned guids need no bookkeeping here: an entry whose component was removed simply reads as orphaned
        // (ComponentGuid.IsOrphaned), so any structure/property change only requires redrawing the list.
        bool needsComponentListRebuilding = false;
        for (int i = 0; i < stream.length && !needsComponentListRebuilding; ++i)
        {
            ObjectChangeKind type = stream.GetEventType(i);
            needsComponentListRebuilding = type == ObjectChangeKind.ChangeGameObjectStructure || // Component added/removed.
                                           type == ObjectChangeKind.ChangeGameObjectOrComponentProperties; // Properties or component order changed.
        }

        if (needsComponentListRebuilding && _guidComp && _componentGUIDsContainer != null)
        {
            RebuildGuidList(_componentGUIDsContainer);
        }
    }

    private const string OrphanTooltip =
        "Orphaned: the component this guid was assigned to is missing.\n" +
        "Rebind it to a component on this GameObject, or delete the guid.";

    private void RebuildGuidList(VisualElement parent)
    {
        parent.Clear();

        var rows = new List<(VisualElement element, int index)>();
        var boundComponents = new HashSet<Component>();
        var orphanedGuids = new List<ComponentGuid>();

        foreach (ComponentGuid componentGuid in _guidComp.GetComponentGuids())
        {
            if (componentGuid.IsOrphaned)
            {
                orphanedGuids.Add(componentGuid);
                continue;
            }

            boundComponents.Add(componentGuid.CachedComponent);
            rows.Add((CreateBoundRow(componentGuid), componentGuid.CachedComponent.GetComponentIndex()));
        }

        foreach (Component component in GetUnboundComponents(boundComponents))
        {
            rows.Add((CreateCandidateRow(component), component.GetComponentIndex()));
        }

        foreach ((VisualElement element, int index) row in rows.OrderBy(row => row.index))
        {
            parent.Add(row.element);
        }

        if (orphanedGuids.Count > 0)
        {
            VisualElement separator = new VisualElement
            {
                enabledSelf = false,
                focusable = false
            };
            separator.AddToClassList("horizontal-separator");
            parent.Add(separator);
        }

        foreach (ComponentGuid orphanedGuid in orphanedGuids)
        {
            parent.Add(CreateOrphanRow(orphanedGuid));
        }
    }

    // Components on this GameObject that can be given a guid: not excluded, not a missing script, and not bound already.
    private IEnumerable<Component> GetUnboundComponents(HashSet<Component> boundComponents)
    {
        foreach (Component component in _guidComp.GetComponents<Component>())
        {
            // Missing scripts show up as null entries.
            if (!component || boundComponents.Contains(component))
            {
                continue;
            }

            Type componentType = component.GetType();
            if (GuidComponentExcluders.Excluders.Exists(excluded => excluded.IsAssignableFrom(componentType)))
            {
                continue;
            }

            yield return component;
        }
    }

    private static string GetComponentLabel(Component component)
    {
#if COMPONENT_NAMES
        return component.GetName();
#else
        return ObjectNames.NicifyVariableName(component.GetType().Name);
#endif
    }

    private static string GetTypeLabel(string typeName)
    {
        return string.IsNullOrEmpty(typeName) ? "Unknown Component" : ObjectNames.NicifyVariableName(typeName);
    }

    private static VisualElement CreateRow()
    {
        return new VisualElement
        {
            style = { flexDirection = FlexDirection.Row }
        };
    }

    private static Image CreateIcon(Texture image)
    {
        return new Image
        {
            image = image,
            name = "guid-component-icon"
        };
    }

    private static Button CreateRowButton(string tooltip, string iconName, string className, Action onClick)
    {
        Button button = new Button(onClick)
        {
            name = "guid-component-button",
            tooltip = tooltip,
            style = { backgroundImage = (StyleBackground)EditorGUIUtility.IconContent(iconName).image }
        };
        button.AddToClassList(className);
        return button;
    }

    private VisualElement CreateBoundRow(ComponentGuid componentGuid)
    {
        VisualElement element = CreateRow();

        TextField guidField = new TextField(GetComponentLabel(componentGuid.CachedComponent))
        {
            isDelayed = true,
            isReadOnly = true,
            style = { flexGrow = 1 }
        };
        guidField.AddToClassList(TextField.alignedFieldUssClassName);
        guidField.AddToClassList("guid-component__guid-text-field");
        guidField.SetValueWithoutNotify(componentGuid.serializableGuid.ToString());

        SerializableGuid guid = componentGuid.serializableGuid;
        guidField.contentContainer.Add(CreateRowButton(
            "Unbind Guid\nThe guid is kept as orphaned, so it can be rebound later.", "Toolbar Minus",
            "remove-button", () => UnbindGuid(guid)));

        element.Add(CreateIcon(EditorGUIUtility.ObjectContent(null, componentGuid.CachedComponent.GetType()).image));
        element.Add(guidField);
        return element;
    }

    private VisualElement CreateCandidateRow(Component component)
    {
        VisualElement element = CreateRow();

        TextField labelField = new TextField(GetComponentLabel(component))
        {
            enabledSelf = false,
            isReadOnly = true,
            style = { flexGrow = 1 }
        };
        labelField.AddToClassList(TextField.alignedFieldUssClassName);

        element.Add(CreateIcon(EditorGUIUtility.ObjectContent(null, component.GetType()).image));
        element.Add(labelField);
        element.Add(CreateRowButton("Assign Guid", "Toolbar Plus", "add-button", () => AssignNewGuid(component)));
        return element;
    }

    private VisualElement CreateOrphanRow(ComponentGuid orphanedGuid)
    {
        VisualElement element = CreateRow();
        element.tooltip = OrphanTooltip;

        TextField guidField = new TextField($"{GetTypeLabel(orphanedGuid.TypeName)} (missing)")
        {
            isReadOnly = true,
            style = { flexGrow = 1 }
        };
        guidField.AddToClassList(TextField.alignedFieldUssClassName);
        guidField.AddToClassList("guid-component__guid-text-field");
        guidField.AddToClassList("guid-component__orphan");
        guidField.SetValueWithoutNotify(orphanedGuid.serializableGuid.ToString());

        SerializableGuid guid = orphanedGuid.serializableGuid;
        string typeName = orphanedGuid.TypeName;

        Button rebindButton = null;
        rebindButton = CreateRowButton("Rebind Guid to a Component", "_Popup", "remove-button",
            () => ShowRebindMenu(rebindButton, guid, typeName));
        rebindButton.AddToClassList("rebind-button");

        guidField.contentContainer.Add(rebindButton);
        guidField.contentContainer.Add(CreateRowButton("Delete Orphaned Guid", "Close", "remove-button",
            () => DeleteGuid(guid)));

        element.Add(CreateIcon(EditorGUIUtility.IconContent("Error").image));
        element.Add(guidField);
        return element;
    }

    private void ShowRebindMenu(VisualElement anchor, SerializableGuid guid, string typeName)
    {
        var boundComponents = new HashSet<Component>();
        foreach (ComponentGuid componentGuid in _guidComp.componentGuids)
        {
            if (!componentGuid.IsOrphaned)
            {
                boundComponents.Add(componentGuid.CachedComponent);
            }
        }

        var candidates = GetUnboundComponents(boundComponents).ToList();
        var matching = candidates.Where(c => c.GetType().Name == typeName).ToList();
        var others = candidates.Where(c => c.GetType().Name != typeName).ToList();

        GenericMenu menu = new GenericMenu();
        if (candidates.Count == 0)
        {
            menu.AddDisabledItem(new GUIContent("No unassigned components on this GameObject"));
        }

        AddRebindItems(menu, matching, candidates, guid, typeName);
        if (matching.Count > 0 && others.Count > 0)
        {
            menu.AddSeparator("");
        }

        AddRebindItems(menu, others, candidates, guid, typeName);
        menu.DropDown(anchor.worldBound);
    }

    private void AddRebindItems(GenericMenu menu, List<Component> components, List<Component> allCandidates,
        SerializableGuid guid, string typeName)
    {
        foreach (Component component in components)
        {
            string label = GetComponentLabel(component);
            // Disambiguate several components of the same type by their position on the GameObject.
            if (allCandidates.Count(c => c.GetType() == component.GetType()) > 1)
            {
                label += $" (#{component.GetComponentIndex()})";
            }

            menu.AddItem(new GUIContent(label), false, () => RebindGuid(guid, typeName, component));
        }
    }

    private void AssignNewGuid(Component component)
    {
        serializedObject.Update();

        int newIndex = _componentGuidsProp.arraySize;
        _componentGuidsProp.InsertArrayElementAtIndex(newIndex);
        SerializedProperty elementProp = _componentGuidsProp.GetArrayElementAtIndex(newIndex);
        elementProp.FindPropertyRelative("serializableGuid").boxedValue = SerializableGuid.Empty;
        SetGuidFields(elementProp, component, _guidComp.gameObject);

        Undo.SetCurrentGroupName("Assign Guid to Component");
        serializedObject.ApplyModifiedProperties();
    }

    private void UnbindGuid(SerializableGuid guid)
    {
        serializedObject.Update();

        int idx = FindComponentGuidIndex(_componentGuidsProp, guid);
        if (idx >= 0)
        {
            _componentGuidsProp.GetArrayElementAtIndex(idx).FindPropertyRelative("cachedComponent")
                .objectReferenceValue = null;

            serializedObject.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("Unbind Guid from Component");
        }
    }

    private void RebindGuid(SerializableGuid guid, string previousTypeName, Component component)
    {
        if (!_guidComp || !component)
        {
            return;
        }

        string newTypeName = component.GetType().Name;
        if (!string.IsNullOrEmpty(previousTypeName) && previousTypeName != newTypeName &&
            !EditorUtility.DisplayDialog("Rebind Guid",
                $"This guid was assigned to a {GetTypeLabel(previousTypeName)}, but {GetTypeLabel(newTypeName)} is a different type.\n\n" +
                $"GuidReference fields pointing at this guid that expect a {GetTypeLabel(previousTypeName)} " +
                "will stop resolving if the new component is not of that type.\n\nRebind anyway?",
                "Rebind", "Cancel"))
        {
            return;
        }

        serializedObject.Update();

        int idx = FindComponentGuidIndex(_componentGuidsProp, guid);
        if (idx >= 0)
        {
            SetGuidFields(_componentGuidsProp.GetArrayElementAtIndex(idx), component, _guidComp.gameObject);

            serializedObject.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("Rebind Guid to Component");
        }
    }

    private void DeleteGuid(SerializableGuid guid)
    {
        serializedObject.Update();

        int idx = FindComponentGuidIndex(_componentGuidsProp, guid);
        if (idx >= 0)
        {
            // Remove from the mappings first, otherwise reconciliation in OnValidate would restore the entry.
            ComponentGuid componentGuid = _guidComp.componentGuids.Find(g => g.serializableGuid == guid);
            if (componentGuid != null)
            {
                GuidComponent.MappingsHandler?.RemoveComponentGuid(componentGuid);
            }

            _componentGuidsProp.DeleteArrayElementAtIndex(idx);

            serializedObject.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("Delete Orphaned Guid");
        }
    }

    private static int FindComponentGuidIndex(SerializedProperty arrayProp, SerializableGuid guid)
    {
        for (int i = 0; i < arrayProp.arraySize; i++)
        {
            SerializedProperty guidProp = arrayProp.GetArrayElementAtIndex(i).FindPropertyRelative("serializableGuid");
            if ((SerializableGuid)guidProp.boxedValue == guid)
            {
                return i;
            }
        }

        return -1;
    }

    // Duplicate logic from ComponentGuid.CachedComponent & ComponentGuid.OwningGameObject property setters to work
    // within the SerializedObject flow for Undo/Redo, Prefab modifications, etc.
    // Annoying I have to duplicate this logic, but it's recommended to work with SerializedObject's in custom editors.
    private static void SetGuidFields(SerializedProperty elementProp, Component newOwner,
        GameObject owningGameObject)
    {
        elementProp.FindPropertyRelative("cachedComponent").objectReferenceValue = newOwner;
        elementProp.FindPropertyRelative("owningGameObject").objectReferenceValue = owningGameObject;

        GlobalObjectId componentId = GlobalObjectId.GetGlobalObjectIdSlow(newOwner);
        if (componentId.identifierType == 2)
        {
            elementProp.FindPropertyRelative("globalComponentId").stringValue = componentId.ToString();
        }
        else if (componentId.identifierType != 0)
        {
            // identifierType 0 = Null/transient (e.g. mid-prefab reimport) — skip silently,
            // the existing GlobalComponentId remains valid.
            Debug.LogError(
                "[GuidComponent] Error: ComponentGuids can only be created for scene game objects! Setting to empty.");
            elementProp.FindPropertyRelative("globalComponentId").stringValue = string.Empty;
        }

        GlobalObjectId gameObjectId = GlobalObjectId.GetGlobalObjectIdSlow(owningGameObject);
        if (gameObjectId.identifierType == 2)
        {
            elementProp.FindPropertyRelative("globalGameObjectId").stringValue = gameObjectId.ToString();
        }
        else if (gameObjectId.identifierType != 0)
        {
            // identifierType 0 = Null/transient (e.g. mid-prefab reimport) — skip silently,
            // the existing GlobalComponentId remains valid.
            Debug.LogError(
                "[GuidComponent] Error: ComponentGuids can only be created for scene game objects! Setting to empty.");
            elementProp.FindPropertyRelative("globalGameObjectId").stringValue = string.Empty;
        }

        elementProp.FindPropertyRelative("typeName").stringValue = newOwner.GetType().Name;
    }

    // ---- Header GUI ----
    private static ProfilerMarker _createInspectorGUIProfileMarker =
        new ProfilerMarker($"{nameof(GuidComponentDrawer)}.{nameof(CreateInspectorGUI)}");

    private static readonly Type InspectorWindowType =
        typeof(EditorWindow).Assembly.GetType("UnityEditor.InspectorWindow");
    // We can also check for this if we want to render this UITK Header in the "Properties" inspector editor.
    // private static readonly Type PropertyEditorType =
    //     typeof(EditorWindow).Assembly.GetType("UnityEditor.PropertyEditor");
    private static readonly Type EditorElementType =
        typeof(EditorWindow).Assembly.GetType("UnityEditor.UIElements.EditorElement");

    private static readonly FieldInfo PropertyViewerField =
        typeof(Editor).GetField("m_PropertyViewer", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo EditorElementField =
        InspectorWindowType.GetField("m_EditorsElement", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo HeaderField =
        EditorElementType.GetField("m_Header", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo InspectorElementField =
        EditorElementType.GetField("m_InspectorElement", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo FooterElementField =
        EditorElementType.GetField("m_Footer", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo EditorTargetObjectField =
        EditorElementType.GetField("m_EditorTarget", BindingFlags.NonPublic | BindingFlags.Instance);

    private static readonly Action<VisualElement, Rect> DragRect =
        ReflectionUtility.BuildFieldSetter<VisualElement, Rect>(EditorElementType,
            "m_DragRect", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly Action<VisualElement, Rect> ContentRect =
        ReflectionUtility.BuildFieldSetter<VisualElement, Rect>(EditorElementType,
            "m_ContentRect", BindingFlags.NonPublic | BindingFlags.Instance);

    private VisualElement m_EditorsElement;
    private VisualElement EditorsElement => m_EditorsElement ??= GetEditorVisualElement();

    private VisualElement GetEditorVisualElement()
    {
        object propertyViewer = PropertyViewerField.GetValue(this);
        if (propertyViewer == null || propertyViewer.GetType() != InspectorWindowType)
        {
            return null;
        }

        VisualElement editorsElement = EditorElementField.GetValue(propertyViewer) as VisualElement;
        return editorsElement;
    }

    private void CreateHeaderGUI(VisualElement root)
    {
        using (_createInspectorGUIProfileMarker.Auto())
        {
            VisualElement inspectorRoot = EditorsElement;
            if (inspectorRoot == null)
            {
                return;
            }

            var foundAll = inspectorRoot.Children();
            foreach (VisualElement element in foundAll)
            {
                if (element.GetType() != EditorElementType)
                {
                    continue;
                }

                Object targetObject = EditorTargetObjectField.GetValue(element) as Object;
                if (targetObject is not GuidComponent)
                {
                    continue;
                }

                // Inject UI Toolkit header.
                root.RegisterCallback<AttachToPanelEvent>(_ =>
                {
                    element.RegisterCallback<DragUpdatedEvent>(evt =>
                    {
                        DragRect((VisualElement)evt.currentTarget, ((VisualElement)evt.currentTarget).layout);
                        ContentRect((VisualElement)evt.currentTarget, ((VisualElement)evt.currentTarget).layout);
                    });

                    void CustomContextMenuItems(GenericMenu menu)
                    {
                        if (PrefabUtility.IsPartOfPrefabInstance(_guidComp.gameObject) &&
                            PrefabUtility.IsAddedComponentOverride(_guidComp))
                        {
                            string assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(_guidComp);
                            string assetName = System.IO.Path.GetFileNameWithoutExtension(assetPath);

                            menu.AddItem(new GUIContent($"Added Component/Apply to Prefab '{assetName}'"),
                                false, () =>
                                {
                                    PrefabUtility.ApplyAddedComponent(_guidComp, assetPath,
                                        InteractionMode.UserAction);
                                });

                            menu.AddItem(new GUIContent("Added Component/Revert"), false, () =>
                            {
                                PrefabUtility.RevertAddedComponent(_guidComp, InteractionMode.UserAction);
                            });

                            menu.AddSeparator("");
                        }

                        menu.AddItem(new GUIContent("Duplicate"), false,
                            () => { Instantiate(_guidComp); });

                        menu.AddSeparator("");

                        menu.AddItem(new GUIContent("Remove Guid Component"), false,
                            () =>
                            {
                                if (!EditorUtility.DisplayDialog(
                                        "Remove Guid Component",
                                        "Removing GuidComponent will permanently lose all GUIDs assigned to this GameObject. This cannot be undone after saving.\n\nAre you sure you want to continue?",
                                        "Remove", "Cancel"))
                                {
                                    return;
                                }

                                Undo.DestroyObjectImmediate(_guidComp);
                            });
                    }

                    InspectorElement inspector = InspectorElementField.GetValue(element) as InspectorElement;
                    IMGUIContainer footer = FooterElementField.GetValue(element) as IMGUIContainer;
                    _inspectorHeader =
                        new InspectorHeader(serializedObject, inspector, footer,
                            new InspectorHeader.DrawSettings
                            {
                                DrawEnableToggle = false,
                                DrawHelpIcon = false,
                                DrawPresetIcon = false,
                                HeaderTitleOverride = "Guid",
                                CustomContextMenuItems = CustomContextMenuItems
                            });

                    // Do this when visual tree is mostly ready.
                    _inspectorHeader.RegisterCallback<GeometryChangedEvent>(evt =>
                    {
                        // Disabling the default IMGUI header. Won't delete it at the risk of some internal Unity logic expecting it to be present and therefore breaking internal contracts.
                        IMGUIContainer IMGUIHeader = HeaderField.GetValue(element) as IMGUIContainer;

                        _inspectorHeader.name = IMGUIHeader.name;
                        IMGUIHeader.name = "";

                        IMGUIHeader.visible = false;
                        IMGUIHeader.style.display = DisplayStyle.None;
                        IMGUIHeader.onGUIHandler = () => {};
                    });

                    element.Insert(0, _inspectorHeader);
                });

                root.RegisterCallback<DetachFromPanelEvent>(evt =>
                {
                    // Restore IMGUI settings, otherwise weird stuff happens. Like when reordering components,
                    // it seems that those components adopt the settings in this UITK header's *now* old spot, therefore having their headers disappear.
                    IMGUIContainer IMGUIHeader =
                        HeaderField.GetValue(_inspectorHeader.parent) as IMGUIContainer;
                    IMGUIHeader.visible = true;
                    IMGUIHeader.style.display = DisplayStyle.Flex;

                    _inspectorHeader.RemoveFromHierarchy();
                });

                break;
            }
        }
    }
}