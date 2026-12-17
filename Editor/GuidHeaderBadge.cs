using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
///     Draws a badge in the inspector header of every component on a GameObject that has a <see cref="GuidComponent" />.
///     The badge shows whether the component has a guid.
/// </summary>
[InitializeOnLoad]
internal static class GuidHeaderBadge
{
    private static readonly GUIContent Content = new GUIContent();
    private static Texture _linkedIcon;
    private static Texture _unlinkedIcon;

    static GuidHeaderBadge()
    {
        EditorHeaderItemUtility.Register(Draw);
    }

    private static bool Draw(Rect rect, Object[] targets)
    {
        bool allHaveGuid = true;
        bool isGameObjectGuid = false;
        SerializableGuid guid = default;
        foreach (Object target in targets)
        {
            // A GuidComponent without a GameObject guid is not in use, as in a prefab asset.
            if (target is not Component component || !component ||
                !component.TryGetComponent(out GuidComponent guidComponent) ||
                guidComponent.transformGuid == null ||
                guidComponent.transformGuid.serializableGuid == SerializableGuid.Empty)
            {
                return false;
            }

            allHaveGuid &= TryGetGuid(guidComponent, component, out guid, out isGameObjectGuid);
        }

        if (!_linkedIcon)
        {
            _linkedIcon = EditorGUIUtility.IconContent("Linked").image;
            _unlinkedIcon = EditorGUIUtility.IconContent("UnLinked").image;
        }

        Content.image = allHaveGuid ? _linkedIcon : _unlinkedIcon;

        // Only build the tooltip while it can be shown, this runs for every header on every GUI event.
        Content.tooltip = !rect.Contains(Event.current.mousePosition)
            ? string.Empty
            : GetTooltip(targets.Length, allHaveGuid, isGameObjectGuid, guid);

        GUI.Label(rect, Content, EditorStyles.iconButton);
        return true;
    }

    private static string GetTooltip(int targetCount, bool allHaveGuid, bool isGameObjectGuid, SerializableGuid guid)
    {
        if (targetCount > 1)
        {
            return allHaveGuid ? "All selected components have a Guid." : "Not all selected components have a Guid.";
        }

        if (!allHaveGuid)
        {
            return "No Guid assigned.";
        }

        return isGameObjectGuid ? $"Game Object Guid: {guid}" : $"Guid: {guid}";
    }

    private static bool TryGetGuid(GuidComponent guidComponent, Component component, out SerializableGuid guid,
        out bool isGameObjectGuid)
    {
        // These two cannot have a guid of their own, they stand for the GameObject.
        isGameObjectGuid = component is Transform || component is GuidComponent;
        if (isGameObjectGuid)
        {
            guid = guidComponent.transformGuid.serializableGuid;
            return true;
        }

        // Read the list directly: the public getters may initialize the GuidComponent, which must not happen while drawing.
        foreach (ComponentGuid componentGuid in guidComponent.componentGuids)
        {
            if (componentGuid.CachedComponent == component)
            {
                guid = componentGuid.serializableGuid;
                return true;
            }
        }

        guid = default;
        return false;
    }
}
