using System;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    public static class RuntimeTestData
    {
        public const string Folder = "Assets/__GuidPlayModeTests";
        public const string SceneName = "GuidRegistryRuntime";
        public const string ScenePath = Folder + "/" + SceneName + ".unity";
        public const string ReferencedSceneName = "GuidReferencedRuntime";
        public const string ReferencedScenePath = Folder + "/" + ReferencedSceneName + ".unity";
        public const string CratePrefabPath = Folder + "/Crate.prefab";

        public const string PlainName = "Plain";
        public const string InactiveName = "Inactive";
        public const string CrateName = "Crate";
        public const string LidName = "Lid";

        /// <summary>
        ///     This object has a <see cref="GuidReferenceHolder" /> with references to Plain and its collider. Its
        ///     array and list reference objects in the referenced scene, which has no registry.
        /// </summary>
        public const string HolderName = "Holder";

        // These GUIDs are intentionally not in order, because the registry has to sort them.
        public static readonly GUID PlainGuid = ParseGuid("a1000000000000000000000000000001");
        public static readonly GUID ColliderGuid = ParseGuid("0b000000000000000000000000000002");
        public static readonly GUID InactiveGuid = ParseGuid("f3000000000000000000000000000003");
        public static readonly GUID CrateGuid = ParseGuid("5d000000000000000000000000000004");
        public static readonly GUID LidGuid = ParseGuid("7e000000000000000000000000000005");

        /// <summary>The target of this GUID was deleted before the scene was saved.</summary>
        public static readonly GUID OrphanGuid = ParseGuid("c6000000000000000000000000000006");

        public const int RegisteredCount = 5;

        public static GUID ParseGuid(string text)
        {
            if (!GUID.TryParse(text, out GUID guid))
            {
                throw new ArgumentException($"{text} is not a GUID.");
            }

            return guid;
        }
    }
}
