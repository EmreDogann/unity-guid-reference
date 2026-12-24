using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>
    ///     GUIDs to targets and targets to GUIDs, built from one registry's entries.
    /// </summary>
    internal sealed class GuidIndex
    {
        private readonly Dictionary<GUID, Object> targets = new Dictionary<GUID, Object>();
        private readonly Dictionary<EntityId, List<GUID>> guids = new Dictionary<EntityId, List<GUID>>();

        internal Dictionary<GUID, Object>.KeyCollection Guids => targets.Keys;

        public Dictionary<GUID, Object>.Enumerator GetEnumerator()
        {
            return targets.GetEnumerator();
        }

        /// <summary>
        ///     Rebuilds the index from <paramref name="entries" />. Orphans are left out; a GUID listed twice keeps its
        ///     first target.
        /// </summary>
        /// <returns>The number of entries that have no valid GUID.</returns>
        internal int Build(IReadOnlyList<GuidRegistry.Entry> entries)
        {
            Clear();
            int invalid = 0;
            foreach (GuidRegistry.Entry entry in entries)
            {
                if (!GUID.TryParse(entry.guid, out GUID guid))
                {
                    invalid++;
                }
                else if (entry.target && !targets.ContainsKey(guid))
                {
                    Add(guid, entry.target);
                }
            }

            return invalid;
        }

        internal bool Contains(GUID guid)
        {
            return targets.ContainsKey(guid);
        }

        internal bool TryResolve(GUID guid, out Object target)
        {
            return targets.TryGetValue(guid, out target);
        }

        /// <summary>
        ///     The GUIDs of the target with <paramref name="id" />, in the order they were added, or null.
        /// </summary>
        internal List<GUID> GetGuids(EntityId id)
        {
            return guids.TryGetValue(id, out List<GUID> found) ? found : null;
        }

        internal void Add(GUID guid, Object target)
        {
            targets.Add(guid, target);
            EntityId id = target.GetEntityId();
            if (!guids.TryGetValue(id, out List<GUID> list))
            {
                list = new List<GUID>(1);
                guids.Add(id, list);
            }

            list.Add(guid);
        }

        /// <summary>
        ///     Adds <paramref name="guid" /> for <paramref name="target" />, replacing any target it had.
        /// </summary>
        internal void Set(GUID guid, Object target)
        {
            Remove(guid);
            Add(guid, target);
        }

        internal bool Remove(GUID guid)
        {
            if (!targets.Remove(guid, out Object removed))
            {
                return false;
            }

            // A destroyed object still has its entity ID, so its GUID list can be found.
            EntityId id = removed.GetEntityId();
            if (guids.TryGetValue(id, out List<GUID> list))
            {
                list.Remove(guid);
                if (list.Count == 0)
                {
                    guids.Remove(id);
                }
            }

            return true;
        }

        /// <summary>
        ///     Removes the GUIDs whose target is destroyed.
        /// </summary>
        /// <returns>The number of GUIDs removed.</returns>
        internal int RemoveDestroyed()
        {
            List<GUID> destroyed = null;
            foreach (KeyValuePair<GUID, Object> pair in targets)
            {
                if (!pair.Value)
                {
                    (destroyed ??= new List<GUID>()).Add(pair.Key);
                }
            }

            if (destroyed == null)
            {
                return 0;
            }

            foreach (GUID guid in destroyed)
            {
                Remove(guid);
            }

            return destroyed.Count;
        }

        /// <summary>
        ///     Whether <see cref="Build" /> would give the same GUIDs for the same C# objects. The entries are sorted.
        /// </summary>
        internal bool Matches(List<GuidRegistry.Entry> entries)
        {
            int live = 0;
            GUID last = default;
            foreach (GuidRegistry.Entry entry in entries)
            {
                // Only the first live target of a repeated GUID counts.
                if (!entry.target || !GUID.TryParse(entry.guid, out GUID guid) || guid == last)
                {
                    continue;
                }

                if (!targets.TryGetValue(guid, out Object target) || !ReferenceEquals(target, entry.target))
                {
                    return false;
                }

                last = guid;
                live++;
            }

            return live == targets.Count;
        }

        internal void Clear()
        {
            targets.Clear();
            guids.Clear();
        }
    }
}
