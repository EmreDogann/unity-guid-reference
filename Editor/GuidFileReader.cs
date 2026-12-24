using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GUID = UnityEngine.GUID;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>What a file holds, as last saved.</summary>
    internal sealed class FileGuids
    {
        /// <summary>The targets of its references, each once.</summary>
        internal readonly CachedTarget[] References;

        /// <summary>The GUIDs in its registry, with or without a target.</summary>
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

    /// <summary>Finds the lines of <see cref="CachedTarget" /> in a text or binary file, on any thread.</summary>
    internal static class GuidFileReader
    {
        internal const int BufferSize = 1 << 18;

        /// <summary>More than the longest line.</summary>
        internal const int MaxLineLength = 1024;

        private static readonly byte[] Marker = Encoding.ASCII.GetBytes(CachedTarget.Marker);

        /// <param name="path">The file's path on disk.</param>
        /// <param name="bufferSize">At least twice <see cref="MaxLineLength" />.</param>
        internal static FileGuids Read(string path, int bufferSize = BufferSize)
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
                Scan(buffer.AsSpan(0, filled), references, registered);

                // The end is searched again, as a line may go on in the next piece.
                kept = Math.Min(filled, MaxLineLength);
                Buffer.BlockCopy(buffer, filled - kept, buffer, 0, kept);
            }

            ArrayPool<byte>.Shared.Return(buffer);
            return new FileGuids(references.Distinct().ToArray(), registered.Distinct().ToArray());
        }

        private static void Scan(ReadOnlySpan<byte> bytes, List<CachedTarget> references, List<GUID> registered)
        {
            for (int found; (found = bytes.IndexOf(Marker)) >= 0;)
            {
                bytes = bytes.Slice(found + Marker.Length);
                if (!CachedTarget.TryRead(bytes.Slice(0, Math.Min(MaxLineLength, bytes.Length)), out CachedTarget target, out bool isEntry))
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
