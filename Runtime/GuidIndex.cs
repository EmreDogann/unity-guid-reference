using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference
{
    /// <summary>Maps GUIDs to their targets and targets to their GUIDs.</summary>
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
        ///     Rebuilds the index and returns how many entries have no valid GUID. Entries without a live target are
        ///     left out, and a GUID that is listed twice keeps its first live target.
        /// </summary>
        internal int RebuildFrom(IReadOnlyList<GuidRegistry.Entry> entries)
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

        internal bool TryGetTarget(GUID guid, out Object target)
        {
            return targets.TryGetValue(guid, out target);
        }

        internal List<GUID> GetGuidsForEntity(EntityId id)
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

        internal void AddOrReplace(GUID guid, Object target)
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

        internal int RemoveDestroyedTargets()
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
        ///     Checks whether <see cref="RebuildFrom" /> would produce the same index, without building it. This relies
        ///     on the entries being sorted by GUID, so that entries with the same GUID are next to each other.
        /// </summary>
        internal bool MatchesEntries(List<GuidRegistry.Entry> entries)
        {
            int live = 0;
            GUID last = default;
            foreach (GuidRegistry.Entry entry in entries)
            {
                // These are the entries that the index leaves out, because they have no live target or valid GUID, or
                // repeat a GUID.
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
