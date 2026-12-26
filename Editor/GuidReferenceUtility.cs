using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using GUID = UnityEngine.GUID;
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
        ///     Returns the label of a reference's field. For an element of a list, Unity uses the first text in it, which
        ///     would be the GUID here.
        /// </summary>
        internal static string GetLabel(SerializedProperty property, string label)
        {
            string path = property.propertyPath;
            return path.EndsWith("]", StringComparison.Ordinal) && GUID.TryParse(label, out GUID guid) && guid == GetGuid(property)
                ? $"Element {path.Substring(path.LastIndexOf('[') + 1).TrimEnd(']')}"
                : label;
        }

        /// <summary>
        ///     Returns the path of the scene that the target is in now, or null if it isn't known. If the target was moved,
        ///     the reference still stores its old scene, but the registry of the new one lists it.
        /// </summary>
        internal static string GetTargetScenePath(SerializedProperty property)
        {
            string stored = GetCachedScenePath(property);
            string[] listing = GuidReferenceIndex.Existing?.FindScenesListing(GetGuid(property)) ?? Array.Empty<string>();
            return listing.Length == 0 || listing.Contains(stored) ? stored : listing[0];
        }

        /// <summary>Returns the object that the reference points to, or null if it doesn't resolve.</summary>
        internal static Object ResolveTarget(SerializedProperty property, Type targetType)
        {
            GUID guid = GetGuid(property);
            Object resolved = guid == default ? null : GuidLookup.ResolveAs(guid, targetType, cachedTarget: GetCachedTarget(property));
            return resolved ? resolved : null;
        }

        /// <summary>
        ///     Returns the text, icon and tooltip that a field shows for a reference that doesn't resolve.
        /// </summary>
        internal static (string Text, string Icon, string Tooltip) DescribeUnresolvedTarget(SerializedProperty property)
        {
            string name = GetCachedName(property);
            string target = string.IsNullOrEmpty(name) ? "Unknown object" : name;
            string scenePath = GetTargetScenePath(property);
            string sceneName = Path.GetFileNameWithoutExtension(scenePath);
            if (scenePath != null && SceneManager.GetSceneByPath(scenePath).isLoaded)
            {
                return ($"{target} (missing)", "console.erroricon.sml",
                    "This cross scene reference doesn't work, because its object was deleted or can't be found any more.");
            }

            return (scenePath == null ? $"{target} (missing)" : $"{target} (in {sceneName}, not loaded)", "console.warnicon.sml",
                $"Open {sceneName ?? "its scene"} to resolve this cross scene reference.");
        }

        /// <summary>
        ///     Points the reference at <paramref name="obj" />, or clears it if <paramref name="obj" /> is null. If the
        ///     object is in another scene, that scene isn't changed, so its file can be locked.
        /// </summary>
        internal static bool TryAssignTarget(SerializedProperty property, Object obj, out string reason)
        {
            using (new UndoGroup("Assign Cross Scene Reference"))
            {
                SerializedObject owner = property.serializedObject;
                if (!obj)
                {
                    ClearReference(property);
                    owner.ApplyModifiedProperties();
                    reason = null;
                    return true;
                }

                if (!GuidUtility.TryGetOrComputeGuid(obj, out GUID guid, out reason))
                {
                    return false;
                }

                // When a scene is copied, the copy only loses the references to GUIDs that its registry lists, so a
                // reference within a scene needs an entry.
                if (IsInSceneOfAny(obj, owner.targetObjects))
                {
                    GuidUtility.AddGuidToRegistry(obj, guid);
                }

                (string cachedTarget, string cachedName) = DescribeTarget(guid, obj);
                property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = guid.ToString();
                property.FindPropertyRelative(GuidReferenceBase.CachedTargetField).stringValue = cachedTarget;
                property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue = cachedName;
                owner.ApplyModifiedProperties();
                ReferencedObjects.AddAssignedTarget(cachedTarget, obj);
                return true;
            }
        }

        private static bool IsInSceneOfAny(Object obj, Object[] owners)
        {
            return SceneObjects.TryGetScene(obj, out Scene scene) &&
                   owners.Any(owner => SceneObjects.TryGetScene(owner, out Scene ownerScene) && ownerScene == scene);
        }

        /// <summary>Returns the two texts that a reference stores in the Editor to describe its target.</summary>
        internal static (string CachedTarget, string CachedName) DescribeTarget(GUID guid, Object obj)
        {
            return (CachedTarget.FormatReferenceLine(guid, obj), EditorGUIUtility.ObjectContent(obj, obj.GetType()).text);
        }

        internal static void ClearReference(SerializedProperty property)
        {
            property.FindPropertyRelative(GuidReferenceBase.GuidField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedTargetField).stringValue = string.Empty;
            property.FindPropertyRelative(GuidReferenceBase.CachedNameField).stringValue = string.Empty;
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
            foreach (MonoBehaviour behaviour in GetBehaviours(scene.GetRootGameObjects()))
            {
                using var serializedObject = new SerializedObject(behaviour);
                int before = cleared;
                foreach (SerializedProperty reference in FindReferences(serializedObject, guids))
                {
                    ClearReference(reference);
                    cleared++;
                }

                if (cleared > before)
                {
                    serializedObject.ApplyModifiedPropertiesWithoutUndo();

                    // After "Save As", an undo would otherwise bring back references to the original scene.
                    Undo.ClearUndo(behaviour);
                }
            }

            return cleared;
        }

        /// <summary>
        ///     Returns which of the GUIDs a reference has right now. The index only knows how files were last saved, so
        ///     scenes and assets with unsaved changes are read from memory instead.
        /// </summary>
        internal static HashSet<GUID> FindUsedGuids(HashSet<GUID> guids)
        {
            HashSet<string> changedAssets = Resources.FindObjectsOfTypeAll<MonoBehaviour>()
                .Concat<Object>(Resources.FindObjectsOfTypeAll<ScriptableObject>())
                .Where(obj => EditorUtility.IsPersistent(obj) && EditorUtility.IsDirty(obj)).Select(AssetDatabase.GetAssetPath).ToHashSet();
            var used = new HashSet<GUID>();
            if (GuidReferenceIndex.Existing is { } index)
            {
                foreach ((string path, FileGuids file) in index.Files)
                {
                    GUID[] found = file.References.Select(target => target.Guid).Where(guids.Contains).ToArray();
                    if (found.Length > 0 && !changedAssets.Contains(path) && !SceneManager.GetSceneByPath(path).isDirty)
                    {
                        used.UnionWith(found);
                    }
                }
            }

            HashSet<string> missing = guids.Where(guid => !used.Contains(guid)).Select(guid => guid.ToString()).ToHashSet();
            if (missing.Count == 0)
            {
                return used;
            }

            IEnumerable<Object> holders = changedAssets.SelectMany(LoadHolders);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && scene.isDirty)
                {
                    holders = holders.Concat(GetBehaviours(scene.GetRootGameObjects()));
                }
            }

            foreach (Object holder in holders)
            {
                using var serializedObject = new SerializedObject(holder);
                used.UnionWith(FindReferences(serializedObject, missing).Select(GetGuid));
            }

            return used;
        }

        /// <summary>
        ///     Returns the objects in a prefab or another asset that can have references, without the missing scripts.
        /// </summary>
        internal static IEnumerable<Object> LoadHolders(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            return prefab ? GetBehaviours(prefab) : AssetDatabase.LoadAllAssetsAtPath(path).Where(asset => asset);
        }

        /// <summary>Returns the scripts on the GameObjects and their children, without the missing ones.</summary>
        internal static IEnumerable<MonoBehaviour> GetBehaviours(params GameObject[] roots)
        {
            return roots.SelectMany(root => root.GetComponentsInChildren<MonoBehaviour>(true)).Where(behaviour => behaviour);
        }

        /// <summary>Finds the object's references that use one of the GUIDs, at any depth.</summary>
        internal static IEnumerable<SerializedProperty> FindReferences(SerializedObject serializedObject, ICollection<string> guids)
        {
            SerializedProperty iterator = serializedObject.GetIterator();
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
                if (reference is { propertyType: SerializedPropertyType.Generic or SerializedPropertyType.ManagedReference } &&
                    reference.boxedValue is GuidReferenceBase)
                {
                    yield return reference;
                }
            }
        }
    }
}
