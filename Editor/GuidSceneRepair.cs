using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Repairs a scene's registry under two circumstances:
    ///     <list type="bullet">
    ///         <item>
    ///             Duplicated scenes lose their GUIDs: the GUIDs belong to the original. Otherwise, the scene's .meta
    ///             was regenerated, and the scene keeps the current GUIDs.
    ///         </item>
    ///         <item>
    ///             In the case of something like a version control merge, a GUID listed twice for one object becomes
    ///             one entry. One GUID listed on two objects is left for the user to resolve.
    ///         </item>
    ///     </list>
    /// </summary>
    /// <remarks>
    ///     This repair only takes place when the scene is loaded, so we also handle all the different cases here
    ///     where that can happen. Play Mode and player builds only clear copies: the lookup's index already leaves
    ///     orphans out, ignores the order and keeps the first entry of a repeated GUID.
    /// </remarks>
    [InitializeOnLoad]
    internal static class GuidSceneRepair
    {
        private static readonly HashSet<string> PendingSaves = new HashSet<string>();

        static GuidSceneRepair()
        {
            EditorSceneManager.sceneOpened += (scene, _) => RepairOpened(scene);
            EditorSceneManager.sceneSaved += OnSceneSaved;

            // Play Mode: a copy's registry is cleared as its scene loads, before it registers its GUIDs.
            GuidRegistry.EditorRepair = registry => ClearIfCopy(registry);

            // Scenes that were open before a domain reload or when the Editor started.
            OnNextUpdate(() =>
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    RepairOpened(SceneManager.GetSceneAt(i));
                }
            });
        }

        /// <summary>
        ///     Runs <paramref name="action" /> once, on the next Editor update.
        /// </summary>
        private static void OnNextUpdate(EditorApplication.CallbackFunction action)
        {
            EditorApplication.CallbackFunction once = null;
            once = () =>
            {
                EditorApplication.update -= once;
                action();
            };

            EditorApplication.update += once;
        }

        /// <summary>
        ///     Repairs a scene that just opened.
        /// </summary>
        private static void RepairOpened(Scene scene)
        {
            if (!Repair(scene))
            {
                return;
            }

            EditorSceneManager.MarkSceneDirty(scene);
            if (PendingSaves.Count == 0)
            {
                OnNextUpdate(SavePendingRepairs);
            }

            PendingSaves.Add(scene.path);
        }

        internal static void SavePendingRepairs()
        {
            var paths = new List<string>(PendingSaves);
            PendingSaves.Clear();

            foreach (string path in paths)
            {
                Scene scene = SceneManager.GetSceneByPath(path);
                if (scene.IsValid() && scene is { isLoaded: true, isDirty: true } &&
                    !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorSceneManager.SaveScene(scene);
                }
            }
        }

        private static void OnSceneSaved(Scene scene)
        {
            // "Save As" case: the new file has no asset GUID until it is written.
            if (Repair(scene))
            {
                EditorSceneManager.SaveScene(scene);
            }
        }

        /// <summary>
        ///     Repairs the registry of a scene the user edits.
        /// </summary>
        private static bool Repair(Scene scene)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }

            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            return registry && Repair(registry);
        }

        /// <summary>
        ///     Repairs: clears guids if scene is a copy, then merges entries due to version control merges/conflicts.
        /// </summary>
        private static bool Repair(GuidRegistry registry)
        {
            bool copy = ClearIfCopy(registry);
            bool changed = copy || RepairMerge(registry) > 0;

            // Only for a repair that changed entries, and after it, so what reads registries sees the repaired ones.
            if (changed)
            {
                GuidRegistryUtility.MarkChanged(registry);
            }

            return copy;
        }

        /// <summary>
        ///     Checks the registry against its scene's asset GUID.
        /// </summary>
        private static bool ClearIfCopy(GuidRegistry registry)
        {
            string sceneGuid = AssetDatabase.AssetPathToGUID(registry.gameObject.scene.path);
            if (string.IsNullOrEmpty(sceneGuid) || registry.sceneGuid == sceneGuid)
            {
                return false;
            }

            bool copy = SceneExists(registry.sceneGuid);
            if (copy)
            {
                // The copy's references to those GUIDs would resolve to the original's objects.
                var guids = new HashSet<string>(registry.entries.Select(entry => entry.guid), StringComparer.Ordinal);
                registry.entries = new List<GuidRegistry.Entry>();
                GuidReferenceUtility.ClearReferences(registry.gameObject.scene, guids);
            }

            registry.sceneGuid = sceneGuid;
            return copy;
        }

        private static bool SceneExists(string sceneGuid)
        {
            return UnityEngine.GUID.TryParse(sceneGuid, out UnityEngine.GUID guid) &&
                   AssetDatabase.GetMainAssetTypeFromGUID(guid) == typeof(SceneAsset);
        }

        /// <summary>
        ///     Repairs potential remnants of a merge: sorts the entries, merges ones that give one object the same
        ///     GUID twice, and drops orphans that share a GUID with a live entry. A GUID on two different objects is
        ///     ambiguous, so the user has to resolve it.
        /// </summary>
        /// <returns>
        ///     The number of entries removed. Also 0 when the entries were only sorted.
        /// </returns>
        internal static int RepairMerge(GuidRegistry registry)
        {
            List<GuidRegistry.Entry> entries = registry.entries;
            bool sorted = true;
            bool repeats = false;
            for (int i = 1; i < entries.Count; i++)
            {
                int order = string.CompareOrdinal(entries[i - 1].guid, entries[i].guid);
                sorted &= order <= 0;
                repeats |= order == 0;
            }

            return sorted && !repeats ? 0 : SortAndDeduplicate(registry);
        }

        /// <summary>
        ///     Sorts the entries and keeps one entry per target for each GUID. Returns how many were removed.
        /// </summary>
        /// <remarks>
        ///     GroupBy keeps the file's order within each group and OrderBy is stable, so the result depends only on
        ///     the file.
        /// </remarks>
        private static int SortAndDeduplicate(GuidRegistry registry)
        {
            int before = registry.entries.Count;
            registry.entries = registry.entries
                .GroupBy(entry => entry.guid, StringComparer.Ordinal)
                .OrderBy(sameGuid => sameGuid.Key, StringComparer.Ordinal)
                .SelectMany(DropMergeCopies)
                .ToList();
            return before - registry.entries.Count;
        }

        /// <summary>
        ///     Takes all the entries that hold one GUID and drops the copies a merge left behind. Each case:
        ///     <list type="bullet">
        ///         <item>The same object is listed more than once: only its first entry stays.</item>
        ///         <item>The GUID also has an orphan entry: the orphan goes, because a live object holds the GUID.</item>
        ///         <item>Only orphans hold the GUID: the first one stays, so the GUID isn't lost.</item>
        ///         <item>Different objects hold the GUID: they all stay, for the user to resolve.</item>
        ///     </list>
        /// </summary>
        private static List<GuidRegistry.Entry> DropMergeCopies(IEnumerable<GuidRegistry.Entry> entriesWithOneGuid)
        {
            var kept = new List<GuidRegistry.Entry>();
            foreach (GuidRegistry.Entry entry in entriesWithOneGuid)
            {
                // Orphans are only kept when nothing else is.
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
        ///     Clears copied scenes as a player build processes them. The scene file is left as it is. Play Mode
        ///     clears them in <see cref="GuidRegistry" />'s Awake instead, before the registry registers its GUIDs.
        /// </summary>
        internal sealed class SceneProcessor : IProcessSceneWithReport
        {
            public int callbackOrder => 0;

            public void OnProcessScene(Scene scene, BuildReport report)
            {
                // Without a report, Play Mode in the Editor is loading the scene.
                if (report == null)
                {
                    return;
                }

                GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
                if (registry)
                {
                    ClearIfCopy(registry);
                }
            }
        }
    }
}
