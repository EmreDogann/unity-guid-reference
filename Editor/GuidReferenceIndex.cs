using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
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

        // More don't read faster.
        private const int MaxThreads = 8;

        /// <summary>The files that can hold a reference.</summary>
        private static readonly string[] Extensions = { ".unity", ".prefab", ".asset", ".playable", ".controller" };

        // Lazy constructed.
        private static GuidReferenceIndex _current;

        // By asset path, without empty ones.
        private readonly Dictionary<string, FileGuids> _files = new Dictionary<string, FileGuids>(StringComparer.Ordinal);

        /// <summary>The project's index, from the cache if there is one.</summary>
        internal static GuidReferenceIndex Current
        {
            get
            {
                if (Existing == null)
                {
                    _current = Build();
                    _current.Save(CachePath);
                }

                return _current;
            }
        }

        /// <summary>The project's index, or null if nothing has used it yet.</summary>
        private static GuidReferenceIndex Existing => _current ??= Load(CachePath);

        /// <summary>The files with a reference or a registry entry, by asset path.</summary>
        internal IReadOnlyDictionary<string, FileGuids> Files => _files;

        /// <summary>Reads every file in the project.</summary>
        internal static GuidReferenceIndex Build()
        {
            var index = new GuidReferenceIndex();
            index.Update(AssetDatabase.GetAllAssetPaths().Where(IsIndexed), Array.Empty<string>());
            return index;
        }

        /// <summary>The referenced objects in a scene, by its asset GUID.</summary>
        internal CachedTarget[] GetTargets(GUID scene)
        {
            return _files.Values.SelectMany(file => file.References).Where(target => target.Scene == scene).Distinct().ToArray();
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

            string[] paths = changed.ToArray();

            // A package's files aren't at their asset path.
            string[] filePaths = paths.Select(FileUtil.GetPhysicalPath).ToArray();
            var read = new FileGuids[paths.Length];
            Parallel.For(0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = MaxThreads },
                i => read[i] = Read(paths[i], filePaths[i]));

            for (int i = 0; i < paths.Length; i++)
            {
                updated |= Set(paths[i], read[i]);
            }

            return updated;
        }

        /// <returns>Null if the file is gone, or the known content if it can't be read.</returns>
        private FileGuids Read(string path, string filePath)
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

        private bool Set(string path, FileGuids file)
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

                if (Existing == null)
                {
                    // A cache from another version would miss this change.
                    File.Delete(CachePath);
                }
                else if (_current.Update(changed, removed))
                {
                    _current.Save(CachePath);
                }
            }
        }
    }
}
