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
        /// <summary>The type <paramref name="property" />'s reference resolves to.</summary>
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

        /// <summary>The path of the target's scene, or null if that's unknown or gone.</summary>
        internal static string GetCachedScenePath(SerializedProperty property)
        {
            CachedTarget.TryParse(GetCachedTarget(property), out CachedTarget target);
            string path = AssetDatabase.GUIDToAssetPath(target.Scene);
            return AssetDatabase.AssetPathExists(path) ? path : null;
        }

        /// <summary>
        ///     Points the reference at <paramref name="obj" />'s main GUID, created if it has none, or clears it for null.
        ///     The change is applied, in one Undo step with the GUID.
        /// </summary>
        internal static bool TryAssign(SerializedProperty property, Object obj, out string reason)
        {
            using (new UndoGroup("Assign GUID Reference"))
            {
                if (!obj)
                {
                    Clear(property);
                    reason = null;
                }
                else if (GuidUtility.TryCreateGuid(obj, out GUID guid, out reason))
                {
                    Write(property, guid, obj);
                }
                else
                {
                    return false;
                }

                property.serializedObject.ApplyModifiedProperties();
            }

            return true;
        }

        internal static void Clear(SerializedProperty property)
        {
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedTargetField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue = string.Empty;
        }

        private static void Write(SerializedProperty property, GUID guid, Object obj)
        {
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = guid.ToString();
            property.FindPropertyRelative(GuidReferenceBase.CachedTargetField).stringValue = CachedTarget.Describe(guid, obj);
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue =
                EditorGUIUtility.ObjectContent(obj, obj.GetType()).text;
        }

        /// <summary>
        ///     Clears the references inside <paramref name="scene" /> that hold one of <paramref name="guids" />.
        /// </summary>
        /// <returns>The number of references cleared.</returns>
        internal static int ClearReferences(Scene scene, ICollection<string> guids)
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
                    // Null for a missing script.
                    if (behaviour)
                    {
                        cleared += ClearReferences(behaviour, guids);
                    }
                }
            }

            return cleared;
        }

        private static int ClearReferences(Object obj, ICollection<string> guids)
        {
            using var serializedObject = new SerializedObject(obj);
            SerializedProperty iterator = serializedObject.GetIterator();
            int cleared = 0;
            bool enter = true;

            // Managed references can form a cycle.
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
                    Clear(reference);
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
