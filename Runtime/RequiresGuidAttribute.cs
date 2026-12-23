using System;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     Gives every instance of this component in a scene a GUID, created in the Editor, so a save system can store
    ///     its state by <see cref="GuidManager.TryGetGuid" /> even though no reference points at it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public sealed class RequiresGuidAttribute : Attribute
    {
        /// <summary>Gives the GUID to the component's GameObject instead of the component.</summary>
        public bool OnGameObject { get; set; }
    }
}
