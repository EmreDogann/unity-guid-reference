using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    internal static class GuidContextMenu
    {
        private const string CreateItem = "CONTEXT/Component/Create GUID";
        private const string CopyItem = "CONTEXT/Component/Copy GUID";

        // The Transform stands for its GameObject, which gets its GUID from the inspector header.
        internal static bool IsMenuTarget(Object context)
        {
            return context is Component component && component && !(component is Transform) &&
                   !(component is GuidRegistry);
        }

        // Enabled even where creation is refused, so that choosing it can say why.
        [MenuItem(CreateItem, true)]
        private static bool ValidateCreate(MenuCommand command)
        {
            return IsMenuTarget(command.context) && !GuidUtility.HasGuid(command.context);
        }

        [MenuItem(CreateItem, false, 1100)]
        private static void Create(MenuCommand command)
        {
            if (!GuidUtility.TryCreateGuid(command.context, out _, out string reason))
            {
                Debug.LogWarning($"Create GUID: {reason}", command.context);
                EditorWindow.focusedWindow?.ShowNotification(new GUIContent(reason));
            }
        }

        [MenuItem(CopyItem, true)]
        private static bool ValidateCopy(MenuCommand command)
        {
            return IsMenuTarget(command.context) && GuidUtility.HasGuid(command.context);
        }

        [MenuItem(CopyItem, false, 1101)]
        private static void Copy(MenuCommand command)
        {
            if (GuidUtility.TryGetMainGuid(command.context, out GUID guid))
            {
                EditorGUIUtility.systemCopyBuffer = guid.ToString();
            }
        }
    }
}
