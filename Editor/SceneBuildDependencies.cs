using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Experimental;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Adds the targets that only references know to a build's scenes. Each scene's import result depends on the list of
    ///     targets that other files reference, so that Unity builds the scene again when that changes.
    /// </summary>
    [InitializeOnLoad]
    internal static class SceneBuildDependencies
    {
        /// <summary>What the name of each scene's custom dependency starts with, before the scene's asset GUID.</summary>
        private const string DependencyPrefix = "guidref/";

        /// <summary>The extra file in the import result of a scene that depends on its list.</summary>
        private const string Marker = "guidref";

        private const string UpToDateKey = "GuidReference.SceneBuildDependencies.IsUpToDate";

        private static readonly EditorDeferred DeferredUpdate = new EditorDeferred(() =>
        {
            if (!IsUpToDate && GuidRegistryUtility.IsEditing && GuidReferenceIndex.Existing != null)
            {
                UpdateAll();
            }
        });

        // Its imports aren't checked, or a scene that fails to import would be imported on every update.
        private static bool _isImporting;

        static SceneBuildDependencies()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess())
            {
                return;
            }

            EditorSceneManager.sceneClosed += _ => DeferredUpdate.Request();
            EditorApplication.playModeStateChanged += _ => DeferredUpdate.Request();

            // Unity forgets the lists when it closes, and would import their scenes again as it starts.
            if (!IsUpToDate && GuidReferenceIndex.Existing != null)
            {
                foreach (IGrouping<GUID, CachedTarget> list in GetTargets())
                {
                    if (GetDeclared(list.Key) == default)
                    {
                        Declare(list.Key, GetHash(list));
                    }
                }
            }

            DeferredUpdate.Request();
        }

        /// <summary>
        ///     False if a list may have changed, or a scene waits until it closes. Kept over a script reload, as Unity keeps
        ///     the lists.
        /// </summary>
        private static bool IsUpToDate
        {
            get => SessionState.GetBool(UpToDateKey, false);
            set => SessionState.SetBool(UpToDateKey, value);
        }

        /// <summary>
        ///     Updates the lists on the next Editor update in Edit Mode. Never at once: Unity crashes if a scene is imported
        ///     while the last open one closes.
        /// </summary>
        internal static void RequestUpdate()
        {
            IsUpToDate = false;
            DeferredUpdate.Request();
        }

        /// <summary>Declares the lists that changed, and imports their scenes again.</summary>
        /// <param name="evenIfOpen">Otherwise an open scene waits until it closes, because Unity would ask to reload it.</param>
        internal static void UpdateAll(bool evenIfOpen = false)
        {
            ILookup<GUID, CachedTarget> targets = GetTargets();
            var changed = new List<string>();
            bool isUpToDate = true;

            // Every scene, because one that nothing references any more has no targets to find it by.
            foreach (GUID scene in AssetDatabase.FindAssetGUIDs("t:Scene").Union(targets.Select(list => list.Key)))
            {
                Hash128 hash = GetHash(targets[scene]);
                bool isDeclared = hash == GetDeclared(scene);
                if (isDeclared && (hash == default || DependsOnList(scene)))
                {
                    continue;
                }

                string path = AssetDatabase.GUIDToAssetPath(scene);
                bool exists = AssetDatabase.AssetPathExists(path);
                if (exists && !evenIfOpen && SceneManager.GetSceneByPath(path).isLoaded)
                {
                    isUpToDate = false;
                    continue;
                }

                if (!isDeclared)
                {
                    Declare(scene, hash);
                }

                if (exists)
                {
                    changed.Add(path);
                }
            }

            IsUpToDate = isUpToDate;
            Import(changed);
        }

        private static void Import(List<string> paths)
        {
            if (paths.Count == 0)
            {
                return;
            }

            _isImporting = true;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string path in paths)
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                _isImporting = false;
            }
        }

        /// <summary>The targets that other files reference, by scene. A scene's own references only change with its file.</summary>
        private static ILookup<GUID, CachedTarget> GetTargets()
        {
            return GuidReferenceIndex.Current.Files.SelectMany(file =>
            {
                GUID own = AssetDatabase.GUIDFromAssetPath(file.Key);
                return file.Value.References.Where(target => target.Scene != own);
            }).ToLookup(target => target.Scene);
        }

        /// <summary>Each target once, in the same order on every machine.</summary>
        private static CachedTarget[] Sort(IEnumerable<CachedTarget> targets)
        {
            return targets.Distinct().OrderBy(target => target.Guid).ThenBy(target => target.FileId).ThenBy(target => target.Type).ToArray();
        }

        /// <summary>Default for an empty list.</summary>
        private static Hash128 GetHash(IEnumerable<CachedTarget> targets)
        {
            CachedTarget[] list = Sort(targets);
            return list.Length == 0 ? default : Hash128.Compute(list);
        }

        /// <summary>The hash of the list that Unity knows for the scene, or default if it knows none.</summary>
        internal static Hash128 GetDeclared(GUID scene)
        {
            return Hash128.Parse(SessionState.GetString(DependencyPrefix + scene, string.Empty));
        }

        /// <summary>Unity can't tell which value it has, but keeps it for as long as <see cref="SessionState" />.</summary>
        private static void Declare(GUID scene, Hash128 hash)
        {
            AssetDatabase.RegisterCustomDependency(DependencyPrefix + scene, hash);
            SessionState.SetString(DependencyPrefix + scene, hash.ToString());
        }

        /// <summary>Whether the scene's current import result depends on its list.</summary>
        internal static bool DependsOnList(GUID scene)
        {
            ImportResultID result = AssetDatabaseExperimental.LookupArtifact(new ArtifactKey(scene));
            return AssetDatabaseExperimental.GetArtifactPaths(result, out string[] paths) &&
                   Array.Exists(paths, path => path.EndsWith("." + Marker, StringComparison.Ordinal));
        }

        /// <summary>Lists the scene's targets in the registry of a build's copy of it, unless that lists them already.</summary>
        internal static void AddEntries(Scene scene, GuidRegistry registry)
        {
            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            var listed = new GuidIndex();
            if (registry)
            {
                listed.Build(registry.entries);
            }

            CachedTarget[] missing = Sort(GuidReferenceIndex.Current.References
                .Where(target => target.Scene == sceneGuid && !listed.Contains(target.Guid)));
            if (missing.Length == 0)
            {
                return;
            }

            Dictionary<ulong, Object> found = ReferencedObjects.Find(scene, missing.Select(target => target.FileId).ToHashSet());
            foreach (CachedTarget target in missing)
            {
                // The first object keeps a GUID that two share.
                if (found.TryGetValue(target.FileId, out Object obj) && target.HasTypeOf(obj) && !listed.Contains(target.Guid))
                {
                    listed.Add(target.Guid, obj);
                    registry = registry ? registry : GuidRegistryUtility.CreateRegistry(scene);
                    registry.entries.Add(GuidRegistryUtility.CreateEntry(target.Guid, obj));
                }
            }

            if (registry)
            {
                registry.entries = registry.entries.OrderBy(entry => entry.guid, StringComparer.Ordinal).ToList();
            }
        }

        internal static void OnBuildStarts()
        {
            GuidReferenceIndex.EnsureComplete();
            UpdateAll(true);
        }

        private sealed class ImportHook : AssetPostprocessor
        {
            private void OnPreprocessAsset()
            {
                if (HasList(assetPath, out GUID scene))
                {
                    context.DependsOnCustomDependency(DependencyPrefix + scene);
                    context.SetOutputArtifactData(Marker, new byte[1]);
                }
            }

            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                // Unity can go back to an import result from before the scene had a list, as after a branch switch.
                if (!_isImporting && imported.Any(path => HasList(path, out GUID scene) && !DependsOnList(scene)))
                {
                    RequestUpdate();
                }
            }

            private static bool HasList(string path, out GUID scene)
            {
                scene = default;
                if (!path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                scene = AssetDatabase.GUIDFromAssetPath(path);
                return GetDeclared(scene) != default;
            }
        }

        /// <summary>For player and AssetBundle builds. Last, because other hooks can still save references.</summary>
        private sealed class BuildHook : IPreprocessBuildWithContext
        {
            public int callbackOrder => int.MaxValue;

            public void OnPreprocessBuild(BuildCallbackContext context)
            {
                OnBuildStarts();
            }
        }

        /// <summary>For Addressables, which has no hook for the start of a build, but creates this object then.</summary>
        [BuildCallbackVersion(GuidSceneRepair.SceneProcessor.Version)]
        private sealed class AddressablesBuildHook : IProcessSceneWithReport
        {
            public AddressablesBuildHook()
            {
                // The other builds and Play Mode create it too.
                if (GuidRegistryUtility.IsEditing && !BuildPipeline.isBuildingPlayer)
                {
                    OnBuildStarts();
                }
            }

            public int callbackOrder => 0;

            public void OnProcessScene(Scene scene, BuildReport report)
            {
            }
        }
    }
}
