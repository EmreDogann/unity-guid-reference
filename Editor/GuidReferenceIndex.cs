using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using GUID = UnityEngine.GUID;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Lists the GUID references and registry entries in all files of the project. It is updated whenever Unity
    ///     imports files, and is cached in the Library folder.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed class GuidReferenceIndex
    {
        private const string CachePath = "Library/GuidReferenceIndex.bin";

        private const int BackgroundThreads = 2;

        /// <summary>Only files with these extensions can have references to scene objects.</summary>
        private static readonly string[] Extensions = { ".unity", ".prefab", ".asset", ".playable", ".controller" };

        // The index is only loaded or built when it is first needed.
        private static GuidReferenceIndex _current;
        private static int _progressId;
        private static bool _isCacheOutdated;

        // The keys are asset paths, and files without any references or registry entries are left out.
        private readonly Dictionary<string, FileGuids> _files = new Dictionary<string, FileGuids>(StringComparer.Ordinal);

        // A cached index can be incomplete, because files that were imported while this package wasn't installed are
        // missing from it.
        private bool _isFromCache;

        /// <summary>Gets the project's index. If there is none yet, this waits until all files are read.</summary>
        internal static GuidReferenceIndex Current => Existing ?? BuildAndSaveCurrent();

        /// <summary>Gets the project's index, or null if there is none yet.</summary>
        internal static GuidReferenceIndex Existing => _current ??= BackgroundScan == null ? LoadCache(CachePath) : null;

        /// <summary>Gets the scan that builds the index in the background, or null if none is running.</summary>
        internal static GuidFileScan BackgroundScan { get; private set; }

        internal IReadOnlyDictionary<string, FileGuids> Files => _files;

        /// <summary>
        ///     Gets the targets of all references. A target is listed several times if several files reference it.
        /// </summary>
        internal IEnumerable<CachedTarget> References => _files.Values.SelectMany(file => file.References);

        /// <summary>Returns the paths of all scenes whose saved registry lists the GUID.</summary>
        internal string[] FindScenesListing(GUID guid)
        {
            return _files.Where(file => Array.IndexOf(file.Value.Registered, guid) >= 0 && file.Key.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                .Select(file => file.Key).ToArray();
        }

        /// <summary>Waits for the background scan to finish, or reads all files if no scan is running.</summary>
        private static GuidReferenceIndex BuildAndSaveCurrent()
        {
            GuidFileScan scan = DetachBackgroundScan() ?? CreateProjectScan();
            scan.WaitAndUpdateIndex();
            _current = scan.Index;
            SaveCurrent();
            SceneBuildDependencies.RequestDependencyUpdate();
            ReferencedObjects.RequestSearch();
            return _current;
        }

        /// <summary>
        ///     Reads all files before a build, because a cached index can be incomplete. This is skipped if the files
        ///     were already read since the last script reload.
        /// </summary>
        internal static void EnsureBuiltFromFiles()
        {
            if (_current == null || _current._isFromCache)
            {
                BuildAndSaveCurrent();
                ReferencedObjects.ClearSavedTargets();
            }
        }

        [InitializeOnLoadMethod]
        private static void StartScanIfNoIndex()
        {
            // In batch mode, the index is built on the first import instead, because a script can need it before the
            // first Editor update.
            if (Application.isBatchMode)
            {
                return;
            }

            if (Existing == null)
            {
                StartBackgroundScan(BackgroundThreads);
            }

            // The scan has to finish before Play Mode starts, so that lookups in the game never have to wait for it.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode && BackgroundScan != null)
                {
                    _ = Current;
                }
            };

            AssemblyReloadEvents.beforeAssemblyReload += CancelScanAndSaveOutdatedCache;
            EditorApplication.quitting += CancelScanAndSaveOutdatedCache;
        }

        private static void CancelScanAndSaveOutdatedCache()
        {
            CancelBackgroundScan();
            if (_isCacheOutdated && _current != null)
            {
                SaveCurrent();
            }
        }

        /// <summary>
        ///     Saves the current index. If the file can't be written now, for example because a backup tool is reading it,
        ///     this is tried again later.
        /// </summary>
        private static void SaveCurrent()
        {
            try
            {
                _current.SaveCache(CachePath);
                _isCacheOutdated = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _isCacheOutdated = true;
                Debug.LogWarning($"[Cross Scene References] Couldn't write '{CachePath}'. Unity tries again after the next import and before the " +
                                 $"next script reload.\n{e.Message}");
            }
        }

        /// <summary>Discards the current index and builds a new one in the background.</summary>
        internal static void StartBackgroundScan(int threads)
        {
            CancelBackgroundScan();
            _current = null;
            BackgroundScan = CreateProjectScan();
            BackgroundScan.EnsureThreadCount(threads);
            _progressId = Progress.Start("Looking for cross scene references", "Reading the project's files");
            EditorApplication.update += PollBackgroundScan;
        }

        private static void PollBackgroundScan()
        {
            // Unity still calls this method if an earlier callback in the same update has ended the scan.
            if (BackgroundScan == null)
            {
                return;
            }

            Progress.Report(_progressId, BackgroundScan.Progress);
            if (BackgroundScan.IsDone)
            {
                _ = Current;
            }
        }

        private static void CancelBackgroundScan()
        {
            DetachBackgroundScan()?.CancelAndWait();
        }

        private static GuidFileScan DetachBackgroundScan()
        {
            GuidFileScan scan = BackgroundScan;
            if (scan != null)
            {
                BackgroundScan = null;
                EditorApplication.update -= PollBackgroundScan;
                Progress.Remove(_progressId);
            }

            return scan;
        }

        private static GuidFileScan CreateProjectScan()
        {
            return new GuidFileScan(new GuidReferenceIndex(), AssetDatabase.GetAllAssetPaths().Where(CanHoldReferences));
        }

        internal static GuidReferenceIndex BuildFromAllFiles()
        {
            GuidFileScan scan = CreateProjectScan();
            scan.WaitAndUpdateIndex();
            return scan.Index;
        }

        /// <summary>
        ///     Removes the deleted files from the index and reads the changed ones again. Returns whether the index
        ///     changed.
        /// </summary>
        internal bool UpdateFiles(IEnumerable<string> changed, IEnumerable<string> removed)
        {
            bool updated = false;
            foreach (string path in removed)
            {
                updated |= _files.Remove(path);
            }

            return new GuidFileScan(this, changed).WaitAndUpdateIndex() || updated;
        }

        internal bool SetFile(string path, FileGuids file)
        {
            if (file == null || file.IsEmpty)
            {
                return _files.Remove(path);
            }

            if (_files.TryGetValue(path, out FileGuids known) && known.HasSameContent(file))
            {
                return false;
            }

            _files[path] = file;
            return true;
        }

        private static bool CanHoldReferences(string path)
        {
            return Array.Exists(Extensions, extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        ///     A cache can only be used by the same Unity version and the same build of this package that wrote it.
        /// </summary>
        private static string GetCacheVersion()
        {
            return $"{typeof(GuidReferenceIndex).Module.ModuleVersionId} {Application.unityVersion}";
        }

        internal void SaveCache(string cachePath)
        {
            using var writer = new BinaryWriter(File.Create(cachePath));
            writer.Write(GetCacheVersion());
            writer.Write(_files.Count);
            foreach (KeyValuePair<string, FileGuids> file in _files)
            {
                writer.Write(file.Key);
                WriteArray(writer, file.Value.References);
                WriteArray(writer, file.Value.Registered);
            }
        }

        /// <summary>
        ///     Returns the cached index, or null if there is no cache or if it was written by another version.
        /// </summary>
        internal static GuidReferenceIndex LoadCache(string cachePath)
        {
            if (!File.Exists(cachePath))
            {
                return null;
            }

            try
            {
                using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(cachePath)));
                if (reader.ReadString() != GetCacheVersion())
                {
                    return null;
                }

                var index = new GuidReferenceIndex { _isFromCache = true };
                for (int remaining = reader.ReadInt32(); remaining > 0; remaining--)
                {
                    index._files.Add(reader.ReadString(), new FileGuids(ReadArray<CachedTarget>(reader), ReadArray<GUID>(reader)));
                }

                return index;
            }
            catch (Exception)
            {
                // The cache is damaged, so the index has to be built again.
                return null;
            }
        }

        private static void WriteArray<T>(BinaryWriter writer, T[] items) where T : struct
        {
            writer.Write(items.Length);
            writer.Write(MemoryMarshal.AsBytes<T>(items));
        }

        private static T[] ReadArray<T>(BinaryReader reader) where T : struct
        {
            var items = new T[reader.ReadInt32()];
            Span<byte> bytes = MemoryMarshal.AsBytes(items.AsSpan());
            return reader.Read(bytes) == bytes.Length ? items : throw new EndOfStreamException();
        }

        private sealed class ImportHook : AssetPostprocessor
        {
            // Unity also calls this after every script reload, even if nothing was imported.
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom,
                bool didDomainReload)
            {
                UpdateIndex(imported, deleted, moved, movedFrom);
                SceneBuildDependencies.OnAssetsImported(imported, didDomainReload, Application.isBatchMode);
            }

            private static void UpdateIndex(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                string[] changed = imported.Concat(moved).Where(CanHoldReferences).Distinct().ToArray();
                string[] removed = deleted.Concat(movedFrom).Where(CanHoldReferences).ToArray();
                if (changed.Length == 0 && removed.Length == 0)
                {
                    return;
                }

                if (BackgroundScan != null)
                {
                    BackgroundScan.QueueChangedFiles(changed, removed);
                }
                else if (Existing == null)
                {
                    // The cache was written by another version and can't be updated with this change. It is deleted, so
                    // that it isn't used later without the change.
                    File.Delete(CachePath);
                }
                else if (_current.UpdateFiles(changed, removed))
                {
                    SaveCurrent();
                    ReferencedObjects.ClearSavedTargets();
                    SceneBuildDependencies.RequestDependencyUpdate();
                }
            }
        }
    }
}
