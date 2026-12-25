using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Reads and writes serialized <see cref="GuidReferenceBase" /> fields.
    /// </summary>
    internal static class GuidReferenceUtility
    {
        internal static Type GetTargetType(SerializedProperty property)
        {
            return property.boxedValue is GuidReferenceBase reference ? reference.TargetType : typeof(GameObject);
        }

        internal static GUID GetGuid(SerializedProperty property)
        {
            SerializedProperty guid = property.FindPropertyRelative(GuidReferenceBase.GuidField);
            return guid != null && GUID.TryParse(guid.stringValue, out GUID parsed) ? parsed : default;
        }

        internal static string GetCachedTarget(SerializedProperty property)
        {
            return property.FindPropertyRelative(GuidReferenceBase.CachedTargetField)?.stringValue;
        }

        internal static string GetCachedName(SerializedProperty property)
        {
            return property.FindPropertyRelative(GuidReferenceBase.CachedNameField)?.stringValue;
        }

        /// <summary>
        ///     Returns the path of the target's scene, or null if the scene is unknown or no longer exists.
        /// </summary>
        internal static string GetCachedScenePath(SerializedProperty property)
        {
            CachedTarget.TryParseReferenceLine(GetCachedTarget(property), out CachedTarget target);
            string path = AssetDatabase.GUIDToAssetPath(target.Scene);
            return AssetDatabase.AssetPathExists(path) ? path : null;
        }

        /// <summary>
        ///     Points the reference at <paramref name="obj" />, or clears it if <paramref name="obj" /> is null. If the
        ///     object has no GUID yet, one is created in the same Undo step.
        /// </summary>
        internal static bool TryAssignTarget(SerializedProperty property, Object obj, out string reason)
        {
            using (new UndoGroup("Assign GUID Reference"))
            {
                if (!obj)
                {
                    ClearReference(property);
                    reason = null;
                }
                else if (GuidUtility.TryGetOrCreateGuid(obj, out GUID guid, out reason))
                {
                    WriteReference(property, guid, obj);
                }
                else
                {
                    return false;
                }

                property.serializedObject.ApplyModifiedProperties();
            }

            return true;
        }

        internal static void ClearReference(SerializedProperty property)
        {
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedTargetField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue = string.Empty;
        }

        private static void WriteReference(SerializedProperty property, GUID guid, Object obj)
        {
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = guid.ToString();
            property.FindPropertyRelative(GuidReferenceBase.CachedTargetField).stringValue = CachedTarget.FormatReferenceLine(guid, obj);
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue =
                EditorGUIUtility.ObjectContent(obj, obj.GetType()).text;
        }

        /// <summary>
        ///     Clears the references in the scene that use one of the GUIDs, and returns how many were cleared.
        /// </summary>
        internal static int ClearReferencesInScene(Scene scene, ICollection<string> guids)
        {
            if (guids.Count == 0)
            {
                return 0;
            }

            int cleared = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    // A component with a missing script is null.
                    if (behaviour)
                    {
                        cleared += ClearReferencesInObject(behaviour, guids);
                    }
                }
            }

            return cleared;
        }

        private static int ClearReferencesInObject(Object obj, ICollection<string> guids)
        {
            using var serializedObject = new SerializedObject(obj);
            SerializedProperty iterator = serializedObject.GetIterator();
            int cleared = 0;
            bool enter = true;

            // Managed references can form a cycle, so each of them is only entered once.
            var entered = new HashSet<long>();
            while (iterator.Next(enter))
            {
                enter = iterator.propertyType == SerializedPropertyType.Generic ||
                        (iterator.propertyType == SerializedPropertyType.ManagedReference && entered.Add(iterator.managedReferenceId));
                if (iterator.propertyType != SerializedPropertyType.String || iterator.name != GuidReferenceBase.GuidField ||
                    !guids.Contains(iterator.stringValue))
                {
                    continue;
                }

                string path = iterator.propertyPath;
                int parentEnd = path.LastIndexOf('.');
                if (parentEnd < 0)
                {
                    continue;
                }

                SerializedProperty reference = serializedObject.FindProperty(path.Substring(0, parentEnd));
                if (reference is { propertyType: SerializedPropertyType.Generic } && reference.boxedValue is GuidReferenceBase)
                {
                    ClearReference(reference);
                    cleared++;
                }
            }

            if (cleared > 0)
            {
                serializedObject.ApplyModifiedPropertiesWithoutUndo();
            }

            return cleared;
        }
    }
}
