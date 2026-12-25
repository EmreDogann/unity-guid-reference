using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GUID = UnityEngine.GUID;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>Holds the references and registered GUIDs that were found in a saved file.</summary>
    internal sealed class FileGuids
    {
        /// <summary>Each target is listed once, even if the file references it several times.</summary>
        internal readonly CachedTarget[] References;

        /// <summary>These are the GUIDs in the file's registry, including those of orphans.</summary>
        internal readonly GUID[] Registered;

        internal FileGuids(CachedTarget[] references, GUID[] registered)
        {
            References = references;
            Registered = registered;
        }

        internal bool IsEmpty => References.Length == 0 && Registered.Length == 0;

        internal bool HasSameContent(FileGuids other)
        {
            return References.SequenceEqual(other.References) && Registered.SequenceEqual(other.Registered);
        }
    }

    /// <summary>
    ///     Finds the lines that <see cref="CachedTarget" /> writes in text and binary files. It can be used on any
    ///     thread.
    /// </summary>
    internal static class GuidFileReader
    {
        internal const int BufferSize = 1 << 18;

        /// <summary>Every line is shorter than this.</summary>
        internal const int MaxLineLength = 1024;

        private static readonly byte[] Marker = Encoding.ASCII.GetBytes(CachedTarget.Marker);

        /// <param name="path">The path of the file on disk, which isn't the asset path for files in packages.</param>
        /// <param name="bufferSize">
        ///     The size of the pieces that the file is read in. It must be at least twice <see cref="MaxLineLength" />.
        /// </param>
        internal static FileGuids ReadGuids(string path, int bufferSize = BufferSize)
        {
            var references = new List<CachedTarget>();
            var registered = new List<GUID>();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1,
                FileOptions.SequentialScan);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
            int kept = 0;
            int read;
            while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
            {
                int filled = kept + read;
                CollectTargets(buffer.AsSpan(0, filled), references, registered);

                // A line can continue in the next piece, so the end of this piece is searched again together with the
                // next one.
                kept = Math.Min(filled, MaxLineLength);
                Buffer.BlockCopy(buffer, filled - kept, buffer, 0, kept);
            }

            ArrayPool<byte>.Shared.Return(buffer);
            return new FileGuids(references.Distinct().ToArray(), registered.Distinct().ToArray());
        }

        private static void CollectTargets(ReadOnlySpan<byte> bytes, List<CachedTarget> references, List<GUID> registered)
        {
            for (int found; (found = bytes.IndexOf(Marker)) >= 0;)
            {
                bytes = bytes.Slice(found + Marker.Length);
                if (!CachedTarget.TryParseAfterMarker(bytes.Slice(0, Math.Min(MaxLineLength, bytes.Length)), out CachedTarget target, out bool isEntry))
                {
                    continue;
                }

                if (isEntry)
                {
                    registered.Add(target.Guid);
                }
                else
                {
                    references.Add(target);
                }
            }
        }
    }
}
