using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Experimental;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;
#if HAS_SCRIPTABLE_BUILD_PIPELINE
using UnityEditor.Build.Pipeline;
using UnityEditor.Build.Pipeline.Interfaces;
#endif

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Adds registry entries to the scenes in a build, for objects that are only known from references to them.
    ///     Each scene depends on the targets that other files reference in it, so that Unity builds the scene again
    ///     when these change.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class SceneBuildDependencies
    {
        /// <summary>
        ///     The name of a scene's custom dependency is this prefix followed by the scene's asset GUID.
        /// </summary>
        private const string DependencyPrefix = "guidref/";

        /// <summary>
        ///     A scene that is imported with its custom dependency gets an extra file with this extension in its import
        ///     result.
        /// </summary>
        private const string Marker = "guidref";

        private const string UpToDateKey = "GuidReference.SceneBuildDependencies.IsUpToDate";

        private static readonly EditorDeferred DeferredUpdate = new EditorDeferred(() =>
        {
            if (!IsUpToDate && GuidRegistryUtility.IsEditing && GuidReferenceIndex.Existing != null)
            {
                UpdateDependencies();
            }
        });

        // Scenes that this class imports aren't checked again afterwards. Otherwise, a scene that fails to import would
        // be imported on every update.
        private static bool _isImporting;

        static SceneBuildDependencies()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess())
            {
                return;
            }

            EditorSceneManager.sceneClosed += _ => DeferredUpdate.Request();
            EditorApplication.playModeStateChanged += _ => DeferredUpdate.Request();

            // Unity forgets all custom dependencies when it closes. They are registered again here, because Unity would
            // otherwise import all of these scenes when it starts.
            if (!IsUpToDate && GuidReferenceIndex.Existing != null)
            {
                foreach (IGrouping<GUID, CachedTarget> sceneTargets in GetTargetsByScene())
                {
                    if (GetDependencyHash(sceneTargets.Key) == default)
                    {
                        SetDependencyHash(sceneTargets.Key, ComputeTargetsHash(sceneTargets));
                    }
                }
            }

            DeferredUpdate.Request();
        }

        /// <summary>
        ///     This is false if the targets of a scene may have changed, or if a scene can only be imported once it
        ///     closes. It is kept during a script reload, because Unity keeps the custom dependencies as well.
        /// </summary>
        private static bool IsUpToDate
        {
            get => SessionState.GetBool(UpToDateKey, false);
            set => SessionState.SetBool(UpToDateKey, value);
        }

        /// <summary>
        ///     Updates the dependencies on the next Editor update in Edit Mode. This has to wait, because Unity crashes
        ///     if a scene is imported while the last open scene closes.
        /// </summary>
        internal static void RequestDependencyUpdate()
        {
            IsUpToDate = false;
            DeferredUpdate.Request();
        }

        /// <summary>
        ///     Updates the dependencies immediately in batch mode and after a script reload, which includes the start of
        ///     the Editor. A script can already need them before the next Editor update, for example to find out which
        ///     scenes changed since a release.
        /// </summary>
        internal static void OnAssetsImported(string[] imported, bool didDomainReload, bool isBatchMode)
        {
            if (_isImporting)
            {
                return;
            }

            // After a branch switch, for example, Unity can reuse an import result from before the scene had a custom
            // dependency.
            if (imported.Any(path => HasDependency(path, out GUID scene) && !WasImportedWithDependency(scene)))
            {
                RequestDependencyUpdate();
            }

            if ((didDomainReload || isBatchMode) && !IsUpToDate && GuidRegistryUtility.IsEditing &&
                (isBatchMode ? GuidReferenceIndex.Current : GuidReferenceIndex.Existing) != null)
            {
                // Unity never asks to reload open scenes in batch mode.
                UpdateDependencies(isBatchMode);
            }
        }

        /// <summary>Updates the dependencies of scenes whose targets changed, and imports these scenes again.</summary>
        /// <param name="includeOpenScenes">
        ///     If this is false, open scenes are skipped until they close, because Unity would ask the user to reload
        ///     them.
        /// </param>
        internal static void UpdateDependencies(bool includeOpenScenes = false)
        {
            ILookup<GUID, CachedTarget> targets = GetTargetsByScene();
            var changed = new List<string>();
            bool isUpToDate = true;

            // This checks every scene in the project, because a scene that is no longer referenced has no targets but
            // still has to be updated.
            foreach (GUID scene in AssetDatabase.FindAssetGUIDs("t:Scene").Union(targets.Select(sceneTargets => sceneTargets.Key)))
            {
                Hash128 hash = ComputeTargetsHash(targets[scene]);
                bool isHashCurrent = hash == GetDependencyHash(scene);
                if (isHashCurrent && (hash == default || WasImportedWithDependency(scene)))
                {
                    continue;
                }

                string path = AssetDatabase.GUIDToAssetPath(scene);
                bool exists = AssetDatabase.AssetPathExists(path);
                if (exists && !includeOpenScenes && SceneManager.GetSceneByPath(path).isLoaded)
                {
                    isUpToDate = false;
                    continue;
                }

                if (!isHashCurrent)
                {
                    SetDependencyHash(scene, hash);
                }

                if (exists)
                {
                    changed.Add(path);
                }
            }

            IsUpToDate = isUpToDate;
            ReimportScenes(changed);
        }

        private static void ReimportScenes(List<string> paths)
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

        /// <summary>
        ///     Returns the targets that other files reference, grouped by scene. References inside the same scene are
        ///     left out, because they can only change together with the scene file.
        /// </summary>
        private static ILookup<GUID, CachedTarget> GetTargetsByScene()
        {
            return GuidReferenceIndex.Current.Files.SelectMany(file =>
            {
                GUID own = AssetDatabase.GUIDFromAssetPath(file.Key);
                return file.Value.References.Where(target => target.Scene != own);
            }).ToLookup(target => target.Scene);
        }

        /// <summary>Returns each target once, in an order that is the same on every machine.</summary>
        private static CachedTarget[] GetSortedDistinct(IEnumerable<CachedTarget> targets)
        {
            return targets.Distinct().OrderBy(target => target.Guid).ThenBy(target => target.FileId).ThenBy(target => target.Type).ToArray();
        }

        /// <summary>Returns default if there are no targets.</summary>
        private static Hash128 ComputeTargetsHash(IEnumerable<CachedTarget> targets)
        {
            CachedTarget[] sorted = GetSortedDistinct(targets);
            return sorted.Length == 0 ? default : Hash128.Compute(sorted);
        }

        /// <summary>
        ///     Returns the hash that was last set for the scene's custom dependency, or default if it has none.
        /// </summary>
        internal static Hash128 GetDependencyHash(GUID scene)
        {
            return Hash128.Parse(SessionState.GetString(DependencyPrefix + scene, string.Empty));
        }

        /// <summary>
        ///     Unity has no method to read the hash of a custom dependency, so it is also stored in
        ///     <see cref="SessionState" />. Both are kept until the Editor closes.
        /// </summary>
        private static void SetDependencyHash(GUID scene, Hash128 hash)
        {
            AssetDatabase.RegisterCustomDependency(DependencyPrefix + scene, hash);
            SessionState.SetString(DependencyPrefix + scene, hash.ToString());
        }

        private static bool HasDependency(string path, out GUID scene)
        {
            scene = default;
            if (!path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            scene = AssetDatabase.GUIDFromAssetPath(path);
            return GetDependencyHash(scene) != default;
        }

        /// <summary>
        ///     Checks whether the scene had its custom dependency when it was last imported, which can be seen from the
        ///     extra file in the import result.
        /// </summary>
        internal static bool WasImportedWithDependency(GUID scene)
        {
            ImportResultID result = AssetDatabaseExperimental.LookupArtifact(new ArtifactKey(scene));
            return AssetDatabaseExperimental.GetArtifactPaths(result, out string[] paths) &&
                   Array.Exists(paths, path => path.EndsWith("." + Marker, StringComparison.Ordinal));
        }

        /// <summary>
        ///     Adds entries for the scene's referenced objects that its registry doesn't list yet. This is called for
        ///     the copy of the scene that goes into a build, so the scene file doesn't change.
        /// </summary>
        internal static void AddMissingEntries(Scene scene, GuidRegistry registry)
        {
            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            var listed = new GuidIndex();
            if (registry)
            {
                listed.RebuildFrom(registry.entries);
            }

            CachedTarget[] missing = GetSortedDistinct(GuidReferenceIndex.Current.References
                .Where(target => target.Scene == sceneGuid && !listed.Contains(target.Guid)));
            if (missing.Length == 0)
            {
                return;
            }

            Dictionary<(ulong, Hash128), Object> found = ReferencedObjects.FindObjectsInScene(scene, missing.Select(target => target.Key).ToHashSet());
            foreach (CachedTarget target in missing)
            {
                // If two objects have the same GUID, only the first one gets an entry.
                if (found.TryGetValue(target.Key, out Object obj) && !listed.Contains(target.Guid))
                {
                    listed.Add(target.Guid, obj);
                    registry = registry ? registry : GuidRegistryUtility.CreateRegistryWithoutUndo(scene);
                    registry.entries.Add(GuidRegistryUtility.CreateEntry(target.Guid, obj));
                }
            }

            if (registry)
            {
                registry.entries = registry.entries.OrderBy(entry => entry.guid, StringComparer.Ordinal).ToList();
            }
        }

        internal static void PrepareForBuild()
        {
            GuidReferenceIndex.EnsureBuiltFromFiles();
            UpdateDependencies(includeOpenScenes: true);
        }

        private sealed class ImportHook : AssetPostprocessor
        {
            private void OnPreprocessAsset()
            {
                if (HasDependency(assetPath, out GUID scene))
                {
                    context.DependsOnCustomDependency(DependencyPrefix + scene);
                    context.SetOutputArtifactData(Marker, new byte[1]);
                }
            }
        }

        /// <summary>
        ///     Handles player and AssetBundle builds. It runs after all other build callbacks, because these can still
        ///     save references.
        /// </summary>
        private sealed class BuildHook : IPreprocessBuildWithContext
        {
            public int callbackOrder => int.MaxValue;

            public void OnPreprocessBuild(BuildCallbackContext context)
            {
                PrepareForBuild();
            }
        }

#if HAS_SCRIPTABLE_BUILD_PIPELINE
        /// <summary>
        ///     Handles Addressables builds and all other builds that use the Scriptable Build Pipeline. Its first
        ///     callback runs right before it reads the scenes.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void RegisterContentBuildCallback()
        {
            Func<IBuildParameters, IBuildResults, ReturnCode> prepare = (_, _) =>
            {
                PrepareForBuild();
                return ReturnCode.Success;
            };

            // The build only sees the result of the last callback, so this one must not come after the project's own.
            BuildCallbacks callbacks = ContentPipeline.BuildCallbacks;
            callbacks.PostScriptsCallbacks = prepare + callbacks.PostScriptsCallbacks;
        }
#endif
    }
}
