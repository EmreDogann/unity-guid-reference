using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Unity saves this asset as binary, even in a project that forces text.</summary>
    [PreferBinarySerialization]
    public class BinaryReferenceAsset : GuidReferenceAsset
    {
    }
}
