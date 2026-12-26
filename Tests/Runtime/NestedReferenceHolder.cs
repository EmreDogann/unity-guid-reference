using System;
using System.Collections.Generic;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Has GUID references at every depth at which a scene can serialize them.</summary>
    public class NestedReferenceHolder : MonoBehaviour
    {
        /// <summary>
        ///     This field has the same name as the GUID field inside a reference, but it isn't part of one and must not
        ///     be cleared.
        /// </summary>
        public string guid;

        public GuidReference[] array = new GuidReference[0];
        public List<GuidReference> list = new List<GuidReference>();
        public Nested nested = new Nested();
        public List<Nested> nestedList = new List<Nested>();

        [SerializeReference]
        public Node node;

        /// <summary>Here, the references themselves are managed references.</summary>
        [SerializeReference]
        public List<GuidReferenceBase> managed = new List<GuidReferenceBase>();

        [Serializable]
        public class Nested
        {
            public int[] numbers = { 1, 2, 3 };
            public GuidReference reference = new GuidReference();
        }

        [Serializable]
        public class Node
        {
            public GuidReference reference = new GuidReference();

            [SerializeReference]
            public Node next;
        }
    }
}
