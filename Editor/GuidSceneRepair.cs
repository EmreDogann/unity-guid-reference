using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Content;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Repairs a registry's entries before it registers:
    ///     <list type="bullet">
    ///         <item>
    ///             A copied scene loses its GUIDs, which belong to the original. A scene is a copy if its asset GUID
    ///             isn't the one its registry stores.
    ///         </item>
    ///         <item>
    ///             In the case of something like a version control merge, a GUID listed twice for one object becomes
    ///             one entry. One GUID listed on two objects is left for the user to resolve.
    ///         </item>
    ///         <item>An entry whose text isn't a GUID is removed, since nothing can refer to it.</item>
    ///         <item>A scene's second registry is folded into its first.</item>
    ///     </list>
    /// </summary>
    /// <remarks>
    ///     A scene that is opening can't be listed or saved yet, so what needs that waits for the next Editor update.
    ///     Play Mode and player builds only clear copies: the lookup's index already leaves orphans out, ignores the
    ///     order and keeps the first entry of a repeated GUID.
    /// </remarks>
    [InitializeOnLoad]
    internal static class GuidSceneRepair
    {
        // The GUIDs each copied scene lost, whose references are still to be cleared.
        private static readonly Dictionary<Scene, HashSet<string>> OpenedCopies = new Dictionary<Scene, HashSet<string>>();
        private static readonly List<GuidRegistry> FoldedRegistries = new List<GuidRegistry>();
        private static readonly EditorDeferred DeferredFinish = new EditorDeferred(FinishOpened);

        static GuidSceneRepair()
        {
            GuidRegistry.EditorRepair = RepairBeforeRegistering;
            EditorSceneManager.sceneOpened += (scene, _) => WarnOpened(scene);
            EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        /// <returns>False for a registry that was folded into another, which must not register.</returns>
        private static bool RepairBeforeRegistering(GuidRegistry registry)
        {
            Scene scene = registry.gameObject.scene;
            HashSet<string> lostGuids = ClearIfCopy(registry);
            if (Application.isPlaying)
            {
                // The scene's objects can be listed here, and no other script has used its references yet.
                if (lostGuids != null)
                {
                    GuidReferenceUtility.ClearReferences(scene, lostGuids);
                }

                return true;
            }

            if (lostGuids != null)
            {
                if (OpenedCopies.TryGetValue(scene, out HashSet<string> earlier))
                {
                    lostGuids.UnionWith(earlier);
                }

                OpenedCopies[scene] = lostGuids;
                DeferredFinish.Request();
            }

            RepairMerge(registry);

            GuidRegistry first = GuidRegistryUtility.FindRegistry(scene);
            if (first == registry || !GuidLookup.Registries.Contains(first))
            {
                return true;
            }

            using (GuidRegistryUtility.Edit(first, undo: false))
            {
                first.entries.AddRange(registry.entries);
                RepairMerge(first);
            }

            registry.entries = new List<GuidRegistry.Entry>();
            FoldedRegistries.Add(registry);
            DeferredFinish.Request();
            return false;
        }

        /// <summary>
        ///     Does what had to wait until the opened scenes were loaded.
        /// </summary>
        private static void FinishOpened()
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
                    FinishCopy(copy.Key, copy.Value);
                }
            }
        }

        /// <summary>
        ///     Clears a copied scene's references to the GUIDs it lost, and saves it. It stays dirty if the save fails.
        /// </summary>
        private static void FinishCopy(Scene scene, HashSet<string> lostGuids)
        {
            GuidReferenceUtility.ClearReferences(scene, lostGuids);
            if (GuidRegistryUtility.IsEditing)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
        }

        private static void OnSceneSaved(Scene scene)
        {
            if (!GuidRegistryUtility.IsEditing)
            {
                return;
            }

            // "Save As" case: the new file has no asset GUID until it is written.
            GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
            if (registry && AdoptScene(registry))
            {
                HashSet<string> lostGuids;
                using (GuidRegistryUtility.Edit(registry, undo: false))
                {
                    lostGuids = TakeGuids(registry);
                }

                FinishCopy(scene, lostGuids);
            }
        }

        /// <summary>
        ///     Warns about the GUIDs an opened scene shares with another, or lists on several objects.
        /// </summary>
        private static void WarnOpened(Scene opened)
        {
            foreach (GuidRegistry registry in GuidLookup.Registries)
            {
                WarnShared(registry, opened);
            }
        }

        /// <summary>
        ///     Warns if the registry's objects share GUIDs with others that have them, where either scene is the opened one.
        /// </summary>
        private static void WarnShared(GuidRegistry registry, Scene opened)
        {
            const int maxNamed = 10;
            Scene scene = registry.gameObject.scene;
            var pairs = new List<string>();
            string winner = null;
            Object context = null;

            // From the entries, because the index holds only the first object of a GUID.
            foreach (GuidRegistry.Entry entry in registry.entries)
            {
                if (entry.target && GUID.TryParse(entry.guid, out GUID guid) && GuidLookup.TryResolve(guid, out Object holder) &&
                    holder != entry.target && SceneObjects.TryGetScene(holder, out Scene holderScene) &&
                    (scene == opened || holderScene == opened))
                {
                    winner ??= holderScene.name;
                    context ??= entry.target;
                    pairs.Add($"'{GuidRegistryUtility.GetLabel(entry.target)}' has the GUID of '{GuidRegistryUtility.GetLabel(holder)}' in '{holderScene.name}'");
                }
            }

            if (pairs.Count == 0)
            {
                return;
            }

            string more = pairs.Count > maxNamed ? $"\n\u2026 and {pairs.Count - maxNamed} more" : "";
            Debug.LogWarning(
                $"[GuidRegistry] {pairs.Count} GUID(s) in scene '{scene.name}' are already registered by '{winner}', whose objects keep " +
                $"them. If you delete one of the two objects, the other has the GUID:\n{string.Join("\n", pairs.Take(maxNamed))}{more}", context);
        }

        /// <summary>
        ///     Empties the registry if its scene is a copy.
        /// </summary>
        /// <returns>The GUIDs a copy lost, or null if the scene isn't a copy.</returns>
        private static HashSet<string> ClearIfCopy(GuidRegistry registry)
        {
            return AdoptScene(registry) ? TakeGuids(registry) : null;
        }

        /// <summary>
        ///     Stores the scene's asset GUID in the registry.
        /// </summary>
        /// <returns>Whether the scene is a copy: another scene was stored before.</returns>
        private static bool AdoptScene(GuidRegistry registry)
        {
            string sceneGuid = AssetDatabase.AssetPathToGUID(registry.gameObject.scene.path);
            if (string.IsNullOrEmpty(sceneGuid) || registry.sceneGuid == sceneGuid)
            {
                return false;
            }

            // A new registry, or one in a scene that was never saved, has none.
            bool copy = !string.IsNullOrEmpty(registry.sceneGuid);
            registry.sceneGuid = sceneGuid;
            return copy;
        }

        private static HashSet<string> TakeGuids(GuidRegistry registry)
        {
            var guids = new HashSet<string>(registry.entries.Select(entry => entry.guid), StringComparer.Ordinal);
            registry.entries = new List<GuidRegistry.Entry>();
            if (guids.Count > 0)
            {
                Debug.Log($"[GuidRegistry] Cleared {guids.Count} GUID(s) from '{registry.gameObject.scene.path}', because it's a copy of the scene " +
                          "they were created in.");
            }

            return guids;
        }

        /// <summary>
        ///     Repairs potential remnants of a merge: removes entries with no valid GUID, sorts the rest, merges ones that
        ///     give one object the same GUID twice, and drops orphans that share a GUID with a live entry. A GUID on two
        ///     different objects is ambiguous, so the user has to resolve it.
        /// </summary>
        /// <returns>
        ///     The number of entries removed. Also 0 when the entries were only sorted.
        /// </returns>
        internal static int RepairMerge(GuidRegistry registry)
        {
            List<GuidRegistry.Entry> entries = registry.entries;
            int invalid = entries.RemoveAll(entry => !GUID.TryParse(entry.guid, out _));
            if (invalid > 0)
            {
                Debug.LogWarning($"[GuidRegistry] Removed {invalid} entries from scene '{registry.gameObject.scene.name}', because " +
                                 "their text isn't a GUID.", registry);
            }

            bool sorted = true;
            bool repeats = false;
            for (int i = 1; i < entries.Count; i++)
            {
                int order = string.CompareOrdinal(entries[i - 1].guid, entries[i].guid);
                sorted &= order <= 0;
                repeats |= order == 0;
            }

            return invalid + (sorted && !repeats ? 0 : SortAndDeduplicate(registry));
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
        ///     As a build processes a scene, clears it if it's a copy, then adds the entries that its references need. The
        ///     scene file is left as it is.
        /// </summary>
        internal sealed class SceneProcessor : AssetPostprocessor
        {
            /// <summary>To raise when a build's scenes should come out different, or Unity reuses those it built before.</summary>
            internal const uint Version = 1;

            public override uint GetVersion()
            {
                return Version;
            }

            internal void OnProcessScene(Scene scene, SceneImportContext sceneContext)
            {
                if (sceneContext.loadingReason == ProcessSceneMode.PlayMode)
                {
                    ReferencedObjects.OnSceneLoaded(scene);
                    return;
                }

                GuidRegistry registry = GuidRegistryUtility.FindRegistry(scene);
                if (registry && ClearIfCopy(registry) is { } lostGuids)
                {
                    // The copy's references to those GUIDs would resolve to the original's objects.
                    GuidReferenceUtility.ClearReferences(scene, lostGuids);
                }

                SceneBuildDependencies.AddEntries(scene, registry);
            }
        }
    }
}
