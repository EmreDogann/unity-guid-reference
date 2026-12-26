using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Describes the target of a GUID, so that the target can be found even if its registry entry is missing.
    ///     It is saved as one line of text, which has one of these formats:
    ///     <code>guidref/[GUID]/[scene asset GUID]/[normalised fileID]/[type]/</code> for references
    ///     <code>guidref/entry/[GUID]/[type]/</code> for registry entries
    /// </summary>
    internal readonly struct CachedTarget : IEquatable<CachedTarget>
    {
        /// <summary>Every line starts with this text, so that the lines can be found in any file.</summary>
        internal const string Marker = "guidref/";

        private const string EntryPart = "entry";
        private const byte Separator = (byte)'/';

        /// <summary>Unity gives this fileID to the script in every .cs file.</summary>
        private const long ScriptFileId = 11500000;

        [NoAutoStaticsCleanup]
        private static readonly Dictionary<Type, (string Id, Hash128 Hash)> TypeIds = new Dictionary<Type, (string, Hash128)>();

        internal readonly GUID Guid;

        /// <summary>This is the asset GUID of the target's scene.</summary>
        internal readonly GUID Scene;

        /// <summary>
        ///     This is the target's fileID as <see cref="GuidHash.NormalizeFileId(GlobalObjectId)" /> returns it.
        /// </summary>
        internal readonly ulong FileId;

        /// <summary>
        ///     This is a hash of the target's <see cref="GetTypeId" />, which is faster to compare than the text.
        /// </summary>
        internal readonly Hash128 Type;

        /// <summary>
        ///     Identifies the target in its scene. The fileID alone isn't enough, because a new component can get the
        ///     fileID of one that was deleted.
        /// </summary>
        internal (ulong FileId, Hash128 Type) Key => (FileId, Type);

        private CachedTarget(GUID guid, GUID scene, ulong fileId, Hash128 type)
        {
            Guid = guid;
            Scene = scene;
            FileId = fileId;
            Type = type;
        }

        /// <summary>
        ///     Returns the line for a reference, or an empty string if the target isn't in a saved scene.
        /// </summary>
        internal static string FormatReferenceLine(GUID guid, Object obj)
        {
            if (!SceneObjects.TryGetGuidTarget(obj, out Object target, out GameObject go))
            {
                return string.Empty;
            }

            (GUID scene, ulong fileId) = GuidUtility.GetSceneGuidAndFileId(target, go.scene);
            return scene.Empty() || fileId == 0 ? string.Empty : $"{Marker}{guid}/{scene}/{fileId}/{GetTypeId(target)}/";
        }

        internal static string FormatEntryLine(GUID guid, Object target)
        {
            return $"{Marker}{EntryPart}/{guid}/{GetTypeId(target)}/";
        }

        /// <summary>
        ///     Returns the asset GUID of the object's script, or the type's full name if it is a built-in type.
        /// </summary>
        internal static string GetTypeId(Object target)
        {
            return GetTypeIdAndHash(target).Id;
        }

        /// <summary>Returns the hash that <see cref="Type" /> has for targets like this object.</summary>
        internal static Hash128 GetTypeHash(Object target)
        {
            return GetTypeIdAndHash(target).Hash;
        }

        private static (string Id, Hash128 Hash) GetTypeIdAndHash(Object target)
        {
            Type type = target.GetType();
            if (!TypeIds.TryGetValue(type, out (string, Hash128) known))
            {
                MonoScript script = target is MonoBehaviour behaviour ? MonoScript.FromMonoBehaviour(behaviour) : null;
                string id = !script || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long fileId) ? type.FullName
                    : fileId == ScriptFileId ? guid
                    : $"{guid}:{fileId}";
                known = (id, Hash128.Compute(id));
                TypeIds.Add(type, known);
            }

            return known;
        }

        internal static bool TryParseReferenceLine(string line, out CachedTarget target)
        {
            target = default;
            return line != null && line.StartsWith(Marker, StringComparison.Ordinal) &&
                   TryParseAfterMarker(Encoding.ASCII.GetBytes(line).AsSpan(Marker.Length), out target, out bool isEntry) && !isEntry;
        }

        /// <summary>
        ///     Parses the part of a line that follows its <see cref="Marker" />. This runs on background threads, so it
        ///     can't use any Unity API that is limited to the main thread.
        /// </summary>
        internal static bool TryParseAfterMarker(ReadOnlySpan<byte> text, out CachedTarget target, out bool isEntry)
        {
            target = default;
            ReadOnlySpan<byte> part = TakeNextPart(ref text);
            isEntry = part.Length == EntryPart.Length;
            if (!TryParseGuid(isEntry ? TakeNextPart(ref text) : part, out GUID guid))
            {
                return false;
            }

            GUID scene = default;
            ulong fileId = 0;
            if (!isEntry && (!TryParseGuid(TakeNextPart(ref text), out scene) || !TryParseNumber(TakeNextPart(ref text), out fileId)))
            {
                return false;
            }

            ReadOnlySpan<byte> type = TakeNextPart(ref text);
            target = new CachedTarget(guid, scene, fileId, Hash128.Compute(Encoding.ASCII.GetString(type)));
            return type.Length > 0;
        }

        /// <summary>
        ///     Removes the next part from the text and returns it, or returns an empty span if there is no separator
        ///     left.
        /// </summary>
        private static ReadOnlySpan<byte> TakeNextPart(ref ReadOnlySpan<byte> text)
        {
            int length = text.IndexOf(Separator);
            if (length < 0)
            {
                return default;
            }

            ReadOnlySpan<byte> part = text.Slice(0, length);
            text = text.Slice(length + 1);
            return part;
        }

        private static bool TryParseGuid(ReadOnlySpan<byte> text, out GUID guid)
        {
            guid = default;
            return text.Length == 32 && GUID.TryParse(Encoding.ASCII.GetString(text), out guid);
        }

        private static bool TryParseNumber(ReadOnlySpan<byte> text, out ulong number)
        {
            return Utf8Parser.TryParse(text, out number, out int read) && read == text.Length;
        }

        public bool Equals(CachedTarget other)
        {
            return Guid == other.Guid && Scene == other.Scene && FileId == other.FileId && Type == other.Type;
        }

        public override bool Equals(object obj)
        {
            return obj is CachedTarget other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Guid, FileId);
        }
    }
}
