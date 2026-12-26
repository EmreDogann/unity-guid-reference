using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Records whether its target still exists and whether the reference resolves while Play Mode stops.
    /// </summary>
    public class StopReference : MonoBehaviour
    {
        [NoAutoStaticsCleanup]
        public static readonly List<string> Results = new List<string>();

        public GuidReference reference = new GuidReference();
        public GameObject direct;

        private void OnApplicationQuit()
        {
            Record(nameof(OnApplicationQuit));
        }

        private void OnDisable()
        {
            Record(nameof(OnDisable));
        }

        private void OnDestroy()
        {
            Record(nameof(OnDestroy));
        }

        private void Record(string callback)
        {
            if (Application.isPlaying)
            {
                Results.Add($"{callback} {(bool)direct} {(bool)reference.GameObject}");
            }
        }
    }
}
