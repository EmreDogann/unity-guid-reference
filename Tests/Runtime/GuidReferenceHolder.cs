using System.Collections.Generic;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Holds every kind of GUID reference field, for the drawer, copy and Play Mode tests.</summary>
    public class GuidReferenceHolder : MonoBehaviour
    {
        public GuidReference gameObjectRef = new GuidReference();
        public GuidReference<BoxCollider> colliderRef = new GuidReference<BoxCollider>();
        public GuidReference[] array = new GuidReference[0];
        public List<GuidReference<BoxCollider>> list = new List<GuidReference<BoxCollider>>();
        public ColliderReference subclassRef = new ColliderReference();
    }

    [System.Serializable]
    public class ColliderReference : GuidReference<BoxCollider>
    {
    }
}
