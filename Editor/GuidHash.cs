using System;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     The deterministic GUID of a scene object. Using GlobalObjectID as a building block.
    ///     Specification - SHA-256 Hash of (keeping the first 16 bytes):
    ///     - Version tag `UGR1`
    ///     - Scene's asset GUID (16 bytes)
    ///     - Normalised fileID (8 bytes, little-endian)
    ///     - Salt (4 bytes, little-endian)
    /// </summary>
    internal static class GuidHash
    {
        private const ulong FileIdMask = 0x7fffffffffffffff;

        private static readonly byte[] VersionTag = { (byte)'U', (byte)'G', (byte)'R', (byte)'1' };

        // Reusing like this is not thread-safe.
        private static readonly SHA256 Sha = SHA256.Create();

        /// <summary>
        ///     The fileID an object keeps when its prefab instance is unpacked using the formula:
        ///     `(a ^ p) & 0x7fffffffffffffff`
        ///     where `a` is its fileID in the source prefab and `p` the PrefabInstance fileID (0 outside prefabs).
        ///     Normalizing here means making everything the unpacked ID, so unpacking prefab instance doesn't break
        ///     the hash.
        /// </summary>
        /// <remarks>
        ///     Unity doesn't document this formula. Sources:
        ///     https://discussions.unity.com/t/how-is-fileid-generated-for-m_correspondingsourceobject/754235#post-4851011
        ///     https://uninomicon.com/globalobjectid
        /// </remarks>
        internal static ulong NormalizeFileId(ulong targetObjectId, ulong targetPrefabId)
        {
            return (targetObjectId ^ targetPrefabId) & FileIdMask;
        }

        internal static ulong NormalizeFileId(GlobalObjectId id)
        {
            return NormalizeFileId(id.targetObjectId, id.targetPrefabId);
        }

        /// <summary>
        ///     The hash for one salt. May be all zero, which callers skip.
        ///     Salt helps handle rare collisions.
        /// </summary>
        internal static GUID Compute(GUID sceneAssetGuid, ulong normalizedFileId, uint salt)
        {
            var input = new byte[VersionTag.Length + 16 + 8 + 4];
            VersionTag.CopyTo(input, 0);

            string scene = sceneAssetGuid.ToString();
            for (int i = 0; i < 16; i++)
            {
                input[4 + i] = Convert.ToByte(scene.Substring(i * 2, 2), 16);
            }

            for (int i = 0; i < 8; i++)
            {
                input[20 + i] = (byte)(normalizedFileId >> (8 * i));
            }

            for (int i = 0; i < 4; i++)
            {
                input[28 + i] = (byte)(salt >> (8 * i));
            }

            byte[] hash = Sha.ComputeHash(input);

            var text = new StringBuilder(32);
            for (int i = 0; i < 16; i++)
            {
                text.Append(hash[i].ToString("x2"));
            }

            GUID.TryParse(text.ToString(), out GUID guid);
            return guid;
        }
    }
}
