using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>Resolves a reference in its Awake, when its scene hasn't finished loading.</summary>
    public class AwakeReference : MonoBehaviour
    {
        /// <summary>This is raised in Awake, before the object resolves its own reference.</summary>
        [NoAutoStaticsCleanup]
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
