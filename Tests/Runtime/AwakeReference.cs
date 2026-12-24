using System;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Resolves a reference in its Awake, when its scene is still loading.</summary>
    public class AwakeReference : MonoBehaviour
    {
        /// <summary>Raised before the object resolves its own reference.</summary>
        public static event Action Awoken;

        public GuidReference reference = new GuidReference();
        public bool dontDestroyOnLoad;

        [NonSerialized]
        public GameObject Resolved;

        private void Awake()
        {
            if (dontDestroyOnLoad)
            {
                DontDestroyOnLoad(gameObject);
            }

            Awoken?.Invoke();
            Resolved = reference.GameObject;
        }
    }
}
