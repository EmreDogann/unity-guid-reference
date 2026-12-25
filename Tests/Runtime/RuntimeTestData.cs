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
        ///     A <see cref="GuidReferenceHolder" /> that references Plain and its collider, and in its array and list the Plain,
        ///     Lid and collider of the referenced scene, which has no registry.
        /// </summary>
        public const string HolderName = "Holder";

        // Not in sorted order on purpose: the registry sorts them.
        public static readonly GUID PlainGuid = Parse("a1000000000000000000000000000001");
        public static readonly GUID ColliderGuid = Parse("0b000000000000000000000000000002");
        public static readonly GUID InactiveGuid = Parse("f3000000000000000000000000000003");
        public static readonly GUID CrateGuid = Parse("5d000000000000000000000000000004");
        public static readonly GUID LidGuid = Parse("7e000000000000000000000000000005");

        /// <summary>An entry whose target was deleted before the scene was saved.</summary>
        public static readonly GUID OrphanGuid = Parse("c6000000000000000000000000000006");

        public const int RegisteredCount = 5;

        public static GUID Parse(string text)
        {
            if (!GUID.TryParse(text, out GUID guid))
            {
                throw new ArgumentException($"{text} is not a GUID.");
            }

            return guid;
        }
    }
}
