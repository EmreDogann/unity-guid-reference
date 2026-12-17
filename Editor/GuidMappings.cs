using System;
using System.Collections.Generic;
using Sherbert.Framework.Generic;
using UnityEditor;
using UnityEngine;

public sealed class GuidMappings : ScriptableObject
{
    private static GuidMappings _instance;
    public static GuidMappings Instance
    {
        get
        {
            if (_instance == null)
            {
                CreateInstance<GuidMappings>().hideFlags = HideFlags.HideAndDontSave;
            }

            return _instance;
        }
    }

    private GuidMappings()
    {
        if (_instance != null)
        {
            Debug.LogError("GuidMappings already exists. Did you query the singleton in a constructor?");
        }
        else
        {
            _instance = this;
        }
    }

    [Serializable]
    public struct GuidItem
    {
        public string globalObjectID;
        public Component cachedComponent; // null for component guids means the guid is orphaned
        public SerializableGuid guid;
        public string typeName;           // display-only, see ComponentGuid.TypeName
    }

    [Serializable]
    public class GuidRecord
    {
        public GuidItem transformGuid;           // default (cachedComponent == null) means unset
        public List<GuidItem> assignedGuids = new List<GuidItem>();
    }

    [SerializeField]
    private SerializableDictionary<string, GuidRecord> goGlobalIdToGuidMap =
        new SerializableDictionary<string, GuidRecord>();

    internal IEnumerable<KeyValuePair<string, GuidRecord>> Records => goGlobalIdToGuidMap;

    public bool Cache(string transformKey, string componentKey, GuidItem guidItem)
    {
        if (string.IsNullOrEmpty(transformKey))
        {
            Debug.LogError("[GuidMappings] Error: transformKey must have a valid GlobalObjectID!");
            return false;
        }

        return InsertMapping(transformKey, componentKey, guidItem, false);
    }

    public bool Add(string transformKey, string componentKey, GuidItem guidItem, bool overwriteIfExists = false)
    {
        if (string.IsNullOrEmpty(transformKey))
        {
            Debug.LogError("[GuidMappings] Error: transformKey must have a valid GlobalObjectID!");
            return false;
        }

        return InsertMapping(transformKey, componentKey, guidItem, overwriteIfExists);
    }

    private bool InsertMapping(string transformKey, string componentKey, GuidItem guidItem, bool overwriteIfExists)
    {
        if (!goGlobalIdToGuidMap.TryGetValue(transformKey, out GuidRecord guidRecord))
        {
            guidRecord = new GuidRecord();
            goGlobalIdToGuidMap.Add(transformKey, guidRecord);
        }

        if (!string.IsNullOrEmpty(componentKey))
        {
            // The guid is the identity of a component entry: its key changes when the guid is rebound to another
            // component, and its component becomes null when orphaned. Both update the existing item in place.
            int guidIdx = guidRecord.assignedGuids.FindIndex(g => g.guid == guidItem.guid);
            if (guidIdx >= 0)
            {
                guidRecord.assignedGuids[guidIdx] = guidItem;
                return true;
            }

            // Orphaned items keep the key of the component they were last bound to, so only bound items can own a key.
            int keyIdx = guidRecord.assignedGuids.FindIndex(g => g.globalObjectID == componentKey && g.cachedComponent);
            if (keyIdx < 0)
            {
                guidRecord.assignedGuids.Add(guidItem);
            }
            else if (overwriteIfExists)
            {
                guidRecord.assignedGuids[keyIdx] = guidItem;
            }
        }
        else
        {
            if (guidRecord.transformGuid.cachedComponent != null && guidRecord.transformGuid.cachedComponent != guidItem.cachedComponent)
            {
                Debug.LogWarning("[GuidMappings] Duplicate GuidComponent detected!");
                return false;
            }

            guidRecord.transformGuid = guidItem;
        }

        return true;
    }

    public void RefreshMapping(string oldTransformKey, string newTransformKey,
        IEnumerable<(string oldComponentKey, string newComponentKey)> componentKeys)
    {
        if (!goGlobalIdToGuidMap.Remove(oldTransformKey, out GuidRecord guidRecord))
        {
            return;
        }

        goGlobalIdToGuidMap.Add(newTransformKey, guidRecord);
        GuidItem transformGuid = guidRecord.transformGuid;
        transformGuid.globalObjectID = newTransformKey;
        guidRecord.transformGuid = transformGuid;

        foreach ((string oldComponentKey, string newComponentKey) keys in componentKeys)
        {
            int idx = guidRecord.assignedGuids.FindIndex(g => g.globalObjectID == keys.oldComponentKey && g.cachedComponent);
            if (idx >= 0)
            {
                GuidItem item = guidRecord.assignedGuids[idx];
                item.globalObjectID = keys.newComponentKey;
                guidRecord.assignedGuids[idx] = item;
            }
        }
    }

    public void RemoveComponent(string transformKey, string componentKey)
    {
        if (!goGlobalIdToGuidMap.TryGetValue(transformKey, out GuidRecord guidRecord))
        {
            return;
        }

        int idx = guidRecord.assignedGuids.FindIndex(g => g.globalObjectID == componentKey);
        if (idx >= 0)
        {
            guidRecord.assignedGuids.RemoveAt(idx);
        }
    }

    public void RemoveComponentByGuid(string transformKey, SerializableGuid componentGuid)
    {
        if (!goGlobalIdToGuidMap.TryGetValue(transformKey, out GuidRecord guidRecord))
        {
            return;
        }

        int idx = guidRecord.assignedGuids.FindIndex(g => g.guid == componentGuid);
        if (idx >= 0)
        {
            guidRecord.assignedGuids.RemoveAt(idx);
        }
    }

    public void RemoveRecord(string transformKey)
    {
        goGlobalIdToGuidMap.Remove(transformKey);
    }

    public bool TryGetRecord(string transformKey, out GuidRecord guidRecord)
    {
        return goGlobalIdToGuidMap.TryGetValue(transformKey, out guidRecord);
    }

    public bool TryGetByKey(string transformKey, string componentKey, out GuidItem guidItem)
    {
        guidItem = default;
        if (!goGlobalIdToGuidMap.TryGetValue(transformKey, out GuidRecord guidRecord))
        {
            return false;
        }

        // Only bound items: an orphaned item's key belongs to a component it is no longer attached to.
        int idx = guidRecord.assignedGuids.FindIndex(g => g.globalObjectID == componentKey && g.cachedComponent);
        if (idx < 0) return false;
        guidItem = guidRecord.assignedGuids[idx];
        return true;
    }

    public bool TryGetByGuid(string transformKey, SerializableGuid componentGuid, out GuidItem guidItem)
    {
        guidItem = default;
        if (!goGlobalIdToGuidMap.TryGetValue(transformKey, out GuidRecord guidRecord))
        {
            return false;
        }

        int idx = guidRecord.assignedGuids.FindIndex(g => g.guid == componentGuid);
        if (idx < 0) return false;
        guidItem = guidRecord.assignedGuids[idx];
        return true;
    }

    public void Clear()
    {
        goGlobalIdToGuidMap.Clear();
    }

    internal static void RebuildGuidMappings()
    {
        Undo.ClearUndo(_instance);
        Instance.Clear();

        foreach (GuidComponent guidComponent in FindObjectsByType<GuidComponent>())
        {
            guidComponent.OnValidate();
        }
    }
}