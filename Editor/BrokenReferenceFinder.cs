using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;

// This is the fileID and the type hash, which CachedTarget.Key returns.
using TargetKey = System.ValueTuple<ulong, UnityEngine.Hash128>;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Finds references whose target no longer exists. All files count as they were last saved, so targets are
    ///     looked up in preview scenes, which leaves the open scenes as they are.
    /// </summary>
    internal sealed class BrokenReferenceFinder
    {
        // This is a copy, because files can still be imported while Project Auditor goes through the project.
        private readonly Dictionary<string, FileGuids> _files;

        // The keys are the asset GUIDs of the scenes that the references point into.
        private readonly ILookup<GUID, TargetKey> _targetsByScene;

        // The values are the paths of the scenes whose registries list the GUID.
        private readonly ILookup<GUID, string> _scenesByGuid;

        // The keys are the paths of the scenes that were already opened, because opening a large scene is slow.
        private readonly Dictionary<string, SavedScene> _scenes = new Dictionary<string, SavedScene>(StringComparer.Ordinal);

        internal BrokenReferenceFinder()
        {
            GuidReferenceIndex index = GuidReferenceIndex.Current;
            _files = new Dictionary<string, FileGuids>(index.Files, StringComparer.Ordinal);
            _targetsByScene = index.References.ToLookup(target => target.Scene, target => target.Key);
            HashSet<GUID> referenced = index.References.Select(target => target.Guid).ToHashSet();
            _scenesByGuid = _files.SelectMany(file => file.Value.Registered.Where(referenced.Contains).Select(guid => (guid, file.Key)))
                .ToLookup(entry => entry.guid, entry => entry.Key);
        }

        /// <summary>Finds the broken references that are saved in the file.</summary>
        internal IReadOnlyList<BrokenReference> FindInFile(string path)
        {
            if (!_files.TryGetValue(path, out FileGuids file) || !AssetDatabase.AssetPathExists(path))
            {
                return Array.Empty<BrokenReference>();
            }

            HashSet<CachedTarget> broken = file.References.Where(target => !Exists(target)).ToHashSet();
            if (broken.Count == 0)
            {
                return Array.Empty<BrokenReference>();
            }

            if (IsScene(path))
            {
                return ReadPreviewScene(path, scene => DescribeReferences(GuidReferenceUtility.GetBehaviours(scene.GetRootGameObjects()), broken));
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            return DescribeReferences(prefab ? GuidReferenceUtility.GetBehaviours(prefab) : AssetDatabase.LoadAllAssetsAtPath(path), broken);
        }

        /// <summary>
        ///     Selects the object that has a broken reference in the file, or the file if the object can't be found.
        /// </summary>
        internal static void SelectHolder(string path, int holderId)
        {
            // The file may have been deleted since the analysis.
            if (!AssetDatabase.AssetPathExists(path))
            {
                return;
            }

            Object holder = OpenFile(path).FirstOrDefault(candidate => candidate && BrokenReference.GetHolderId(candidate) == holderId);
            if (!holder)
            {
                holder = AssetDatabase.LoadMainAssetAtPath(path);
            }

            Object target = holder is Component component ? component.gameObject : holder;

            // Pinging clears the selection if Prefab Mode was just closed, so the object is selected afterwards.
            EditorGUIUtility.PingObject(target);
            Selection.activeObject = target;
        }

        /// <summary>
        ///     Opens the scene or prefab if necessary, so that its objects are in the Hierarchy, and returns the objects
        ///     that can have references.
        /// </summary>
        private static IEnumerable<Object> OpenFile(string path)
        {
            if (IsScene(path))
            {
                Scene scene = SceneManager.GetSceneByPath(path);
                if (!scene.isLoaded)
                {
                    // Unity can't open a scene for editing in Play Mode.
                    if (!GuidRegistryUtility.IsEditing)
                    {
                        return Array.Empty<Object>();
                    }

                    scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                }

                // The Hierarchy doesn't show the objects of scenes in Prefab Mode.
                StageUtility.GoToMainStage();

                return GuidReferenceUtility.GetBehaviours(scene.GetRootGameObjects());
            }

            return AssetDatabase.LoadAssetAtPath<GameObject>(path)
                ? GuidReferenceUtility.GetBehaviours(PrefabStageUtility.OpenPrefab(path).prefabContentsRoot)
                : AssetDatabase.LoadAllAssetsAtPath(path);
        }

        /// <summary>
        ///     Checks whether the target is still in its scene, or whether a registry lists its GUID for an object. An
        ///     object that was moved to another scene or became part of a prefab can only be found by its GUID.
        /// </summary>
        private bool Exists(CachedTarget target)
        {
            return ReadSavedScene(AssetDatabase.GUIDToAssetPath(target.Scene)).Targets.Contains(target.Key) ||
                   _scenesByGuid[target.Guid].Any(scene => ReadSavedScene(scene).Registered.Contains(target.Guid));
        }

        private static bool IsScene(string path)
        {
            return path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
        }

        private SavedScene ReadSavedScene(string path)
        {
            if (_scenes.TryGetValue(path, out SavedScene saved))
            {
                return saved;
            }

            // A prefab can contain a registry too, but it isn't a scene.
            if (IsScene(path) && AssetDatabase.AssetPathExists(path))
            {
                GUID guid = AssetDatabase.GUIDFromAssetPath(path);
                saved = ReadPreviewScene(path, scene => new SavedScene(
                    ReferencedObjects.FindObjectsInScene(scene, _targetsByScene[guid].ToHashSet()).Keys,
                    GetRegisteredGuids(scene, guid.ToString())));
            }
            else
            {
                saved = new SavedScene(Array.Empty<TargetKey>(), Array.Empty<GUID>());
            }

            _scenes.Add(path, saved);
            return saved;
        }

        private static T ReadPreviewScene<T>(string path, Func<Scene, T> read)
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                return read(scene);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        /// <summary>
        ///     Returns the GUIDs that the scene's registry lists for objects that still exist. After a merge, a scene
        ///     can have two registries until it is opened.
        /// </summary>
        private static IEnumerable<GUID> GetRegisteredGuids(Scene scene, string sceneGuid)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (!root.TryGetComponent(out GuidRegistry registry) || GuidSceneRepair.IsFromAnotherScene(registry, sceneGuid))
                {
                    continue;
                }

                foreach (GuidRegistry.Entry entry in registry.entries)
                {
                    if (entry.target && GUID.TryParse(entry.guid, out GUID guid))
                    {
                        yield return guid;
                    }
                }
            }
        }

        private static List<BrokenReference> DescribeReferences(IEnumerable<Object> holders, HashSet<CachedTarget> broken)
        {
            HashSet<string> guids = broken.Select(target => target.Guid.ToString()).ToHashSet();
            var found = new List<BrokenReference>();
            foreach (Object holder in holders)
            {
                // A sub-asset with a missing script is null.
                if (!holder)
                {
                    continue;
                }

                using var serializedObject = new SerializedObject(holder);
                foreach (SerializedProperty reference in GuidReferenceUtility.FindReferences(serializedObject, guids))
                {
                    if (CachedTarget.TryParseReferenceLine(GuidReferenceUtility.GetCachedTarget(reference), out CachedTarget target) &&
                        broken.Contains(target) && !IsSavedInPrefab(reference))
                    {
                        found.Add(new BrokenReference(reference, holder));
                    }
                }
            }

            return found;
        }

        /// <summary>
        ///     Checks whether a prefab instance has the reference from its prefab, whose own file is checked as well.
        /// </summary>
        private static bool IsSavedInPrefab(SerializedProperty reference)
        {
            // A component that was only added to the instance has no source, and Unity shows no overrides for it.
            return PrefabUtility.GetCorrespondingObjectFromSource(reference.serializedObject.targetObject) &&
                   !reference.FindPropertyRelative(GuidReferenceBase.CachedTargetField).prefabOverride;
        }

        private readonly struct SavedScene
        {
            /// <summary>These are the referenced objects that are still in the scene.</summary>
            internal readonly HashSet<TargetKey> Targets;

            internal readonly HashSet<GUID> Registered;

            internal SavedScene(IEnumerable<TargetKey> targets, IEnumerable<GUID> registered)
            {
                Targets = targets.ToHashSet();
                Registered = registered.ToHashSet();
            }
        }
    }

    /// <summary>Describes a broken reference with text, because its scene is closed again after the search.</summary>
    internal readonly struct BrokenReference
    {
        /// <summary>This is the name that the target had, or its GUID if the name isn't known.</summary>
        internal readonly string TargetName;

        internal readonly string HolderName;

        internal readonly string PropertyPath;

        /// <summary>
        ///     This identifies the holder within its file. It is stored as the line of the issue's location, because a
        ///     location can't store anything else.
        /// </summary>
        internal readonly int HolderId;

        internal BrokenReference(SerializedProperty reference, Object holder)
        {
            string name = GuidReferenceUtility.GetCachedName(reference);
            TargetName = string.IsNullOrEmpty(name) ? GuidReferenceUtility.GetGuid(reference).ToString() : name;
            HolderName = holder is Component ? GuidRegistryUtility.GetHierarchyLabel(holder) : holder.name;
            PropertyPath = reference.propertyPath;
            HolderId = GetHolderId(holder);
        }

        internal static int GetHolderId(Object holder)
        {
            return GuidHash.NormalizeFileId(GlobalObjectId.GetGlobalObjectIdSlow(holder)).GetHashCode();
        }
    }
}
