using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build.Content;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Repairs a registry before it is added to the lookup, for example after a version control merge, and clears
    ///     the registry of a copied scene. A scene can't be searched or saved while it is still opening, so some
    ///     repairs wait for the next Editor update.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class GuidSceneRepair
    {
        // These are the GUIDs that each copied scene has lost, and whose references still have to be cleared.
        private static readonly Dictionary<Scene, HashSet<string>> OpenedCopies = new Dictionary<Scene, HashSet<string>>();
        private static readonly List<GuidRegistry> FoldedRegistries = new List<GuidRegistry>();
        private static readonly EditorDeferred DeferredFinish = new EditorDeferred(FinishOpenedScenes);

        private static bool _isSavingAgain;

        static GuidSceneRepair()
        {
            GuidRegistry.EditorRepair = RepairBeforeRegistering;
            EditorSceneManager.sceneOpened += (scene, _) => OnSceneOpened(scene);
            EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        /// <summary>
        ///     Returns false if the registry was merged into another one in its scene, because it must not be added to
        ///     the lookup then.
        /// </summary>
        private static bool RepairBeforeRegistering(GuidRegistry registry)
        {
            Scene scene = registry.gameObject.scene;
            HashSet<string> lostGuids = ClearEntriesIfCopy(registry);
            if (Application.isPlaying)
            {
                // In Play Mode, the objects of the scene are already available at this point, and no other script has
                // used its references yet.
                if (lostGuids != null)
                {
                    GuidReferenceUtility.ClearReferencesInScene(scene, lostGuids);
                }

                return true;
            }

            GuidRegistryUtility.ClearPlayModeLookup();
            if (lostGuids != null)
            {
                if (OpenedCopies.TryGetValue(scene, out HashSet<string> earlier))
                {
                    lostGuids.UnionWith(earlier);
                }

                OpenedCopies[scene] = lostGuids;
                DeferredFinish.Request();
            }

            RepairMergedEntries(registry);

            GuidRegistry first = GuidRegistryUtility.FindRegistry(scene);
            if (first == registry || !GuidLookup.Registries.Contains(first))
            {
                return true;
            }

            MoveAllEntries(registry, first);
            FoldedRegistries.Add(registry);
            DeferredFinish.Request();
            return false;
        }

        private static void MoveAllEntries(GuidRegistry source, GuidRegistry destination)
        {
            using (GuidRegistryUtility.BeginEdit(destination, recordUndo: false))
            {
                destination.entries.AddRange(source.entries);
                RepairMergedEntries(destination);
            }

            source.entries = new List<GuidRegistry.Entry>();
        }

        /// <summary>
        ///     Updates the registries that were moved to another scene, for example by merging two scenes. Their new scene
        ///     would otherwise look like a copy, so its references would be cleared.
        /// </summary>
        internal static void AdoptMovedRegistries()
        {
            foreach (GuidRegistry registry in GuidLookup.Registries.ToArray())
            {
                Scene scene = registry.gameObject.scene;
                string sceneGuid = AssetDatabase.AssetPathToGUID(scene.path);
                if (!IsFromAnotherScene(registry, sceneGuid))
                {
                    continue;
                }

                registry.sceneGuid = sceneGuid;
                GuidRegistry other = GuidLookup.Registries.FirstOrDefault(known => known != registry && known.gameObject.scene == scene);
                if (other)
                {
                    MoveAllEntries(registry, other);
                    Object.DestroyImmediate(registry.gameObject);
                }
            }
        }

        /// <summary>Finishes the repairs that had to wait until the opened scenes were loaded.</summary>
        private static void FinishOpenedScenes()
        {
            foreach (GuidRegistry folded in FoldedRegistries)
            {
                if (folded)
                {
                    Object.DestroyImmediate(folded.gameObject);
                }
            }

            FoldedRegistries.Clear();

            var copies = new Dictionary<Scene, HashSet<string>>(OpenedCopies);
            OpenedCopies.Clear();
            foreach (KeyValuePair<Scene, HashSet<string>> copy in copies)
            {
                if (copy.Key.isLoaded)
                {
                    ClearReferencesAndSaveCopy(copy.Key, copy.Value);
                }
            }
        }

        /// <summary>
        ///     Clears a copied scene's references to the GUIDs that it lost, and saves the scene. If saving fails, the
        ///     scene stays marked as changed.
        /// </summary>
        private static void ClearReferencesAndSaveCopy(Scene scene, HashSet<string> lostGuids)
        {
            GuidReferenceUtility.ClearReferencesInScene(scene, lostGuids);
            if (GuidRegistryUtility.IsEditing)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
        }

        private static void OnSceneSaved(Scene scene)
        {
            if (!GuidRegistryUtility.IsEditing || _isSavingAgain)
            {
                return;
            }

            // A scene that was saved with "Save As" is a copy as well. This can only be detected after saving, because
            // the new file has no asset GUID before that.
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            bool isNewScene = registry && string.IsNullOrEmpty(registry.sceneGuid);
            if (registry && StoreSceneGuid(registry))
            {
                HashSet<string> lostGuids;
                using (GuidRegistryUtility.BeginEdit(registry, recordUndo: false))
                {
                    lostGuids = ClearEntries(registry);
                }

                // An undo would otherwise bring back entries that belong to the original scene.
                Undo.ClearUndo(registry);
                ClearReferencesAndSaveCopy(scene, lostGuids);
                return;
            }

            // While saving, Unity gives an object another fileID if an object that was moved into the scene has the same
            // one.
            ReferencedObjects.AddEntriesForChangedObjects();

            // The file of a new scene doesn't have the scene's asset GUID yet, so a copy of it couldn't be detected.
            if (AddEntriesMissingInFile(scene) || isNewScene)
            {
                _isSavingAgain = true;
                try
                {
                    EditorSceneManager.MarkSceneDirty(scene);
                    EditorSceneManager.SaveScene(scene);
                }
                finally
                {
                    _isSavingAgain = false;
                }
            }
        }

        /// <summary>
        ///     Adds entries for targets of references within the scene that weren't assigned there, for example because the
        ///     script with the reference was moved from another scene. A copy of the scene would otherwise keep these
        ///     references.
        /// </summary>
        /// <returns>Whether the registry has an entry that the scene file doesn't have.</returns>
        private static bool AddEntriesMissingInFile(Scene scene)
        {
            if (GuidRegistryRemover.HasRemovedRegistry(scene))
            {
                return false;
            }

            // If several scenes are saved together, Unity only imports them afterwards, so the index doesn't have the new
            // file yet.
            FileGuids file;
            try
            {
                file = GuidFileReader.ReadGuids(FileUtil.GetPhysicalPath(scene.path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            GUID sceneGuid = AssetDatabase.GUIDFromAssetPath(scene.path);
            HashSet<GUID> registered = file.Registered.ToHashSet();
            CachedTarget[] targets = file.References.Where(target => target.Scene == sceneGuid && !registered.Contains(target.Guid)).ToArray();
            List<(GUID Guid, Object Target)> missing = ReferencedObjects.FindUnlistedTargets(scene, targets);
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            if (missing.Count > 0)
            {
                registry = registry ? registry : GuidRegistryUtility.CreateRegistryWithoutUndo(scene);
                using GuidRegistryUtility.EditScope scope = GuidRegistryUtility.BeginEdit(registry, recordUndo: false);
                foreach ((GUID guid, Object target) in missing)
                {
                    GuidRegistryUtility.AddEntry(registry, guid, target);
                }
            }

            return registry && registry.entries.Exists(entry => entry.target && GUID.TryParse(entry.guid, out GUID guid) && !registered.Contains(guid));
        }

        /// <summary>
        ///     Clears the references of an opened copy, and warns if objects in the opened scene share a GUID with each
        ///     other or with objects in another scene.
        /// </summary>
        private static void OnSceneOpened(Scene opened)
        {
            // The copy is saved on the next Editor update, but a script can save and close it before that.
            if (OpenedCopies.TryGetValue(opened, out HashSet<string> lostGuids))
            {
                GuidReferenceUtility.ClearReferencesInScene(opened, lostGuids);
                lostGuids.Clear();
                EditorSceneManager.MarkSceneDirty(opened);
            }

            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                WarnAboutGuidsSharedWithOpenedScene(registry, opened);
            }
        }

        /// <summary>
        ///     Warns about the registry's objects whose GUIDs resolve to another object, if one of the two objects is
        ///     in the opened scene.
        /// </summary>
        private static void WarnAboutGuidsSharedWithOpenedScene(GuidRegistry registry, Scene opened)
        {
            const int maxNamed = 10;
            Scene scene = registry.gameObject.scene;
            var pairs = new List<string>();
            string winner = null;
            Object context = null;

            // This goes through the entries, because the index only has the first object for each GUID.
            foreach (GuidRegistry.Entry entry in registry.entries)
            {
                if (entry.target && GUID.TryParse(entry.guid, out GUID guid) && GuidLookup.TryResolve(guid, out Object holder) &&
                    holder != entry.target && SceneObjects.TryGetScene(holder, out Scene holderScene) &&
                    (scene == opened || holderScene == opened))
                {
                    winner ??= holderScene.name;
                    context ??= entry.target;
                    pairs.Add($"'{GuidRegistryUtility.GetHierarchyLabel(entry.target)}' shares its references with '{GuidRegistryUtility.GetHierarchyLabel(holder)}' in '{holderScene.name}'");
                }
            }

            if (pairs.Count == 0)
            {
                return;
            }

            string more = pairs.Count > maxNamed ? $"\n\u2026 and {pairs.Count - maxNamed} more" : "";
            Debug.LogWarning(
                $"[Cross Scene References] {pairs.Count} reference target(s) in scene '{scene.name}' are already registered by '{winner}', whose objects " +
                $"keep the references. If you delete one of the two objects, the references point to the other one:\n{string.Join("\n", pairs.Take(maxNamed))}{more}", context);
        }

        /// <summary>
        ///     Clears the registry if its scene is a copy, and returns the GUIDs that were removed. Returns null if the
        ///     scene isn't a copy.
        /// </summary>
        private static HashSet<string> ClearEntriesIfCopy(GuidRegistry registry)
        {
            return StoreSceneGuid(registry) ? ClearEntries(registry) : null;
        }

        /// <summary>
        ///     Stores the asset GUID of the scene in its registry, and returns whether the scene is a copy. It is a
        ///     copy if the registry still had the asset GUID of another scene.
        /// </summary>
        private static bool StoreSceneGuid(GuidRegistry registry)
        {
            string sceneGuid = AssetDatabase.AssetPathToGUID(registry.gameObject.scene.path);
            if (string.IsNullOrEmpty(sceneGuid) || registry.sceneGuid == sceneGuid)
            {
                return false;
            }

            bool copy = IsFromAnotherScene(registry, sceneGuid);
            registry.sceneGuid = sceneGuid;
            return copy;
        }

        /// <summary>
        ///     Checks whether the registry still has the asset GUID of another scene, which means that its scene is a
        ///     copy that wasn't opened yet. Its entries belong to the objects of the original scene.
        /// </summary>
        internal static bool IsFromAnotherScene(GuidRegistry registry, string sceneGuid)
        {
            // A registry has no scene GUID if it is new, or if its scene was never saved.
            return !string.IsNullOrEmpty(registry.sceneGuid) && registry.sceneGuid != sceneGuid;
        }

        private static HashSet<string> ClearEntries(GuidRegistry registry)
        {
            var guids = new HashSet<string>(registry.entries.Select(entry => entry.guid), StringComparer.Ordinal);
            registry.entries = new List<GuidRegistry.Entry>();
            if (guids.Count > 0)
            {
                Debug.Log($"[Cross Scene References] Cleared {guids.Count} reference target(s) from '{registry.gameObject.scene.path}', because " +
                          "it's a copy of the scene they belong to.");
            }

            return guids;
        }

        /// <summary>
        ///     Repairs entries that a version control merge left invalid, unsorted or repeated, and returns how many
        ///     were removed. If two different objects have the same GUID, both entries stay, because only the user can
        ///     decide which object should keep it.
        /// </summary>
        internal static int RepairMergedEntries(GuidRegistry registry)
        {
            List<GuidRegistry.Entry> entries = registry.entries;
            int invalid = entries.RemoveAll(entry => !GUID.TryParse(entry.guid, out _));
            if (invalid > 0)
            {
                Debug.LogWarning($"[Cross Scene References] Removed {invalid} invalid entries from scene '{registry.gameObject.scene.name}'.", registry);
            }

            bool sorted = true;
            bool repeats = false;
            for (int i = 1; i < entries.Count; i++)
            {
                int order = string.CompareOrdinal(entries[i - 1].guid, entries[i].guid);
                sorted &= order <= 0;
                repeats |= order == 0;
            }

            return invalid + (sorted && !repeats ? 0 : SortAndDeduplicateEntries(registry));
        }

        /// <summary>
        ///     Sorts the entries, removes repeated ones and returns how many were removed. GroupBy and OrderBy keep the
        ///     order of equal GUIDs, so the result only depends on the file.
        /// </summary>
        private static int SortAndDeduplicateEntries(GuidRegistry registry)
        {
            int before = registry.entries.Count;
            registry.entries = registry.entries
                .GroupBy(entry => entry.guid, StringComparer.Ordinal)
                .OrderBy(sameGuid => sameGuid.Key, StringComparer.Ordinal)
                .SelectMany(KeepOneEntryPerTarget)
                .ToList();
            return before - registry.entries.Count;
        }

        /// <summary>
        ///     Keeps the first entry of each object that has the GUID, and drops the orphans. If there are only
        ///     orphans, the first one is kept, so that the GUID isn't lost.
        /// </summary>
        private static List<GuidRegistry.Entry> KeepOneEntryPerTarget(IEnumerable<GuidRegistry.Entry> entriesWithOneGuid)
        {
            var kept = new List<GuidRegistry.Entry>();
            foreach (GuidRegistry.Entry entry in entriesWithOneGuid)
            {
                if (!entry.target)
                {
                    continue;
                }

                if (!kept.Exists(keptEntry => keptEntry.target == entry.target))
                {
                    kept.Add(entry);
                }
            }

            if (kept.Count == 0)
            {
                kept.Add(entriesWithOneGuid.First());
            }

            return kept;
        }

        /// <summary>
        ///     Clears copied scenes in a build and adds the registry entries that references need. This only changes
        ///     the scene that goes into the build, and not the scene file.
        /// </summary>
        internal sealed class SceneProcessor : AssetPostprocessor
        {
            /// <summary>
            ///     This has to be increased whenever the scenes in a build should change, because Unity otherwise
            ///     reuses the scenes of earlier builds.
            /// </summary>
            internal const uint Version = 1;

            public override uint GetVersion()
            {
                return Version;
            }

            internal void OnProcessScene(Scene scene, SceneImportContext sceneContext)
            {
                if (sceneContext.loadingReason == ProcessSceneMode.PlayMode)
                {
                    ReferencedObjects.SearchLoadedScene(scene);
                    return;
                }

                GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
                if (registry && ClearEntriesIfCopy(registry) is { } lostGuids)
                {
                    // The copy's references would otherwise resolve to objects in the original scene.
                    GuidReferenceUtility.ClearReferencesInScene(scene, lostGuids);
                }

                SceneBuildDependencies.AddMissingEntries(scene, registry);
            }
        }
    }
}
