using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CpaManager
{
    public sealed class ReleaseCache
    {
        private sealed class CacheItem
        {
            public double Timestamp;
            public List<Dictionary<string, object>> Catalog;
        }

        public string DirectoryPath { get; private set; }
        private readonly object _lock = new object();
        private readonly object _fileLock = new object();
        private readonly Dictionary<string, CacheItem> _items = new Dictionary<string, CacheItem>(StringComparer.Ordinal);
        private readonly HashSet<string> _dirty = new HashSet<string>(StringComparer.Ordinal);
        private bool _ignoreOldFiles;

        public bool IsDirty { get { lock (_lock) { return _dirty.Count > 0; } } }

        public ReleaseCache(string directory)
        {
            DirectoryPath = string.IsNullOrEmpty(directory) ? null : Path.GetFullPath(directory);
        }

        public string Key(string repo, bool includePrerelease)
        {
            string suffix = includePrerelease ? ":prerelease" : "";
            return (RepositoryUtil.Normalize(repo) + suffix).ToLowerInvariant();
        }

        public string FilePathForKey(string key)
        {
            return Path.Combine(DirectoryPath, FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(key)) + ".json");
        }

        private static double UnixNow()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        public List<Dictionary<string, object>> Get(string repo, bool includePrerelease, double? maxAge)
        {
            string key;
            try { key = Key(repo, includePrerelease); }
            catch { return new List<Dictionary<string, object>>(); }

            lock (_lock)
            {
                CacheItem item;
                if (!_items.TryGetValue(key, out item))
                {
                    item = new CacheItem();
                    item.Timestamp = 0;
                    item.Catalog = new List<Dictionary<string, object>>();
                    if (!_ignoreOldFiles && !string.IsNullOrEmpty(DirectoryPath))
                    {
                        string file = FilePathForKey(key);
                        try
                        {
                            if (File.Exists(file))
                            {
                                object parsed = JsonUtil.Parse(File.ReadAllText(file, Encoding.UTF8));
                                double ts = 0;
                                List<object> rawCatalog = null;
                                Dictionary<string, object> dict = parsed as Dictionary<string, object>;
                                if (dict != null && dict.ContainsKey("catalog"))
                                {
                                    rawCatalog = JsonUtil.GetList(dict, "catalog");
                                    ts = JsonUtil.GetDouble(dict, "timestamp") ?? 0.0;
                                }
                                else if (parsed is List<object>)
                                {
                                    rawCatalog = (List<object>)parsed;
                                }
                                if (rawCatalog != null && GitHubBackend.ValidCatalog(rawCatalog, repo))
                                {
                                    List<Dictionary<string, object>> cat = new List<Dictionary<string, object>>(rawCatalog.Count);
                                    for (int i = 0; i < rawCatalog.Count; i++) cat.Add((Dictionary<string, object>)rawCatalog[i]);
                                    item.Timestamp = ts;
                                    item.Catalog = cat;
                                }
                            }
                        }
                        catch { }
                    }
                    _items[key] = item;
                }
                if (maxAge.HasValue && (UnixNow() - item.Timestamp > maxAge.Value))
                {
                    return new List<Dictionary<string, object>>();
                }
                return new List<Dictionary<string, object>>(item.Catalog);
            }
        }

        public bool Put(string repo, List<Dictionary<string, object>> catalog, bool includePrerelease, double? timestamp)
        {
            if (!GitHubBackend.ValidCatalog(catalog, repo)) return false;
            string key = Key(repo, includePrerelease);
            double ts = timestamp.HasValue ? timestamp.Value : UnixNow();
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>(catalog);
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(DirectoryPath)) _dirty.Add(key);
                CacheItem item = new CacheItem();
                item.Timestamp = ts;
                item.Catalog = copy;
                _items[key] = item;
                return true;
            }
        }

        internal List<object> PendingCatalog(string repo, bool includePrerelease)
        {
            string key;
            try { key = Key(repo, includePrerelease); }
            catch (ArgumentException) { return null; }
            lock (_lock)
            {
                return _dirty.Contains(key) ? new List<object>(_items[key].Catalog) : null;
            }
        }

        public bool Clear()
        {
            lock (_fileLock)
            lock (_lock)
            {
                _items.Clear();
                _dirty.Clear();
                _ignoreOldFiles = true;
                if (string.IsNullOrEmpty(DirectoryPath)) return true;
                string[] files;
                try { files = Directory.GetFiles(DirectoryPath, "*.json"); }
                catch (DirectoryNotFoundException) { return true; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                bool cleared = true;
                foreach (string file in files)
                {
                    try { File.Delete(file); }
                    catch (IOException) { cleared = false; }
                    catch (UnauthorizedAccessException) { cleared = false; }
                }
                return cleared;
            }
        }

        public void Flush()
        {
            if (string.IsNullOrEmpty(DirectoryPath)) return;
            lock (_fileLock)
            {
                Dictionary<string, CacheItem> pending = new Dictionary<string, CacheItem>(StringComparer.Ordinal);
                lock (_lock)
                {
                    foreach (string key in _dirty) pending.Add(key, _items[key]);
                }
                List<string> errors = new List<string>();
                foreach (KeyValuePair<string, CacheItem> entry in pending)
                {
                    Dictionary<string, object> payload = new Dictionary<string, object>(StringComparer.Ordinal);
                    payload["timestamp"] = entry.Value.Timestamp;
                    payload["catalog"] = new List<object>(entry.Value.Catalog);
                    try { FileSafety.AtomicWriteText(FilePathForKey(entry.Key), JsonUtil.Stringify(payload, false)); }
                    catch (IOException error) { errors.Add(error.Message); continue; }
                    catch (UnauthorizedAccessException error) { errors.Add(error.Message); continue; }
                    lock (_lock)
                    {
                        if (ReferenceEquals(_items[entry.Key], entry.Value)) _dirty.Remove(entry.Key);
                    }
                }
                if (errors.Count > 0) throw new IOException(string.Join("；", errors));
            }
        }
    }
}
