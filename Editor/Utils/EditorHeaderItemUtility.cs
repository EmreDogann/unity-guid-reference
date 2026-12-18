using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Adds icon-sized items to the header of every inspected component.
    /// </summary>
    /// <remarks>
    ///     Unity draws those icons from methods marked with its internal <c>[EditorHeaderItem]</c> attribute.
    /// </remarks>
    internal static class EditorHeaderItemUtility
    {
        /// <summary>
        ///     Draws one header item.
        /// </summary>
        /// <returns>
        ///     True if the item was drawn and the slot is taken. False to leave the slot to the next item.
        /// </returns>
        internal delegate bool HeaderItem(Rect rect, Object[] targets);

        private static readonly FieldInfo ItemsField = typeof(EditorGUIUtility).GetField("s_EditorHeaderItemsMethods",
            BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly Type ItemDelegateType =
            typeof(EditorGUIUtility).GetNestedType("HeaderItemDelegate", BindingFlags.NonPublic);

        private static readonly List<Delegate> Items = new List<Delegate>();
        private static IList _injectedList;

        internal static void Register(HeaderItem item)
        {
            Delegate itemDelegate = null;
            if (ItemsField != null && ItemDelegateType != null && typeof(IList).IsAssignableFrom(ItemsField.FieldType))
            {
                itemDelegate = Delegate.CreateDelegate(ItemDelegateType, item.Target, item.Method, false);
            }

            if (itemDelegate == null)
            {
                Debug.LogWarning(
                    $"[{nameof(EditorHeaderItemUtility)}] Unity's inspector header internals have changed, header items are not drawn.");
                return;
            }

            Items.Add(itemDelegate);
            _injectedList?.Add(itemDelegate);

            if (Items.Count == 1)
            {
                EditorApplication.update += InjectIntoNewList;
            }
        }

        // Unity builds its list the first time a header is drawn, and discards it on every code reload. There is no
        // callback for either, so this waits for a list that doesn't hold the items yet.
        private static void InjectIntoNewList()
        {
            if (!(ItemsField.GetValue(null) is IList list) || ReferenceEquals(list, _injectedList))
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
}
