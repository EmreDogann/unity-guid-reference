using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>A component that a save system would store by its GameObject's GUID.</summary>
    [RequiresGuid(OnGameObject = true)]
    public class RequiresGuidOnGameObject : MonoBehaviour
    {
    }
}
