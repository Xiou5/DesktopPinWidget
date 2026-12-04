using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace DesktopPinWidget.Services
{
    public class FolderImageProvider : IDisposable
    {
        private static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif"
        };

        private const double AspectRatioTolerance = 1.45;

        private readonly object _lock = new object();
        private readonly Random _rng = new Random();
        private readonly List<string> _allFiles = new List<string>();
        private readonly List<string> _activeFiles = new List<string>();
        private readonly HashSet<string> _activeFileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _shuffleBag = new List<string>();
        private readonly List<string> _history = new List<string>();
        private readonly Dictionary<string, double> _aspectCache = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        private int _historyIndex = -1;
        private int _filterGeneration;
        private bool _isFiltering;
        private FileSystemWatcher _watcher;
        private Timer _debounceTimer;
        private string _folderPath = string.Empty;
        private bool _includeSubfolders;
        private bool _filterByAspectRatio;
        private double _targetAspectRatio = 1.0;

        public event Action FilesChanged;

        public string FolderPath { get { return _folderPath; } }
        public bool IncludeSubfolders { get { return _includeSubfolders; } }
        public bool FilterByAspectRatio { get { return _filterByAspectRatio; } }

        public bool IsFiltering
        {
            get
            {
                lock (_lock) { return _isFiltering; }
            }
        }

        public int TotalCount
        {
            get
            {
                lock (_lock) { return _allFiles.Count; }
            }
        }

        public int ActiveCount
        {
            get
            {
                lock (_lock) { return _activeFiles.Count; }
            }
        }

        public string CurrentFile
        {
            get
            {
                lock (_lock)
                {
                    if (_historyIndex >= 0 && _historyIndex < _history.Count)
                    {
                        return _history[_historyIndex];
                    }
                    return null;
                }
            }
        }

        public List<string> GetRecentHistory(int maxCount)
        {
            lock (_lock)
            {
                List<string> result = new List<string>();
                int start = Math.Max(0, _history.Count - maxCount);
                for (int i = _history.Count - 1; i >= start; i--)
                {
                    result.Add(_history[i]);
                }
                return result;
            }
        }

        public void SetFolder(string folderPath, bool includeSubfolders)
        {
            lock (_lock)
            {
                _folderPath = folderPath ?? string.Empty;
                _includeSubfolders = includeSubfolders;
                _history.Clear();
                _historyIndex = -1;
                _shuffleBag.Clear();
                _aspectCache.Clear();
            }

            SetupWatcher();
            ScanFiles();
        }

        /// <summary>
        /// Asynchronously applies or clears the aspect-ratio filter on a background thread
        /// so the UI thread (and Explorer desktop layer) is never blocked.
        /// </summary>
        public void SetAspectRatioFilterAsync(bool enabled, double targetAspectRatio, Action<int, int> onCompleted)
        {
            if (targetAspectRatio <= 0.05 || double.IsNaN(targetAspectRatio) || double.IsInfinity(targetAspectRatio))
            {
                targetAspectRatio = 1.0;
            }

            int gen = Interlocked.Increment(ref _filterGeneration);
            List<string> snapshot;
            Dictionary<string, double> cacheSnapshot;

            lock (_lock)
            {
                _filterByAspectRatio = enabled;
                _targetAspectRatio = targetAspectRatio;

                if (!enabled)
                {
                    _isFiltering = false;
                    _activeFiles.Clear();
                    _activeFiles.AddRange(_allFiles);
                    _activeFileSet.Clear();
                    foreach (string f in _activeFiles) _activeFileSet.Add(f);
                    int active = _activeFiles.Count;
                    int total = _allFiles.Count;
                    if (onCompleted != null) onCompleted(active, total);
                    return;
                }

                _isFiltering = true;
                _shuffleBag.Clear();
                snapshot = new List<string>(_allFiles);
                cacheSnapshot = new Dictionary<string, double>(_aspectCache, StringComparer.OrdinalIgnoreCase);
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> matched = new List<string>();
                Dictionary<string, double> localUpdates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                bool cancelled = false;

                foreach (string file in snapshot)
                {
                    if (Thread.VolatileRead(ref _filterGeneration) != gen)
                    {
                        cancelled = true;
                        break;
                    }

                    double ratio;
                    if (!cacheSnapshot.TryGetValue(file, out ratio))
                    {
                        ratio = ReadImageAspectRatioHeaderOnly(file);
                        localUpdates[file] = ratio;
                        cacheSnapshot[file] = ratio;
                    }

                    if (ratio > 0)
                    {
                        double diff = Math.Max(ratio / targetAspectRatio, targetAspectRatio / ratio);
                        if (diff <= AspectRatioTolerance)
                        {
                            matched.Add(file);
                        }
                    }
                }

                // Always persist already-parsed dimensions to cache even if superseded by a newer request
                if (localUpdates.Count > 0)
                {
                    lock (_lock)
                    {
                        foreach (KeyValuePair<string, double> kv in localUpdates)
                        {
                            _aspectCache[kv.Key] = kv.Value;
                        }
                    }
                }

                if (cancelled || Thread.VolatileRead(ref _filterGeneration) != gen)
                {
                    return;
                }

                int activeCount;
                int totalCount;
                lock (_lock)
                {
                    if (!_filterByAspectRatio)
                    {
                        _isFiltering = false;
                        return;
                    }

                    _activeFiles.Clear();
                    _activeFiles.AddRange(matched);
                    _activeFileSet.Clear();
                    foreach (string f in _activeFiles) _activeFileSet.Add(f);
                    _shuffleBag.RemoveAll(f => !_activeFileSet.Contains(f));
                    _isFiltering = false;

                    activeCount = _activeFiles.Count;
                    totalCount = _allFiles.Count;
                }

                if (onCompleted != null)
                {
                    onCompleted(activeCount, totalCount);
                }
            });
        }

        public bool DoesFileMatchCurrentFilter(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            lock (_lock)
            {
                if (!_filterByAspectRatio) return true;
                double ratio;
                if (!_aspectCache.TryGetValue(filePath, out ratio))
                {
                    ratio = ReadImageAspectRatioHeaderOnly(filePath);
                    _aspectCache[filePath] = ratio;
                }
                if (ratio <= 0) return false;
                double diff = Math.Max(ratio / _targetAspectRatio, _targetAspectRatio / ratio);
                return diff <= AspectRatioTolerance;
            }
        }

        /// <summary>
        /// Quickly picks one valid random image (respecting aspect-ratio filter if enabled)
        /// by sampling candidates on demand without waiting for a full-folder scan.
        /// </summary>
        public string PickQuickInitialImage(bool filterByRatio, double targetAspectRatio, string avoidPath)
        {
            if (targetAspectRatio <= 0.05 || double.IsNaN(targetAspectRatio) || double.IsInfinity(targetAspectRatio))
            {
                targetAspectRatio = 1.0;
            }

            lock (_lock)
            {
                if (_allFiles.Count == 0) return null;

                if (!filterByRatio)
                {
                    return NextRandom();
                }

                int count = _allFiles.Count;
                int startIdx = _rng.Next(count);
                int maxChecks = Math.Min(count, 120);

                for (int step = 0; step < maxChecks; step++)
                {
                    string candidate = _allFiles[(startIdx + step) % count];
                    if (count > 1 && !string.IsNullOrEmpty(avoidPath) &&
                        string.Equals(candidate, avoidPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!File.Exists(candidate)) continue;

                    double ratio;
                    if (!_aspectCache.TryGetValue(candidate, out ratio))
                    {
                        ratio = ReadImageAspectRatioHeaderOnly(candidate);
                        _aspectCache[candidate] = ratio;
                    }

                    if (ratio > 0)
                    {
                        double diff = Math.Max(ratio / targetAspectRatio, targetAspectRatio / ratio);
                        if (diff <= AspectRatioTolerance)
                        {
                            PushHistoryLocked(candidate);
                            return candidate;
                        }
                    }
                }

                return null;
            }
        }

        public string NextRandom()
        {
            lock (_lock)
            {
                if (_historyIndex >= 0 && _historyIndex < _history.Count - 1)
                {
                    int nextIdx = _historyIndex + 1;
                    string candidate = _history[nextIdx];
                    if (File.Exists(candidate) && (!_filterByAspectRatio || _activeFileSet.Contains(candidate)))
                    {
                        _historyIndex = nextIdx;
                        return candidate;
                    }
                }

                if (_activeFiles.Count == 0)
                {
                    return null;
                }

                string current = CurrentFile;
                if (_shuffleBag.Count == 0)
                {
                    RefillShuffleBagLocked(current);
                }

                while (_shuffleBag.Count > 0)
                {
                    int lastIdx = _shuffleBag.Count - 1;
                    string next = _shuffleBag[lastIdx];
                    _shuffleBag.RemoveAt(lastIdx);

                    if (!File.Exists(next))
                    {
                        continue;
                    }

                    if (_filterByAspectRatio && _isFiltering)
                    {
                        double ratio;
                        if (!_aspectCache.TryGetValue(next, out ratio))
                        {
                            ratio = ReadImageAspectRatioHeaderOnly(next);
                            _aspectCache[next] = ratio;
                        }
                        if (ratio <= 0 || Math.Max(ratio / _targetAspectRatio, _targetAspectRatio / ratio) > AspectRatioTolerance)
                        {
                            continue;
                        }
                    }

                    PushHistoryLocked(next);
                    return next;
                }

                return null;
            }
        }

        public string Previous()
        {
            lock (_lock)
            {
                while (_historyIndex > 0)
                {
                    _historyIndex--;
                    string prev = _history[_historyIndex];
                    if (File.Exists(prev))
                    {
                        return prev;
                    }
                }
                return CurrentFile;
            }
        }

        public string JumpToFile(string filePath)
        {
            lock (_lock)
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return CurrentFile;
                }
                PushHistoryLocked(filePath);
                return filePath;
            }
        }

        private void PushHistoryLocked(string filePath)
        {
            if (_historyIndex >= 0 && _historyIndex < _history.Count - 1)
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            }
            _history.Add(filePath);
            if (_history.Count > 50)
            {
                _history.RemoveAt(0);
            }
            _historyIndex = _history.Count - 1;
        }

        private void RefillShuffleBagLocked(string avoidFirst)
        {
            _shuffleBag.Clear();
            _shuffleBag.AddRange(_activeFiles);

            for (int i = _shuffleBag.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                string tmp = _shuffleBag[i];
                _shuffleBag[i] = _shuffleBag[j];
                _shuffleBag[j] = tmp;
            }

            if (_shuffleBag.Count > 1 && !string.IsNullOrEmpty(avoidFirst))
            {
                int topIdx = _shuffleBag.Count - 1;
                if (string.Equals(_shuffleBag[topIdx], avoidFirst, StringComparison.OrdinalIgnoreCase))
                {
                    string tmp = _shuffleBag[0];
                    _shuffleBag[0] = _shuffleBag[topIdx];
                    _shuffleBag[topIdx] = tmp;
                }
            }
        }

        /// <summary>
        /// Pure-binary ultra-fast image header reader (PNG, GIF, BMP, WebP, JPEG).
        /// Reads only header bytes with zero GDI+/WIC overhead and zero pixel decoding.
        /// </summary>
        private static double ReadImageAspectRatioHeaderOnly(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] h = new byte[32];
                    int read = fs.Read(h, 0, h.Length);
                    if (read < 10) return -1.0;

                    // 1. PNG: 89 50 4E 47 0D 0A 1A 0A, IHDR width at [16..19], height at [20..23] (big-endian)
                    if (read >= 24 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47)
                    {
                        int w = (h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19];
                        int ht = (h[20] << 24) | (h[21] << 16) | (h[22] << 8) | h[23];
                        return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                    }

                    // 2. GIF: "GIF87a" / "GIF89a", width at [6..7], height at [8..9] (little-endian)
                    if (h[0] == 0x47 && h[1] == 0x49 && h[2] == 0x46)
                    {
                        int w = h[6] | (h[7] << 8);
                        int ht = h[8] | (h[9] << 8);
                        return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                    }

                    // 3. BMP: "BM", width at [18..21], height at [22..25] (little-endian)
                    if (read >= 26 && h[0] == 0x42 && h[1] == 0x4D)
                    {
                        int w = Math.Abs(BitConverter.ToInt32(h, 18));
                        int ht = Math.Abs(BitConverter.ToInt32(h, 22));
                        return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                    }

                    // 4. WebP: "RIFF"...."WEBP"
                    if (read >= 30 && h[0] == 0x52 && h[1] == 0x49 && h[2] == 0x46 && h[3] == 0x46 &&
                        h[8] == 0x57 && h[9] == 0x45 && h[10] == 0x42 && h[11] == 0x50)
                    {
                        // VP8X (extended)
                        if (h[12] == 0x56 && h[13] == 0x50 && h[14] == 0x38 && h[15] == 0x58)
                        {
                            int w = 1 + (h[24] | (h[25] << 8) | (h[26] << 16));
                            int ht = 1 + (h[27] | (h[28] << 8) | (h[29] << 16));
                            return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                        }
                        // VP8L (lossless)
                        if (h[12] == 0x56 && h[13] == 0x50 && h[14] == 0x38 && h[15] == 0x4C && h[20] == 0x2F)
                        {
                            uint bits = (uint)(h[21] | (h[22] << 8) | (h[23] << 16) | (h[24] << 24));
                            int w = (int)((bits & 0x3FFF) + 1);
                            int ht = (int)(((bits >> 14) & 0x3FFF) + 1);
                            return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                        }
                        // VP8 (lossy)
                        if (h[12] == 0x56 && h[13] == 0x50 && h[14] == 0x38 && h[15] == 0x20)
                        {
                            int w = (h[26] | (h[27] << 8)) & 0x3FFF;
                            int ht = (h[28] | (h[29] << 8)) & 0x3FFF;
                            return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                        }
                    }

                    // 5. JPEG: FF D8 -> scan SOF0..SOF3 / SOF5..SOF7 / SOF9..SOF11 / SOF13..SOF15
                    if (h[0] == 0xFF && h[1] == 0xD8)
                    {
                        fs.Position = 2;
                        int maxSegments = 64;
                        while (maxSegments-- > 0)
                        {
                            int b = fs.ReadByte();
                            if (b < 0) break;
                            if (b != 0xFF) continue;

                            int marker = fs.ReadByte();
                            while (marker == 0xFF) marker = fs.ReadByte();
                            if (marker < 0 || marker == 0xD9 || marker == 0xDA) break;

                            int lenHi = fs.ReadByte();
                            int lenLo = fs.ReadByte();
                            if (lenHi < 0 || lenLo < 0) break;
                            int segLen = (lenHi << 8) | lenLo;
                            if (segLen < 2) break;

                            bool isSof = (marker >= 0xC0 && marker <= 0xC3) ||
                                         (marker >= 0xC5 && marker <= 0xC7) ||
                                         (marker >= 0xC9 && marker <= 0xCB) ||
                                         (marker >= 0xCD && marker <= 0xCF);
                            if (isSof)
                            {
                                byte[] sof = new byte[5];
                                if (fs.Read(sof, 0, 5) == 5)
                                {
                                    int ht = (sof[1] << 8) | sof[2];
                                    int w = (sof[3] << 8) | sof[4];
                                    return (w > 0 && ht > 0) ? ((double)w / ht) : -1.0;
                                }
                                break;
                            }
                            else
                            {
                                fs.Seek(segLen - 2, SeekOrigin.Current);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return -1.0;
        }

        private void ScanFiles()
        {
            List<string> found = new List<string>();
            if (!string.IsNullOrEmpty(_folderPath) && Directory.Exists(_folderPath))
            {
                try
                {
                    SearchOption opt = _includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                    foreach (string file in Directory.EnumerateFiles(_folderPath, "*.*", opt))
                    {
                        string ext = Path.GetExtension(file);
                        if (!string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext))
                        {
                            found.Add(file);
                        }
                    }
                }
                catch
                {
                }
            }

            lock (_lock)
            {
                _allFiles.Clear();
                _allFiles.AddRange(found);

                // Prune deleted files from aspect ratio cache to prevent unbounded growth
                if (_aspectCache.Count > _allFiles.Count + 64)
                {
                    HashSet<string> existing = new HashSet<string>(_allFiles, StringComparer.OrdinalIgnoreCase);
                    List<string> staleKeys = new List<string>();
                    foreach (string k in _aspectCache.Keys)
                    {
                        if (!existing.Contains(k)) staleKeys.Add(k);
                    }
                    foreach (string k in staleKeys) _aspectCache.Remove(k);
                }

                if (!_filterByAspectRatio)
                {
                    _activeFiles.Clear();
                    _activeFiles.AddRange(_allFiles);
                    _activeFileSet.Clear();
                    foreach (string f in _activeFiles) _activeFileSet.Add(f);
                    _shuffleBag.RemoveAll(f => !_activeFileSet.Contains(f));
                }
            }
        }

        private void SetupWatcher()
        {
            DisposeWatcher();
            if (string.IsNullOrEmpty(_folderPath) || !Directory.Exists(_folderPath))
            {
                return;
            }

            try
            {
                _watcher = new FileSystemWatcher(_folderPath);
                _watcher.IncludeSubdirectories = _includeSubfolders;
                _watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName;
                _watcher.Created += OnFileSystemChanged;
                _watcher.Deleted += OnFileSystemChanged;
                _watcher.Renamed += OnFileSystemChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                DisposeWatcher();
            }
        }

        private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
        {
            if (_debounceTimer == null)
            {
                _debounceTimer = new Timer(OnDebounceElapsed, null, 600, Timeout.Infinite);
            }
            else
            {
                _debounceTimer.Change(600, Timeout.Infinite);
            }
        }

        private void OnDebounceElapsed(object state)
        {
            ScanFiles();
            Action handler = FilesChanged;
            if (handler != null)
            {
                handler();
            }
        }

        private void DisposeWatcher()
        {
            if (_watcher != null)
            {
                try
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Dispose();
                }
                catch { }
                _watcher = null;
            }
            if (_debounceTimer != null)
            {
                try { _debounceTimer.Dispose(); } catch { }
                _debounceTimer = null;
            }
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _filterGeneration);
            DisposeWatcher();
        }
    }
}
