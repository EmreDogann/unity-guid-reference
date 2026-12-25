using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>Reads files into an index on other threads, while the main thread goes on or waits.</summary>
    internal sealed class GuidFileScan
    {
        private const int MaxThreads = 8;

        internal readonly GuidReferenceIndex Index;
        private readonly string[] _paths;
        private readonly string[] _filePaths;
        private readonly FileGuids[] _files;
        private readonly List<Task> _threads = new List<Task>();

        // Imported since the start, so maybe after the scan read them.
        private readonly HashSet<string> _changed = new HashSet<string>();
        private readonly HashSet<string> _removed = new HashSet<string>();
        private int _next;
        private volatile bool _stopped;

        internal GuidFileScan(GuidReferenceIndex index, IEnumerable<string> paths)
        {
            Index = index;
            _paths = paths.ToArray();

            // Only a package's files aren't at their asset path, and asking for all of them is slow.
            _filePaths = _paths.Select(path => path.StartsWith("Packages/", StringComparison.Ordinal) ? FileUtil.GetPhysicalPath(path) : path).ToArray();
            _files = new FileGuids[_paths.Length];
        }

        /// <summary>From 0 to 1.</summary>
        internal float Progress => Math.Min(1, _next / (float)Math.Max(1, _paths.Length));

        /// <summary>Whether <see cref="Finish" /> has nothing left to wait for.</summary>
        internal bool IsDone => _threads.Count > 0 && _threads.TrueForAll(thread => thread.IsCompleted);

        /// <summary>Reads on this many threads from now on, or on as many as before if those were more.</summary>
        internal void UseThreads(int count)
        {
            while (_threads.Count < count)
            {
                _threads.Add(Task.Run(ReadFiles));
            }
        }

        private void ReadFiles()
        {
            for (int i; !_stopped && (i = Interlocked.Increment(ref _next) - 1) < _paths.Length;)
            {
                _files[i] = Index.Read(_paths[i], _filePaths[i]);
            }
        }

        /// <summary>Has these files looked at again at the end.</summary>
        internal void ReadAgain(string[] changed, string[] removed)
        {
            _changed.ExceptWith(removed);
            _changed.UnionWith(changed);
            _removed.UnionWith(removed);
        }

        /// <summary>Waits for the files that are left, on more threads, and adds all of them to the index.</summary>
        /// <returns>Whether the index changed.</returns>
        internal bool Finish()
        {
            UseThreads(Math.Min(MaxThreads, _paths.Length - _next));
            Wait();

            bool updated = false;
            for (int i = 0; i < _paths.Length; i++)
            {
                updated |= Index.Set(_paths[i], _files[i]);
            }

            if (_changed.Count > 0 || _removed.Count > 0)
            {
                updated |= Index.Update(_changed, _removed);
            }

            return updated;
        }

        private void Wait()
        {
            const int patience = 200;
            Task[] threads = _threads.ToArray();
            bool isShown = false;
            try
            {
                while (!Task.WaitAll(threads, patience))
                {
                    isShown = true;
                    EditorUtility.DisplayProgressBar("GUID References", "Looking for references in the project's files", Progress);
                }
            }
            finally
            {
                // It could be Unity's own.
                if (isShown)
                {
                    EditorUtility.ClearProgressBar();
                }
            }
        }

        /// <summary>Gives up, and waits until no file is open.</summary>
        internal void Stop()
        {
            _stopped = true;
            Task.WaitAll(_threads.ToArray());
        }
    }
}
