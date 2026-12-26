using System;
using System.Security.Cryptography;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Computes the deterministic GUID of a scene object, so that every machine creates the same GUID for it.
    ///     The GUID is made of the first 16 bytes of a SHA-256 hash of these values:
    ///     - Version tag `UGR1`
    ///     - Scene's asset GUID (16 bytes)
    ///     - Normalised fileID (8 bytes, little-endian)
    ///     - Salt (4 bytes, little-endian)
    /// </summary>
    internal static class GuidHash
    {
        private const ulong FileIdMask = 0x7fffffffffffffff;

        private static readonly byte[] VersionTag = { (byte)'U', (byte)'G', (byte)'R', (byte)'1' };

        // This instance is reused for every hash, so GUIDs can only be computed on one thread.
        [NoAutoStaticsCleanup]
        private static readonly SHA256 Sha = SHA256.Create();

        /// <summary>
        ///     Returns the fileID that an object has after its prefab instance is unpacked, so that unpacking doesn't
        ///     change its GUID.
        /// </summary>
        /// <remarks>
        ///     Unity computes it as <c>(a ^ p) &amp; 0x7fffffffffffffff</c>, where <c>a</c> is the fileID in the source
        ///     prefab and <c>p</c> is the fileID of the PrefabInstance, or 0 outside of prefabs. This isn't documented:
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
        ///     Computes the GUID for one salt, so that the caller can try another salt if the GUID is already used. The
        ///     result can be all zero, which isn't a valid GUID either.
        /// </summary>
        internal static GUID ComputeGuid(GUID sceneAssetGuid, ulong normalizedFileId, uint salt)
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
