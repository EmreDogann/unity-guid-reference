using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     A badge in the title bar of every component of a scene GameObject, showing whether it has a GUID. The
    ///     GameObject's badge is shown in the Transform header. Clicking it opens <see cref="GuidBadgePopup" />.
    /// </summary>
    [InitializeOnLoad]
    internal static class GuidHeaderBadge
    {
        private static readonly GUIContent Content = new GUIContent();

        // Why each component can't have a GUID, or null; finding out reads its GlobalObjectId, which is slow.
        private static readonly Dictionary<EntityId, string> Refusals = new Dictionary<EntityId, string>();
        private static int _cacheVersion = -1;
        private static Texture _linkedIcon;
        private static Texture _unlinkedIcon;

        static GuidHeaderBadge()
        {
            EditorHeaderItemUtility.Register(Draw);

            // Undo and redo change GuidRegistryUtility.Version, which TryGetState checks.
            EditorApplication.hierarchyChanged += Refusals.Clear;
            EditorSceneManager.sceneSaved += _ => Refusals.Clear();
        }

        private static bool Draw(Rect rect, Object[] targets)
        {
            if (!TryGetState(targets, out bool allHaveGuid, out string refusal))
            {
                return false;
            }

            if (!_linkedIcon)
            {
                _linkedIcon = EditorGUIUtility.IconContent("Linked").image;
                _unlinkedIcon = EditorGUIUtility.IconContent("UnLinked").image;
            }

            // A refusal is only found for a target without a GUID, so a refused badge is never a linked one.
            Content.image = allHaveGuid ? _linkedIcon : _unlinkedIcon;
            Content.tooltip = refusal ?? "GUID";

            using (new EditorGUI.DisabledScope(refusal != null))
            {
                if (GUI.Button(rect, Content, EditorStyles.iconButton))
                {
                    PopupWindow.Show(rect, new GuidBadgePopup(targets));
                }
            }

            return true;
        }

        /// <summary>
        ///     False where no badge is needed: assets, Prefab Mode, the registry, or anything not a component. A target
        ///     that can't have a GUID in its current state, such as in an unsaved scene, gets a disabled badge.
        /// </summary>
        internal static bool TryGetState(Object[] targets, out bool allHaveGuid, out string refusal)
        {
            if (_cacheVersion != GuidRegistryUtility.Version)
            {
                Refusals.Clear();
                _cacheVersion = GuidRegistryUtility.Version;
            }

            allHaveGuid = true;
            refusal = null;
            foreach (Object target in targets)
            {
                if (target is not Component component || !GuidUtility.IsEligible(component, out _))
                {
                    return false;
                }

                if (!GuidUtility.HasGuid(component))
                {
                    allHaveGuid = false;
                    refusal ??= GetRefusal(component);
                }
            }

            return targets.Length > 0;
        }

        private static string GetRefusal(Component component)
        {
            EntityId id = component.GetEntityId();
            if (!Refusals.TryGetValue(id, out string refusal))
            {
                GuidUtility.CanCreateGuid(component, out refusal);
                Refusals.Add(id, refusal);
            }

            return refusal;
        }
    }
}
