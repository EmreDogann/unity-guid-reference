using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using GUID = UnityEngine.GUID;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     A project-wide index of all GUID references. Used for baking during build, and reference repairing.
    ///     Kept up to date as Unity imports files, and cached in the Library folder.
    /// </summary>
    internal sealed class GuidReferenceIndex
    {
        private const string CachePath = "Library/GuidReferenceIndex.bin";

        private const int BackgroundThreads = 2;

        /// <summary>The files that can hold a reference.</summary>
        private static readonly string[] Extensions = { ".unity", ".prefab", ".asset", ".playable", ".controller" };

        // Lazy constructed.
        private static GuidReferenceIndex _current;
        private static int _progressId;

        // By asset path, without empty ones.
        private readonly Dictionary<string, FileGuids> _files = new Dictionary<string, FileGuids>(StringComparer.Ordinal);

        /// <summary>The project's index. Waits for the background scan if that still runs.</summary>
        internal static GuidReferenceIndex Current
        {
            get
            {
                if (Existing == null)
                {
                    GuidFileScan scan = TakeScan() ?? CreateScan();
                    scan.Finish();
                    _current = scan.Index;
                    _current.Save(CachePath);
                }

                return _current;
            }
        }

        /// <summary>The project's index, or null if there is none yet.</summary>
        internal static GuidReferenceIndex Existing => _current ??= Scan == null ? Load(CachePath) : null;

        /// <summary>The background scan that makes the index, or null if none runs.</summary>
        internal static GuidFileScan Scan { get; private set; }

        /// <summary>The files with a reference or a registry entry, by asset path.</summary>
        internal IReadOnlyDictionary<string, FileGuids> Files => _files;

        [InitializeOnLoadMethod]
        private static void ScanIfNeeded()
        {
            // Nobody works in batch mode, so there the first use builds the index.
            if (Application.isBatchMode)
            {
                return;
            }

            // Later, because Unity may still be importing.
            EditorApplication.delayCall += () =>
            {
                if (Existing == null && Scan == null)
                {
                    StartScan(BackgroundThreads);
                }
            };

            // The game's lookups must not have to wait.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode && Scan != null)
                {
                    _ = Current;
                }
            };

            AssemblyReloadEvents.beforeAssemblyReload += StopScan;
            EditorApplication.quitting += StopScan;
        }

        /// <summary>Makes the index anew in the background.</summary>
        internal static void StartScan(int threads)
        {
            StopScan();
            _current = null;
            Scan = CreateScan();
            Scan.UseThreads(threads);
            _progressId = Progress.Start("Looking for GUID references", "Reading the project's files");
            EditorApplication.update += FollowScan;
        }

        private static void FollowScan()
        {
            // Unity still calls this if an earlier callback in the same update ended the scan.
            if (Scan == null)
            {
                return;
            }

            Progress.Report(_progressId, Scan.Progress);
            if (Scan.IsDone)
            {
                _ = Current;
            }
        }

        private static void StopScan()
        {
            TakeScan()?.Stop();
        }

        private static GuidFileScan TakeScan()
        {
            GuidFileScan scan = Scan;
            if (scan != null)
            {
                Scan = null;
                EditorApplication.update -= FollowScan;
                Progress.Remove(_progressId);
            }

            return scan;
        }

        /// <summary>A scan of every file in the project.</summary>
        private static GuidFileScan CreateScan()
        {
            return new GuidFileScan(new GuidReferenceIndex(), AssetDatabase.GetAllAssetPaths().Where(IsIndexed));
        }

        /// <summary>Reads every file in the project.</summary>
        internal static GuidReferenceIndex Build()
        {
            GuidFileScan scan = CreateScan();
            scan.Finish();
            return scan.Index;
        }

        /// <summary>Forgets the removed files, then reads the changed ones.</summary>
        /// <returns>Whether the index changed.</returns>
        internal bool Update(IEnumerable<string> changed, IEnumerable<string> removed)
        {
            bool updated = false;
            foreach (string path in removed)
            {
                updated |= _files.Remove(path);
            }

            return new GuidFileScan(this, changed).Finish() || updated;
        }

        /// <returns>Null if the file is gone, or the known content if it can't be read.</returns>
        internal FileGuids Read(string path, string filePath)
        {
            try
            {
                return GuidFileReader.Read(filePath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (!File.Exists(filePath))
                {
                    return null;
                }

                Debug.LogWarning($"[GuidReference] Couldn't read '{path}', so new references in it may not resolve: {exception.Message}");
                return _files.TryGetValue(path, out FileGuids known) ? known : null;
            }
        }

        internal bool Set(string path, FileGuids file)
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

        private static bool IsIndexed(string path)
        {
            return Array.Exists(Extensions, extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The build of this code and the Unity version, which a cache has to match.</summary>
        private static string GetCacheVersion()
        {
            return $"{typeof(GuidReferenceIndex).Module.ModuleVersionId} {Application.unityVersion}";
        }

        internal void Save(string cachePath)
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

        /// <returns>Null if there's no valid cache for these versions.</returns>
        internal static GuidReferenceIndex Load(string cachePath)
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

                var index = new GuidReferenceIndex();
                for (int remaining = reader.ReadInt32(); remaining > 0; remaining--)
                {
                    index._files.Add(reader.ReadString(), new FileGuids(ReadArray<CachedTarget>(reader), ReadArray<GUID>(reader)));
                }

                return index;
            }
            catch (Exception)
            {
                // Damaged, so it's made again.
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
            Span<byte> bytes = MemoryMarshal.AsBytes<T>(items);
            return reader.Read(bytes) == bytes.Length ? items : throw new EndOfStreamException();
        }

        /// <summary>Rereads each file that Unity imports.</summary>
        private sealed class ImportHook : AssetPostprocessor
        {
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                string[] changed = imported.Concat(moved).Where(IsIndexed).Distinct().ToArray();
                string[] removed = deleted.Concat(movedFrom).Where(IsIndexed).ToArray();
                if (changed.Length == 0 && removed.Length == 0)
                {
                    return;
                }

                if (Scan != null)
                {
                    Scan.ReadAgain(changed, removed);
                }
                else if (Existing == null)
                {
                    // A cache from another version would miss this change.
                    File.Delete(CachePath);
                }
                else if (_current.Update(changed, removed))
                {
                    _current.Save(CachePath);
                    ReferencedObjects.OnReferencesChanged();
                }
            }
        }
    }
}
