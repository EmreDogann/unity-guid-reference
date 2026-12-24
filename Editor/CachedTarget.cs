using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using GUID = UnityEngine.GUID;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     What a cross scene reference stores about its target, so the target can be tracked down.
    ///     Saved as one line of text:
    ///     <code>guidref/[GUID]/[scene asset GUID]/[normalised fileID]/[type]/</code> for references
    ///     <code>guidref/entry/[GUID]/[type]/</code> for registry entries
    /// </summary>
    internal readonly struct CachedTarget : IEquatable<CachedTarget>
    {
        /// <summary>What every line starts with.</summary>
        internal const string Marker = "guidref/";

        private const string EntryPart = "entry";
        private const byte Separator = (byte)'/';

        /// <summary>The fileID of the only script in a .cs file.</summary>
        private const long ScriptFileId = 11500000;

        private static readonly Dictionary<Type, (string Id, Hash128 Hash)> TypeIds = new Dictionary<Type, (string, Hash128)>();

        internal readonly GUID Guid;

        /// <summary>The scene's asset GUID.</summary>
        internal readonly GUID Scene;

        /// <summary>The target's normalised fileID.</summary>
        internal readonly ulong FileId;

        /// <summary>The hash of the target's <see cref="GetTypeId" />.</summary>
        internal readonly Hash128 Type;

        private CachedTarget(GUID guid, GUID scene, ulong fileId, Hash128 type)
        {
            Guid = guid;
            Scene = scene;
            FileId = fileId;
            Type = type;
        }

        /// <summary>The line for a reference, or empty if its target isn't in a saved scene.</summary>
        internal static string Describe(GUID guid, Object obj)
        {
            if (!SceneObjects.GetGuidTarget(obj, out Object target, out GameObject go))
            {
                return string.Empty;
            }

            (GUID scene, ulong fileId) = GuidUtility.GetHashInput(target, go.scene);
            return scene.Empty() || fileId == 0 ? string.Empty : $"{Marker}{guid}/{scene}/{fileId}/{GetTypeId(target)}/";
        }

        /// <summary>The line for a registry entry.</summary>
        internal static string DescribeEntry(GUID guid, Object target)
        {
            return $"{Marker}{EntryPart}/{guid}/{GetTypeId(target)}/";
        }

        /// <summary>The asset GUID of the object's script, or the name of a built-in type.</summary>
        internal static string GetTypeId(Object target)
        {
            return GetTypeIdAndHash(target).Id;
        }

        /// <summary>Whether the object has the type the reference stores. Another component can take over a fileID.</summary>
        internal bool HasTypeOf(Object obj)
        {
            return Type == GetTypeIdAndHash(obj).Hash;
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

        internal static bool TryParse(string line, out CachedTarget target)
        {
            target = default;
            return line != null && line.StartsWith(Marker, StringComparison.Ordinal) &&
                   TryRead(Encoding.ASCII.GetBytes(line).AsSpan(Marker.Length), out target, out bool isEntry) && !isEntry;
        }

        /// <summary>Reads a line from after its <see cref="Marker" />, on any thread.</summary>
        internal static bool TryRead(ReadOnlySpan<byte> text, out CachedTarget target, out bool isEntry)
        {
            target = default;
            ReadOnlySpan<byte> part = Take(ref text);
            isEntry = part.Length == EntryPart.Length;
            if (!TryParseGuid(isEntry ? Take(ref text) : part, out GUID guid))
            {
                return false;
            }

            GUID scene = default;
            ulong fileId = 0;
            if (!isEntry && (!TryParseGuid(Take(ref text), out scene) || !TryParseNumber(Take(ref text), out fileId)))
            {
                return false;
            }

            ReadOnlySpan<byte> type = Take(ref text);
            target = new CachedTarget(guid, scene, fileId, Hash128.Compute(Encoding.ASCII.GetString(type)));
            return type.Length > 0;
        }

        /// <summary>Takes the next part, or nothing if no separator ends it.</summary>
        private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> text)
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
