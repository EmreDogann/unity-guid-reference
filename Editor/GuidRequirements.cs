using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Creates the GUIDs that components marked with <see cref="RequiresGuidAttribute" /> need: when one appears in a
    ///     loaded scene, in that change's Undo step, and when its scene is saved.
    /// </summary>
    [InitializeOnLoad]
    internal static class GuidRequirements
    {
        private static readonly Type[] MarkedTypes = TypeCache.GetTypesWithAttribute<RequiresGuidAttribute>()
            .Where(type => typeof(Component).IsAssignableFrom(type)).ToArray();

        /// <summary>Each component type's attribute, or null, since reading attributes is slow.</summary>
        private static readonly Dictionary<Type, RequiresGuidAttribute> Attributes = new Dictionary<Type, RequiresGuidAttribute>();

        static GuidRequirements()
        {
            if (MarkedTypes.Length == 0)
            {
                return;
            }

            ObjectChangeEvents.changesPublished += OnChangesPublished;
            EditorSceneManager.sceneSaving += (scene, _) => CreateMissing(scene, false);

            // A scene saved for the first time had no asset GUID to hash its objects from until now.
            EditorSceneManager.sceneSaved += scene =>
            {
                if (FindMissing(scene).Count > 0)
                {
                    EditorDeferred.Run(() => SaveWithGuids(scene));
                }
            };
        }

        /// <summary>Whether components of <paramref name="type" /> need a GUID, and whether their GameObject gets it.</summary>
        internal static bool IsRequired(Type type, out bool onGameObject)
        {
            RequiresGuidAttribute attribute = null;
            if (type != null && !Attributes.TryGetValue(type, out attribute))
            {
                attribute = typeof(Component).IsAssignableFrom(type) ? type.GetCustomAttribute<RequiresGuidAttribute>(true) : null;
                Attributes.Add(type, attribute);
            }

            onGameObject = attribute is { OnGameObject: true };
            return attribute != null;
        }

        /// <summary>The objects in <paramref name="scene" /> that need a GUID, don't have one, and can get one now.</summary>
        internal static List<Object> FindMissing(Scene scene)
        {
            var missing = new Missing();
            if (CanHash(scene))
            {
                foreach (Type type in MarkedTypes)
                {
                    foreach (Object found in Object.FindObjectsByType(type, FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        var component = (Component)found;
                        if (component.gameObject.scene == scene)
                        {
                            missing.Add(component);
                        }
                    }
                }
            }

            return missing.List;
        }

        /// <summary>What a change to <paramref name="go" /> checks: its objects that need a GUID and can get one now.</summary>
        internal static List<Object> FindMissing(GameObject go, bool withChildren)
        {
            var missing = new Missing();
            missing.AddFrom(go.GetEntityId(), withChildren);
            return missing.List;
        }

        internal static void CreateMissing(Scene scene, bool undo)
        {
            Create(FindMissing(scene), undo);
        }

        private static bool CanHash(Scene scene)
        {
            return GuidRegistryUtility.IsEditing && scene.isLoaded && !AssetDatabase.GUIDFromAssetPath(scene.path).Empty();
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            // An undo or redo brings back the entries it took.
            if (!GuidRegistryUtility.IsEditing || Undo.isProcessing)
            {
                return;
            }

            // Only the objects the changes name, so the cost doesn't grow with the scenes.
            var missing = new Missing();
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out CreateGameObjectHierarchyEventArgs created);
                        missing.AddFrom(created.entityId, true);
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out ChangeGameObjectStructureEventArgs changed);
                        missing.AddFrom(changed.entityId, false);
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out ChangeGameObjectStructureHierarchyEventArgs hierarchy);
                        missing.AddFrom(hierarchy.entityId, true);
                        break;
                    case ObjectChangeKind.UpdatePrefabInstances:
                        stream.GetUpdatePrefabInstancesEvent(i, out UpdatePrefabInstancesEventArgs instances);
                        foreach (EntityId id in instances.entityIds)
                        {
                            missing.AddFrom(id, true);
                        }

                        break;
                }
            }

            if (missing.List.Count == 0)
            {
                return;
            }

            // Into the Undo step of the change that added the components.
            int group = Undo.GetCurrentGroup();
            Create(missing.List, true);
            Undo.CollapseUndoOperations(group);
        }

        /// <summary>Creates the GUIDs, one edit scope per scene.</summary>
        private static void Create(List<Object> targets, bool undo)
        {
            foreach (IGrouping<Scene, Object> sameScene in targets.GroupBy(target => SceneObjects.TryGetScene(target, out Scene scene) ? scene : default))
            {
                GuidRegistry registry = GuidRegistryUtility.GetOrCreateRegistry(sameScene.Key);
                using (GuidRegistryUtility.Edit(registry, undo))
                {
                    foreach (Object target in sameScene)
                    {
                        GuidUtility.TryCreateGuid(target, out _, out _, false);
                    }
                }
            }
        }

        private static void SaveWithGuids(Scene scene)
        {
            if (scene.isLoaded && FindMissing(scene).Count > 0)
            {
                // Saving creates them.
                EditorSceneManager.SaveScene(scene);
            }
        }

        /// <summary>Collects the GUID targets that are missing a GUID, each once.</summary>
        private sealed class Missing
        {
            internal readonly List<Object> List = new List<Object>();
            private readonly HashSet<Object> _added = new HashSet<Object>();

            internal void AddFrom(EntityId id, bool withChildren)
            {
                if (EditorUtility.EntityIdToObject(id) is not GameObject go || !CanHash(go.scene))
                {
                    return;
                }

                foreach (Type type in MarkedTypes)
                {
                    foreach (Component component in withChildren ? go.GetComponentsInChildren(type, true) : go.GetComponents(type))
                    {
                        Add(component);
                    }
                }
            }

            internal void Add(Component component)
            {
                IsRequired(component.GetType(), out bool onGameObject);
                Object target = onGameObject ? component.gameObject : component;
                if (!_added.Contains(target) && !GuidUtility.HasGuid(target) && GuidUtility.CanCreateGuid(target, out _))
                {
                    _added.Add(target);
                    List.Add(target);
                }
            }
        }
    }
}
