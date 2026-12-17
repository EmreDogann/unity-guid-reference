namespace EmreeDev.UnityGuidReference.Tests
{
    public static class RuntimeTestData
    {
        public const string Folder = "Assets/__GuidPlayModeTests";
        public const string SceneName = "GuidRegistryRuntime";
        public const string ScenePath = Folder + "/" + SceneName + ".unity";
        public const string CratePrefabPath = Folder + "/Crate.prefab";

        public const string HintPrefabPath = Folder + "/HintOnly.prefab";
        public const string ControlMaterialPath = Folder + "/Control.mat";

        public const string PlainName = "Plain";
        public const string InactiveName = "Inactive";
        public const string CrateName = "Crate";
        public const string LidName = "Lid";

        // Not in sorted order on purpose: the registry sorts them.
        public const string PlainGuid = "a1000000000000000000000000000001";
        public const string ColliderGuid = "0b000000000000000000000000000002";
        public const string InactiveGuid = "f3000000000000000000000000000003";
        public const string CrateGuid = "5d000000000000000000000000000004";
        public const string LidGuid = "7e000000000000000000000000000005";

        /// <summary>An entry whose target was deleted before the scene was saved.</summary>
        public const string OrphanGuid = "c6000000000000000000000000000006";

        public const int RegisteredCount = 5;
    }
}
