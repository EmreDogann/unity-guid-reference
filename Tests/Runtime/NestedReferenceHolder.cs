using System;
using System.Collections.Generic;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Holds GUID references at every depth a scene can serialize them.</summary>
    public class NestedReferenceHolder : MonoBehaviour
    {
        /// <summary>Named like a reference's own field, but it isn't one.</summary>
        public string guid;

        public GuidReference[] array = new GuidReference[0];
        public List<GuidReference> list = new List<GuidReference>();
        public Nested nested = new Nested();
        public List<Nested> nestedList = new List<Nested>();

        [SerializeReference]
        public Node node;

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
