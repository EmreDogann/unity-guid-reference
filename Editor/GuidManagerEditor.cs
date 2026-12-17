using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public class GuidManagerEditor
{
    private static bool _isPrefabStageClosing;

    private static GuidMappings GetMappings()
    {
        return GuidMappings.Instance;
    }

    private sealed class EditorMappingsHandler : GuidComponent.IGuidMappingsHandler
    {
        public void InitializeComponent(GuidComponent component)
        {
            InitializeComponent_Impl(component);
            GuidMappingsDebugWindow.RebuildWindow();
        }

        public void RemoveComponentGuid(ComponentGuid componentGuid)
        {
            RemoveComponentGuid_Impl(componentGuid);
            GuidMappingsDebugWindow.RebuildWindow();
        }

        public void RemoveComponent(GuidComponent guidComponent)
        {
            RemoveComponent_Impl(guidComponent);
            GuidMappingsDebugWindow.RebuildWindow();
        }

        public bool CheckIsDuplicate(GuidComponent guidComponent)
        {
            return CheckIsDuplicate_Impl(guidComponent);
        }
    }

    private static bool CheckIsDuplicate_Impl(GuidComponent guidComponent)
    {
        return GetMappings().TryGetRecord(guidComponent.transformGuid.GlobalGameObjectId, out GuidMappings.GuidRecord record)
               && record.transformGuid.cachedComponent != null
               && record.transformGuid.cachedComponent != guidComponent.transformGuid.OwningGameObject.transform;
    }

    private static void InitializeComponent_Impl(GuidComponent component)
    {
        if (string.IsNullOrEmpty(component.transformGuid.GlobalGameObjectId))
        {
            return;
        }

        GuidMappings mappings = GetMappings();

        // Undo/redo just restored GuidComponent (the source of truth).
        // Wipe this component's slice of the mappings so the repopulation
        // below cannot be "polluted" by stale entries from before the undo.
        if (Undo.isProcessing)
        {
            mappings.RemoveRecord(component.transformGuid.GlobalGameObjectId);
        }

        if (!ProcessComponentGuid(component, component.transformGuid, mappings))
        {
            // Duplicate found, reset GuidComponent and try again.
            component.transformGuid = new ComponentGuid
            {
                OwningGameObject = component.gameObject
            };
            component.componentGuids.Clear();

            ProcessComponentGuid(component, component.transformGuid, mappings);
        }

        // Orphaned entries (missing component) are processed too, so the mappings keep their guid.
        foreach (ComponentGuid cg in component.componentGuids)
        {
            ProcessComponentGuid(component, cg, mappings);
        }

        // Always reconcile: restore entries from GuidMappings that are missing from componentGuids.
        // Handles serialized data wipes from paste/revert/reset. No-op when everything is in sync.
        ReconcileComponentGuids(component);
    }

    private static bool ProcessComponentGuid(GuidComponent guidComponent, ComponentGuid componentGuid, GuidMappings mappings)
    {
        string transformKey = componentGuid.GlobalGameObjectId;
        bool isRoot = componentGuid.IsRootComponent();
        string componentKey = isRoot ? "" : componentGuid.GlobalComponentId;

        // A component entry without a component key cannot be cached (an empty key would be treated as the transform),
        // but it still needs a guid.
        if (!isRoot && string.IsNullOrEmpty(componentKey))
        {
            if (componentGuid.serializableGuid == SerializableGuid.Empty)
            {
                Undo.RecordObject(guidComponent, Undo.GetCurrentGroupName());
                componentGuid.serializableGuid = SerializableGuid.Create(Guid.NewGuid());
            }

            return true;
        }

        if (componentGuid.serializableGuid != SerializableGuid.Empty)
        {
            // Cannot cache, already exists, this entry is a duplicate!
            if (!mappings.Cache(transformKey, componentKey,
                    CreateGuidItem(componentGuid, componentGuid.serializableGuid)))
            {
                return false;
            }
        }
        else
        {
            // If we don't have a cached guid, then try find in mapping file. Whether found or not, this will fill this component's guid.
            if (TryRestore(componentGuid, out Guid restored))
            {
                componentGuid.serializableGuid = SerializableGuid.Create(restored);
            }
            else
            {
                Undo.RecordObject(guidComponent, Undo.GetCurrentGroupName());
                SerializableGuid newGuid = SerializableGuid.Create(Guid.NewGuid());
                componentGuid.serializableGuid = newGuid;
                mappings.Add(transformKey, componentKey, CreateGuidItem(componentGuid, newGuid));
            }
        }

        return true;
    }

    private static GuidMappings.GuidItem CreateGuidItem(ComponentGuid componentGuid, SerializableGuid guid)
    {
        return new GuidMappings.GuidItem
        {
            globalObjectID = componentGuid.IsRootComponent()
                ? componentGuid.GlobalGameObjectId
                : componentGuid.GlobalComponentId,
            cachedComponent = componentGuid.IsRootComponent()
                ? componentGuid.OwningGameObject.transform
                : componentGuid.CachedComponent,
            guid = guid,
            typeName = componentGuid.TypeName
        };
    }

    private static bool TryRestore(ComponentGuid componentGuid, out Guid guid)
    {
        guid = Guid.Empty;

        if (string.IsNullOrEmpty(componentGuid.GlobalGameObjectId))
        {
            return false;
        }

        if (componentGuid.IsRootComponent())
        {
            if (GetMappings().TryGetRecord(componentGuid.GlobalGameObjectId, out GuidMappings.GuidRecord record)
                && record.transformGuid.cachedComponent != null)
            {
                guid = record.transformGuid.guid.Guid;
                return true;
            }

            return false;
        }

        if (GetMappings().TryGetByKey(componentGuid.GlobalGameObjectId, componentGuid.GlobalComponentId,
                out GuidMappings.GuidItem guidItem))
        {
            guid = guidItem.guid.Guid;
            return true;
        }

        return false;
    }

    private static void RemoveComponentGuid_Impl(ComponentGuid componentGuid)
    {
        if (string.IsNullOrEmpty(componentGuid.GlobalGameObjectId) || componentGuid.IsRootComponent())
        {
            return;
        }

        GetMappings().RemoveComponentByGuid(componentGuid.GlobalGameObjectId, componentGuid.serializableGuid);
    }

    private static void RemoveComponent_Impl(GuidComponent guidComponent)
    {
        // We only want to remove the Guid Mapping if the user deleted the scene component
        // (not a prefab asset, and not an automated action like scene unload, or playmode enter/exit).
        if (PrefabCheckerUtility.IsPartOfPrefabAssetOnly(guidComponent)
            || PrefabCheckerUtility.IsInPrefabStage(guidComponent)
            || _isPrefabStageClosing)
        {
            return;
        }

        if (string.IsNullOrEmpty(guidComponent.transformGuid.GlobalGameObjectId))
        {
            return;
        }

        GetMappings().RemoveRecord(guidComponent.transformGuid.GlobalGameObjectId);
    }

    // Reconciles componentGuids against the GuidMappings cache, restoring any entries (orphaned or not) that are
    // present in the cache but missing from the component. This handles serialized data wipes from
    // paste/revert/reset. Entries are matched by guid, which stays the same when a guid is orphaned or rebound.
    // When everything is in sync, this is a no-op (dict lookup + one pass with no allocations).
    private static void ReconcileComponentGuids(GuidComponent guidComponent)
    {
        if (string.IsNullOrEmpty(guidComponent.transformGuid.GlobalGameObjectId))
        {
            return;
        }

        if (!GetMappings().TryGetRecord(guidComponent.transformGuid.GlobalGameObjectId,
                out GuidMappings.GuidRecord record))
        {
            return;
        }

        List<GuidMappings.GuidItem> missingGuids = null;
        foreach (GuidMappings.GuidItem assignedGuid in record.assignedGuids)
        {
            if (!guidComponent.componentGuids.Exists(g => g.serializableGuid == assignedGuid.guid))
                (missingGuids ??= new List<GuidMappings.GuidItem>()).Add(assignedGuid);
        }

        if (missingGuids == null)
        {
            return;
        }

        foreach (GuidMappings.GuidItem missing in missingGuids)
        {
            ComponentGuid componentGuid = new ComponentGuid(
                record.transformGuid.globalObjectID,
                guidComponent.gameObject,
                missing.globalObjectID,
                missing.cachedComponent,
                missing.typeName);
            componentGuid.serializableGuid = missing.guid;
            guidComponent.componentGuids.Add(componentGuid);
        }
    }

    static GuidManagerEditor()
    {
        GuidComponent.MappingsHandler = new EditorMappingsHandler();

        PrefabUtility.prefabInstanceUnpacked -= PrefabUnpacked;
        PrefabUtility.prefabInstanceUnpacked += PrefabUnpacked;

        PrefabUtility.prefabInstanceUpdated -= PrefabInstanceUpdated;
        PrefabUtility.prefabInstanceUpdated += PrefabInstanceUpdated;

        PrefabStage.prefabStageClosing -= PrefabStageClosing;
        PrefabStage.prefabStageClosing += PrefabStageClosing;
    }

    private static void PrefabInstanceUpdated(GameObject instance)
    {
        // PREFAB-1: Removing Components from the prefab asset will not call it's OnDestroy() function on
        // prefab instances. We need to clean up ourselves.
        if (instance.GetComponent<GuidComponent>() is not {} guidComponent)
        {
            GlobalObjectId gameObjectId = GlobalObjectId.GetGlobalObjectIdSlow(instance);
            GetMappings().RemoveRecord(gameObjectId.ToString());
        }
        else
        {
            // PREFAB-5: Converting a plain GameObject into a prefab asset/instance will change its GlobalObjectID.
            // So, we need to refresh stored IDs to match the new format, while keeping existing GUIDs.
            GlobalObjectId.TryParse(guidComponent.transformGuid.GlobalGameObjectId, out GlobalObjectId id);
            if (id.targetPrefabId == 0)
            {
                RefreshIds(guidComponent);
            }
        }
    }

    private static void PrefabStageClosing(PrefabStage obj)
    {
        // PREFAB-2: PrefabUtility.GetPrefabStage() doesn't work when exiting prefab stage, it returns null because
        // it calls the GuidComponent's OnDestroy function after it has cleaned-up.
        _isPrefabStageClosing = true;
        EditorApplication.delayCall += () => _isPrefabStageClosing = false;
    }

    private static void PrefabUnpacked(GameObject unpackedGameObject, PrefabUnpackMode unpackMode)
    {
        // PREFAB-3: Unpacking a prefab instance will change its GlobalObjectId.
        // So, we need to refresh stored IDs to match the new format, while keeping existing GUIDs.
        switch (unpackMode)
        {
            case PrefabUnpackMode.OutermostRoot:
            {
                RefreshIds(unpackedGameObject.GetComponent<GuidComponent>());
                break;
            }
            case PrefabUnpackMode.Completely:
            {
                foreach (GuidComponent component in unpackedGameObject.GetComponentsInChildren<GuidComponent>(true))
                {
                    RefreshIds(component);
                }

                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(unpackMode), unpackMode, null);
        }

        return;
    }

    // Only used when unpacking prefab instances or converting plain GameObjects into prefabs, as that will change GlobalObjectIds
    static void RefreshIds(GuidComponent component)
    {
        if (component != null)
        {
            // Get new GlobalObjectIds (bulk operation)
            var entityIdList = new List<EntityId> { component.transformGuid.OwningGameObject.GetEntityId() };
            foreach (ComponentGuid componentGuid in component.componentGuids)
                if (componentGuid.CachedComponent != null) entityIdList.Add(componentGuid.CachedComponent.GetEntityId());
            EntityId[] entityIds = entityIdList.ToArray();

            GlobalObjectId[] newGlobalObjectIds = new GlobalObjectId[entityIds.Length];
            GlobalObjectId.GetGlobalObjectIdsSlow(entityIds, newGlobalObjectIds);

            string prevGlobalGameObjectId = component.transformGuid.GlobalGameObjectId;
            string currentGlobalGameObjectId = newGlobalObjectIds[0].ToString();
            component.transformGuid.GlobalGameObjectId = currentGlobalGameObjectId;

            var globalComponentIds = new List<(string oldComponentKey, string newComponentKey)>();
            // Index 0 of the new GlobalObjectIds is the transformGuid. Orphaned entries (no component) were skipped
            // when building entityIdList, so they must not advance this index.
            int newIdIndex = 1;
            foreach (ComponentGuid compGuid in component.componentGuids)
            {
                compGuid.GlobalGameObjectId = currentGlobalGameObjectId;

                if (compGuid.CachedComponent)
                {
                    string prevComponentId = compGuid.GlobalComponentId;
                    compGuid.GlobalComponentId = newGlobalObjectIds[newIdIndex++].ToString();
                    globalComponentIds.Add((prevComponentId, compGuid.GlobalComponentId));
                }
            }

            GetMappings().RefreshMapping(prevGlobalGameObjectId, currentGlobalGameObjectId, globalComponentIds);
        }
    }
}