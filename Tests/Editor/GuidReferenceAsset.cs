using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>A ScriptableObject with a GUID reference.</summary>
    public class GuidReferenceAsset : ScriptableObject
    {
        public GuidReference reference = new GuidReference();
    }
}
