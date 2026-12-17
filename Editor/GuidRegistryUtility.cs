using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Finds, creates and edits scene registries. Every change goes through <see cref="Undo" /> or
    ///     <see cref="SerializedObject" />, so it can be undone and dirties the scene like any other edit.
    /// </summary>
    internal static class GuidRegistryUtility
    {
        internal const string RegistryObjectName = "GuidRegistry";

        /// <summary>The scene's registry, or null if it has none.</summary>
        internal static GuidRegistry GetRegistry(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return null;
            }

            // Hidden objects are roots like any other, so GetRootGameObjects includes the registry.
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.TryGetComponent(out GuidRegistry registry))
                {
                    return registry;
                }
            }

            return null;
        }

        /// <summary>
        ///     The scene's registry, created if it has none: a hidden root GameObject that is not a prefab, saved
        ///     with the scene.
        /// </summary>
        internal static GuidRegistry GetOrCreateRegistry(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                throw new ArgumentException("The scene must be loaded.", nameof(scene));
            }

            GuidRegistry registry = GetRegistry(scene);
            if (registry)
            {
                return registry;
            }

            GameObject go = new GameObject(RegistryObjectName) { hideFlags = HideFlags.HideInHierarchy };
            SceneManager.MoveGameObjectToScene(go, scene);
            registry = go.AddComponent<GuidRegistry>();

            Undo.RegisterCreatedObjectUndo(go, "Create GUID Registry");
            return registry;
        }

        /// <summary>
        ///     Adds an entry at its sorted place. The target must be a GameObject or component in the registry's
        ///     scene.
        /// </summary>
        internal static void AddEntry(GuidRegistry registry, GUID guid, Object target)
        {
            if (!TryGetScene(target, out Scene targetScene) || targetScene != registry.gameObject.scene)
            {
                throw new ArgumentException("The target must be a GameObject or component in the registry's scene.",
                    nameof(target));
            }

            string guidText = guid.ToString();
            SerializedObject serializedRegistry = new SerializedObject(registry);
            SerializedProperty entries = serializedRegistry.FindProperty(nameof(GuidRegistry.entries));

            int index = FindInsertIndex(entries, guidText);
            entries.InsertArrayElementAtIndex(index);

            SerializedProperty entry = entries.GetArrayElementAtIndex(index);
            entry.FindPropertyRelative(nameof(GuidRegistry.Entry.guid)).stringValue = guidText;
            entry.FindPropertyRelative(nameof(GuidRegistry.Entry.target)).objectReferenceValue = target;
            entry.FindPropertyRelative(nameof(GuidRegistry.Entry.typeName)).stringValue = target.GetType().FullName;
            entry.FindPropertyRelative(nameof(GuidRegistry.Entry.label)).stringValue = GetLabel(target);
            entry.FindPropertyRelative(nameof(GuidRegistry.Entry.hintInstanceRoot)).objectReferenceValue = null;
            entry.FindPropertyRelative(nameof(GuidRegistry.Entry.hintSource)).objectReferenceValue = null;

            serializedRegistry.ApplyModifiedProperties();
        }

        /// <summary>
        ///     Sets the Editor-only rebind hint of the entry for <paramref name="guid" />.
        /// </summary>
        internal static void SetRebindHint(GuidRegistry registry, GUID guid, Object instanceRoot, Object source)
        {
            SerializedObject serializedRegistry = new SerializedObject(registry);
            SerializedProperty entries = serializedRegistry.FindProperty(nameof(GuidRegistry.entries));
            string guidText = guid.ToString();

            for (int i = 0; i < entries.arraySize; i++)
            {
                SerializedProperty entry = entries.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative(nameof(GuidRegistry.Entry.guid)).stringValue == guidText)
                {
                    entry.FindPropertyRelative(nameof(GuidRegistry.Entry.hintInstanceRoot)).objectReferenceValue = instanceRoot;
                    entry.FindPropertyRelative(nameof(GuidRegistry.Entry.hintSource)).objectReferenceValue = source;
                    serializedRegistry.ApplyModifiedProperties();
                    return;
                }
            }

            throw new ArgumentException($"The registry has no entry for {guidText}.", nameof(guid));
        }

        private static int FindInsertIndex(SerializedProperty entries, string guidText)
        {
            int low = 0;
            int high = entries.arraySize;
            while (low < high)
            {
                int middle = (low + high) / 2;
                string middleGuid = entries.GetArrayElementAtIndex(middle)
                    .FindPropertyRelative(nameof(GuidRegistry.Entry.guid)).stringValue;
                if (string.CompareOrdinal(middleGuid, guidText) < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        private static string GetLabel(Object target)
        {
            GameObject go = target as GameObject ?? ((Component)target).gameObject;
            string path = go.name;
            for (Transform parent = go.transform.parent; parent; parent = parent.parent)
            {
                path = $"{parent.name}/{path}";
            }

            return target is Component ? $"{path} \u00b7 {target.GetType().Name}" : path;
        }

        private static bool TryGetScene(Object target, out Scene scene)
        {
            switch (target)
            {
                case GameObject go:
                    scene = go.scene;
                    return true;
                case Component component when component:
                    scene = component.gameObject.scene;
                    return true;
                default:
                    scene = default;
                    return false;
            }
        }
    }
}
