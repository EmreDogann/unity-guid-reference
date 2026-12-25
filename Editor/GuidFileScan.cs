using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>Reads files into an index on other threads, while the main thread goes on or waits.</summary>
    internal sealed class GuidFileScan
    {
        private const int MaxThreads = 8;

        internal readonly GuidReferenceIndex Index;
        private readonly Dictionary<string, ScannedFile> _files = new Dictionary<string, ScannedFile>(StringComparer.Ordinal);
        private readonly ConcurrentQueue<ScannedFile> _unread = new ConcurrentQueue<ScannedFile>();
        private readonly List<Task> _threads = new List<Task>();
        private volatile bool _stopped;

        internal GuidFileScan(GuidReferenceIndex index, IEnumerable<string> paths)
        {
            Index = index;
            foreach (string path in paths)
            {
                Add(path);
            }
        }

        /// <summary>From 0 to 1.</summary>
        internal float Progress => Math.Max(0, 1 - _unread.Count / (float)Math.Max(1, _files.Count));

        /// <summary>Whether <see cref="Finish" /> has nothing left to wait for.</summary>
        internal bool IsDone => _threads.Count > 0 && _threads.TrueForAll(thread => thread.IsCompleted);

        private void Add(string path)
        {
            if (!_files.TryGetValue(path, out ScannedFile file))
            {
                file = new ScannedFile(path, Index.Files.TryGetValue(path, out FileGuids known) ? known : null);
                _files.Add(path, file);
            }

            _unread.Enqueue(file);
        }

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
            while (!_stopped && _unread.TryDequeue(out ScannedFile file))
            {
                file.Read();
            }
        }

        /// <summary>Follows an import. The changed files are read again, unless they're still as the scan read them.</summary>
        internal void ReadAgain(string[] changed, string[] removed)
        {
            foreach (string path in removed)
            {
                _files.Remove(path);
            }

            foreach (string path in changed)
            {
                Add(path);
            }

            // One more, because the others may just be ending.
            if (_threads.Count > 0)
            {
                _threads.Add(Task.Run(ReadFiles));
            }
        }

        /// <summary>Waits for the files that are left, on more threads, and adds all of them to the index.</summary>
        /// <returns>Whether the index changed.</returns>
        internal bool Finish()
        {
            UseThreads(Math.Min(MaxThreads, _unread.Count));
            Wait();

            bool updated = false;
            foreach (KeyValuePair<string, ScannedFile> file in _files)
            {
                updated |= Index.Set(file.Key, file.Value.Guids);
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

        private sealed class ScannedFile
        {
            private readonly string _path;
            private readonly string _filePath;

            // From just before it was read, so that a change in the meantime is noticed.
            private DateTime _written;

            /// <param name="known">What it held before, which stays if it can't be read.</param>
            internal ScannedFile(string path, FileGuids known)
            {
                _path = path;
                Guids = known;

                // Only a package's files aren't at their asset path, and asking for all of them is slow.
                _filePath = path.StartsWith("Packages/", StringComparison.Ordinal) ? FileUtil.GetPhysicalPath(path) : path;
            }

            /// <summary>Null if the file is gone.</summary>
            internal FileGuids Guids { get; private set; }

            /// <summary>Reads the file if it changed since the last time. On any thread.</summary>
            internal void Read()
            {
                // It can be in the queue twice.
                lock (this)
                {
                    try
                    {
                        DateTime written = File.GetLastWriteTimeUtc(_filePath);
                        if (written != _written)
                        {
                            _written = default;
                            Guids = GuidFileReader.Read(_filePath);
                            _written = written;
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        if (!File.Exists(_filePath))
                        {
                            Guids = null;
                            return;
                        }

                        Debug.LogWarning($"[GuidReference] Couldn't read '{_path}', so new references in it may not resolve: {exception.Message}");
                    }
                }
            }
        }
    }
}
