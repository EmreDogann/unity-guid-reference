using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Reads files into an index on other threads, so that the main thread only has to wait when it needs the
    ///     result.
    /// </summary>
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
                QueueFile(path);
            }
        }

        /// <summary>Gets the progress of the scan as a value from 0 to 1.</summary>
        internal float Progress => Math.Max(0, 1 - _unread.Count / (float)Math.Max(1, _files.Count));

        /// <summary>Checks whether <see cref="WaitAndUpdateIndex" /> would return without waiting.</summary>
        internal bool IsDone => _threads.Count > 0 && _threads.TrueForAll(thread => thread.IsCompleted);

        private void QueueFile(string path)
        {
            if (!_files.TryGetValue(path, out ScannedFile file))
            {
                file = new ScannedFile(path, Index.Files.TryGetValue(path, out FileGuids known) ? known : null);
                _files.Add(path, file);
            }

            _unread.Enqueue(file);
        }

        internal void EnsureThreadCount(int count)
        {
            while (_threads.Count < count)
            {
                _threads.Add(Task.Run(ReadQueuedFiles));
            }
        }

        private void ReadQueuedFiles()
        {
            while (!_stopped && _unread.TryDequeue(out ScannedFile file))
            {
                file.ReadIfChanged();
            }
        }

        /// <summary>
        ///     Queues files that Unity imported during the scan. Files that the scan has already read are only read
        ///     again if they changed since then.
        /// </summary>
        internal void QueueChangedFiles(string[] changed, string[] removed)
        {
            foreach (string path in removed)
            {
                _files.Remove(path);
            }

            foreach (string path in changed)
            {
                QueueFile(path);
            }

            // The running threads may be about to finish because the queue was empty, so another thread is started for
            // the new files.
            if (_threads.Count > 0)
            {
                _threads.Add(Task.Run(ReadQueuedFiles));
            }
        }

        /// <summary>
        ///     Reads the remaining files on more threads, waits for them, and adds the results to the index. Returns
        ///     whether the index changed.
        /// </summary>
        internal bool WaitAndUpdateIndex()
        {
            EnsureThreadCount(Math.Min(MaxThreads, _unread.Count));
            WaitWithProgressBar();

            bool updated = false;
            foreach (KeyValuePair<string, ScannedFile> file in _files)
            {
                updated |= Index.SetFile(file.Key, file.Value.Guids);
            }

            return updated;
        }

        private void WaitWithProgressBar()
        {
            const int millisecondsBeforeProgressBar = 200;
            Task[] threads = _threads.ToArray();
            bool isShown = false;
            try
            {
                while (!Task.WaitAll(threads, millisecondsBeforeProgressBar))
                {
                    isShown = true;
                    EditorUtility.DisplayProgressBar("Cross Scene References", "Looking for references in the project's files", Progress);
                }
            }
            finally
            {
                // The progress bar is only cleared if it was shown here, because Unity may be showing one of its own.
                if (isShown)
                {
                    EditorUtility.ClearProgressBar();
                }
            }
        }

        /// <summary>
        ///     Stops without reading the remaining files, and waits until the threads have closed the files that they
        ///     were reading.
        /// </summary>
        internal void CancelAndWait()
        {
            _stopped = true;
            Task.WaitAll(_threads.ToArray());
        }

        private sealed class ScannedFile
        {
            private readonly string _path;
            private readonly string _filePath;

            // This is the file's write time from just before it was read, so that a change during the read is noticed.
            private DateTime _written;

            /// <param name="known">The result of an earlier read, which is kept if the file can't be read now.</param>
            internal ScannedFile(string path, FileGuids known)
            {
                _path = path;
                Guids = known;

                // Only files in packages have a path on disk that differs from their asset path. It isn't looked up for
                // the other files, because that is slow.
                _filePath = path.StartsWith("Packages/", StringComparison.Ordinal) ? FileUtil.GetPhysicalPath(path) : path;
            }

            /// <summary>This is null if the file doesn't exist.</summary>
            internal FileGuids Guids { get; private set; }

            internal void ReadIfChanged()
            {
                // The same file can be in the queue twice, so two threads may try to read it at the same time.
                lock (this)
                {
                    try
                    {
                        DateTime written = File.GetLastWriteTimeUtc(_filePath);
                        if (written != _written)
                        {
                            _written = default;
                            Guids = GuidFileReader.ReadGuids(_filePath);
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

                        Debug.LogWarning($"[Cross Scene References] Couldn't read '{_path}', so new references in it may not resolve: {exception.Message}");
                    }
                }
            }
        }
    }
}
