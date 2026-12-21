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

        internal static string GetCachedName(SerializedProperty property)
        {
            return property.FindPropertyRelative(GuidReferenceBase.CachedNameField)?.stringValue;
        }

        internal static SceneAsset GetCachedScene(SerializedProperty property)
        {
            return property.FindPropertyRelative(GuidReferenceBase.CachedSceneField)?.objectReferenceValue as SceneAsset;
        }

        /// <summary>
        ///     Points the reference at <paramref name="obj" />'s main GUID, or clears it for null, and applies the change.
        ///     Does nothing when the object has no GUID (<paramref name="needsGuid" />) or can never have one.
        /// </summary>
        internal static bool TryAssign(SerializedProperty property, Object obj, out string reason, out bool needsGuid)
        {
            needsGuid = false;
            if (!obj)
            {
                Clear(property);
                property.serializedObject.ApplyModifiedProperties();
                reason = null;
                return true;
            }

            if (!GuidUtility.IsEligible(obj, out reason))
            {
                return false;
            }

            if (!GuidUtility.TryGetMainGuid(obj, out GUID guid))
            {
                needsGuid = true;
                reason = $"'{obj.name}' has no GUID.";
                return false;
            }

            Write(property, guid, obj);
            property.serializedObject.ApplyModifiedProperties();
            return true;
        }

        /// <summary>
        ///     Creates <paramref name="obj" />'s GUID and points the reference at it.
        /// </summary>
        internal static bool TryCreateAndAssign(SerializedProperty property, Object obj, out string reason)
        {
            using (new UndoGroup("Assign GUID Reference"))
            {
                if (!GuidUtility.TryCreateGuid(obj, out GUID guid, out reason))
                {
                    return false;
                }

                Write(property, guid, obj);
                property.serializedObject.ApplyModifiedProperties();
            }

            return true;
        }

        internal static void Clear(SerializedProperty property)
        {
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedSceneField).objectReferenceValue = null;
        }

        private static void Write(SerializedProperty property, GUID guid, Object obj)
        {
            SceneObjects.TryGetScene(obj, out Scene scene);
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = guid.ToString();
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue =
                EditorGUIUtility.ObjectContent(obj, obj.GetType()).text;
            property.FindPropertyRelative(GuidReferenceBase.CachedSceneField).objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<SceneAsset>(scene.path);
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
            while (iterator.Next(true))
            {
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

        /// <summary>The object a reference to <paramref name="type" /> resolves to for <paramref name="target" />.</summary>
        internal static Object As(Object target, Type type)
        {
            if (!target)
            {
                return null;
            }

            if (type.IsInstanceOfType(target))
            {
                return target;
            }

            return target is GameObject go && type.IsInstanceOfType(go.transform) ? go.transform : null;
        }
    }
}
