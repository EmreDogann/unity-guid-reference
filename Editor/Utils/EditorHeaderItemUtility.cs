using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
///     Adds icon-sized items to the header of every inspected object, in the row that holds the help and preset icons.
/// </summary>
/// <remarks>
///     Unity draws those icons from methods marked with its internal <c>[EditorHeaderItem]</c> attribute. The attribute
///     can only be used from an assembly that Unity names in InternalsVisibleTo, and those names are shared between
///     plugins. This class instead adds delegates to the private list Unity builds from the attribute
///     (<c>EditorGUIUtility.s_EditorHeaderItemsMethods</c>), so it needs no special assembly name.
/// </remarks>
public static class EditorHeaderItemUtility
{
    /// <summary>
    ///     Draws one header item. Called for every header, on every GUI event.
    /// </summary>
    /// <param name="rect">The slot to draw in.</param>
    /// <param name="targets">The objects the header belongs to.</param>
    /// <returns>True if the item was drawn and the slot is taken. False to leave the slot to the next item.</returns>
    public delegate bool HeaderItem(Rect rect, Object[] targets);

    private static readonly FieldInfo ItemsField = typeof(EditorGUIUtility).GetField("s_EditorHeaderItemsMethods",
        BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly Type ItemDelegateType =
        typeof(EditorGUIUtility).GetNestedType("HeaderItemDelegate", BindingFlags.NonPublic);

    private static readonly List<Delegate> Items = new List<Delegate>();
    private static IList _injectedList;

    /// <summary>
    ///     Registers a header item. It is drawn to the left of the items Unity found through the attribute.
    /// </summary>
    public static void Register(HeaderItem item)
    {
        Delegate itemDelegate = null;
        if (ItemsField != null && ItemDelegateType != null && typeof(IList).IsAssignableFrom(ItemsField.FieldType))
        {
            itemDelegate = Delegate.CreateDelegate(ItemDelegateType, item.Target, item.Method, false);
        }

        if (itemDelegate == null)
        {
            Debug.LogWarning(
                $"[{nameof(EditorHeaderItemUtility)}] Unity's inspector header internals have changed, header items will not be drawn.");
            return;
        }

        Items.Add(itemDelegate);
        _injectedList?.Add(itemDelegate);

        if (Items.Count == 1)
        {
            EditorApplication.update += InjectIntoNewList;
        }
    }

    // Unity builds its list the first time a header is drawn, and discards it on every code reload.
    // There is no callback for either, so wait for a list that does not hold the items yet.
    private static void InjectIntoNewList()
    {
        if (ItemsField.GetValue(null) is not IList list || ReferenceEquals(list, _injectedList))
        {
            return;
        }

        foreach (Delegate item in Items)
        {
            list.Add(item);
        }

        _injectedList = list;
        InternalEditorUtility.RepaintAllViews();
    }
}
