using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace CpaManager.Tests
{
    internal static class Assert
    {
        public static void IsTrue(bool condition, string message)
        {
            if (!condition) throw new Exception("Assertion failed (IsTrue): " + message);
        }

        public static void IsFalse(bool condition, string message)
        {
            if (condition) throw new Exception("Assertion failed (IsFalse): " + message);
        }

        public static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(string.Format(CultureInfo.InvariantCulture,
                    "Assertion failed ({0}): expected <{1}>, actual <{2}>", message, expected, actual));
            }
        }

        public static void Throws(Type exType, Action action, string message)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (exType.IsInstanceOfType(ex)) return;
                throw new Exception("Wrong exception type for " + message + ": " + ex.GetType().Name + " -> " + ex.Message);
            }
            throw new Exception("Expected exception " + exType.Name + " was not thrown: " + message);
        }
    }

    internal sealed class TempDir : IDisposable
    {
        public string Path { get; private set; }
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cpa-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    internal sealed class MiniHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private volatile bool _stop;
        public int Port { get; private set; }
        public readonly List<string> Requests = new List<string>();
        private readonly Action<string, Dictionary<string, string>, Stream> _rawHandler;

        public MiniHttpServer(Action<string, Dictionary<string, string>, Stream> rawHandler)
        {
            _rawHandler = rawHandler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Start();
        }

        private void Run()
        {
            while (!_stop)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        TcpClient c = (TcpClient)state;
                        try
                        {
                            using (c)
                            using (NetworkStream ns = c.GetStream())
                            {
                                c.ReceiveTimeout = 5000;
                                byte[] buf = new byte[8192];
                                int read = ns.Read(buf, 0, buf.Length);
                                if (read <= 0) return;
                                string reqText = Encoding.ASCII.GetString(buf, 0, read);
                                string[] lines = reqText.Replace("\r\n", "\n").Split('\n');
                                if (lines.Length == 0) return;
                                string[] parts = lines[0].Split(' ');
                                string path = parts.Length >= 2 ? parts[1] : "/";
                                Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                for (int i = 1; i < lines.Length; i++)
                                {
                                    int colon = lines[i].IndexOf(':');
                                    if (colon > 0)
                                    {
                                        headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                                    }
                                }
                                lock (Requests) { Requests.Add(path); }
                                _rawHandler(path, headers, ns);
                            }
                        }
                        catch { }
                    }, client);
                }
                catch
                {
                    if (_stop) break;
                }
            }
        }

        public static void WriteResponse(Stream s, int code, string statusText, Dictionary<string, string> headers, byte[] body)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "HTTP/1.1 {0} {1}\r\n", code, statusText);
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> kv in headers)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture, "{0}: {1}\r\n", kv.Key, kv.Value);
                }
            }
            sb.AppendFormat(CultureInfo.InvariantCulture, "Content-Length: {0}\r\n", body != null ? body.Length : 0);
            sb.Append("Connection: close\r\n\r\n");
            byte[] hdr = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(hdr, 0, hdr.Length);
            if (body != null && body.Length > 0) s.Write(body, 0, body.Length);
            s.Flush();
        }

        public void Dispose()
        {
            _stop = true;
            try { _listener.Stop(); } catch { }
            try { _thread.Join(1000); } catch { }
        }
    }

    public static class TestRunner
    {
        [STAThread]
        public static int Main(string[] args)
        {
            HttpEngine.InitializeSecurity();
            List<KeyValuePair<string, Action>> tests = new List<KeyValuePair<string, Action>>
            {
                new KeyValuePair<string, Action>("JsonAndRealSettingsParsing", TestJsonAndRealSettings),
                new KeyValuePair<string, Action>("YamlParsingAndDefaults", TestYamlParsing),
                new KeyValuePair<string, Action>("RepositoryAndSafePaths", TestRepositoryAndSafePaths),
                new KeyValuePair<string, Action>("VersionComparisonAndSorting", TestVersionsAndSort),
                new KeyValuePair<string, Action>("WindowStateAndVisibleTabs", TestWindowStateAndVisibleTabs),
                new KeyValuePair<string, Action>("DpapiAndSettingsMigration", TestDpapiAndSettingsMigration),
                new KeyValuePair<string, Action>("InstalledSoftwareMatchingAndUninstall", TestInstalledSoftware),
                new KeyValuePair<string, Action>("GitHubMirrorUrlAndFallback", TestGitHubMirror),
                new KeyValuePair<string, Action>("MultiThreadedDownloadResumeAndSha256", TestMultiThreadedDownload),
                new KeyValuePair<string, Action>("ReleaseCacheAndAssetScoring", TestReleaseCacheAndScoring),
                new KeyValuePair<string, Action>("PortableInstallBackupRollbackAndConflict", TestPortableInstallAndBackup),
                new KeyValuePair<string, Action>("InstallerReuseAndClearHistory", TestInstallerBackend),
                new KeyValuePair<string, Action>("SoftwareCatalogAndTasksQueue", TestCatalogAndTasks),
                new KeyValuePair<string, Action>("SoftwareTaskBatches", TestSoftwareTaskBatches),
                new KeyValuePair<string, Action>("SoftwareProfileLookup", TestSoftwareProfileLookup),
                new KeyValuePair<string, Action>("ThemeResourceDictionaryLoads", TestThemeLoading),
                new KeyValuePair<string, Action>("SoftwarePageProgressAndAutoSave", TestSoftwarePageProgressAndAutoSave),
                new KeyValuePair<string, Action>("ZipFallbackAndSecurity", TestZipFallbackAndSecurity),
                new KeyValuePair<string, Action>("GitHubRepoRedirectParsing", TestGitHubRepoRedirectParsing),
                new KeyValuePair<string, Action>("LogPanelTaskControlsAndCancel", TestLogPanelTaskControlsAndCancel),
                new KeyValuePair<string, Action>("PrereleaseSelectionAndComparison", TestPrereleaseSelectionAndComparison),
                new KeyValuePair<string, Action>("ReleaseSessionIsolationAndRollback", TestReleaseSessionIsolationAndRollback),
                new KeyValuePair<string, Action>("ProfileCatalogMigrationAndRestore", TestProfileCatalogMigrationAndRestore),
                new KeyValuePair<string, Action>("ProfileCacheFailureAndRecovery", TestProfileCacheFailureAndRecovery),
                new KeyValuePair<string, Action>("CoreAndBackendHardening", TestCoreAndBackendHardening)
            };

            int passed = 0;
            List<string> failures = new List<string>();
            for (int i = 0; i < tests.Count; i++)
            {
                try
                {
                    tests[i].Value();
                    Console.WriteLine("[PASS] " + tests[i].Key);
                    passed++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[FAIL] " + tests[i].Key + ": " + ex);
                    failures.Add(tests[i].Key);
                }
            }
            if (failures.Count > 0)
            {
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0} suite(s) failed ({1}/{2} passed): {3}",
                    failures.Count, passed, tests.Count, string.Join(", ", failures)));
                return 1;
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "All {0} C# test suites passed.", passed));
            return 0;
        }

        private static void TestJsonAndRealSettings()
        {
            Dictionary<string, object> obj = new Dictionary<string, object>();
            obj["中文"] = "测试值 \"引号\" \n换行";
            obj["num"] = 42L;
            obj["flag"] = true;
            string json = JsonUtil.Stringify(obj, true);
            Dictionary<string, object> roundtrip = JsonUtil.ParseDict(json);
            Assert.Equal("测试值 \"引号\" \n换行", JsonUtil.GetString(roundtrip, "中文", ""), "json utf8 roundtrip");
            Assert.Equal(42L, JsonUtil.GetLong(roundtrip, "num").Value, "json long");
            Assert.IsTrue(JsonUtil.GetBool(roundtrip, "flag", false), "json bool");

            // Read real manager-settings.json read-only if present
            string realSettings = Path.GetFullPath("manager-settings.json");
            if (File.Exists(realSettings))
            {
                Dictionary<string, object> real = JsonUtil.ParseDict(File.ReadAllText(realSettings, Encoding.UTF8));
                Assert.IsTrue(real.ContainsKey("proxy_settings"), "real settings proxy_settings");
                List<object> custom = JsonUtil.GetList(real, "custom_software");
                Assert.IsTrue(custom != null && custom.Count > 0, "real settings custom_software");
            }
        }

        private static void TestYamlParsing()
        {
            string yaml = JsonUtil.BuildDefaultCliYaml("secret-key-123");
            string host;
            int port;
            JsonUtil.ParseSimpleCliYaml(yaml, out host, out port);
            Assert.Equal("127.0.0.1", host, "default yaml host");
            Assert.Equal(8317, port, "default yaml port");

            JsonUtil.ParseSimpleCliYaml("server:\n  host: 0.0.0.0\n  port: 9090\n", out host, out port);
            Assert.Equal("0.0.0.0", host, "nested server host");
            Assert.Equal(9090, port, "nested server port");

            Assert.Throws(typeof(InvalidOperationException), delegate
            {
                string h; int p;
                JsonUtil.ParseSimpleCliYaml("host: 127.0.0.1\nport: 70000\n", out h, out p);
            }, "invalid yaml port");
        }

        private static void TestRepositoryAndSafePaths()
        {
            Assert.Equal("https://github.com/router-for-me/CLIProxyAPI",
                RepositoryUtil.Normalize(" https://github.com/router-for-me/CLIProxyAPI/releases/latest "), "repo normalize");
            Assert.Equal("https://github.com/foo/bar",
                RepositoryUtil.Normalize("https://github.com/foo/bar.git"), "repo .git strip");
            Assert.Throws(typeof(ArgumentException), delegate { RepositoryUtil.Normalize("http://github.com/a/b"); }, "http rejected");
            Assert.Throws(typeof(ArgumentException), delegate { FileSafety.SafeRelative("../evil.exe"); }, "traversal rejected");
            Assert.Throws(typeof(ArgumentException), delegate { FileSafety.SafeRelative("CON.txt"); }, "reserved name rejected");
            Assert.Equal("sub/app.exe", FileSafety.SafeRelative(@"sub\app.exe"), "safe relative");
        }

        private static void TestVersionsAndSort()
        {
            Assert.IsTrue(VersionUtil.HasUpdate("1.5.14", "v1.5.22"), "semver update");
            Assert.IsFalse(VersionUtil.HasUpdate("1.5.22", "v1.5.22"), "semver equal");
            Assert.IsTrue(VersionUtil.InstalledUpdateAvailable("0.101.2362.0", "v0.102.0.0"), "four-part update");
            Assert.IsTrue(VersionUtil.InstalledUpdateAvailable("0.38.0", "note-gen-v0.38.1"), "prefixed update");
            Assert.IsFalse(VersionUtil.InstalledUpdateAvailable("0.6.68-beta.20261107.4", "v0.6.68"), "dated beta equals release");
            Assert.IsTrue(VersionUtil.InstalledUpdateAvailable("0.6.68-beta.20261107.4", "v0.6.69"), "dated beta updates to next");
            Assert.IsTrue(VersionUtil.InstalledVersionGe("1.26.10-rolling-678", "1.26.9"), "rolling ge");

            Assert.IsTrue(VersionUtil.CompareTableCell("Tool 2", "Tool 10", "name") < 0, "natural order");
            Assert.IsTrue(VersionUtil.CompareTableCell("900 KB", "5 MB", "size") < 0, "size order");
        }

        private static void TestWindowStateAndVisibleTabs()
        {
            Dictionary<string, object> restored = WindowStateUtil.RestoreWindowState(null, 0, 0, 1920, 1040);
            Assert.Equal(940L, JsonUtil.GetLong(restored, "width").Value, "default width");
            Assert.Equal(820L, JsonUtil.GetLong(restored, "height").Value, "default height");

            List<string> tabs = AppConfig.ParseVisibleTabs(new List<object> { "package", "unknown", "cli", "cli" });
            Assert.Equal(2, tabs.Count, "visible tabs count");
            Assert.Equal("cli", tabs[0], "visible tab order 0");
            Assert.Equal("package", tabs[1], "visible tab order 1");
        }

        private static void TestDpapiAndSettingsMigration()
        {
            using (TempDir td = new TempDir())
            {
                string datPath = Path.Combine(td.Path, SettingsStore.LegacySettingsFilename);
                string jsonPath = Path.Combine(td.Path, SettingsStore.SettingsFilename);
                Dictionary<string, object> legacyObj = new Dictionary<string, object>();
                legacyObj["include_prerelease"] = true;
                byte[] plain = Encoding.UTF8.GetBytes(JsonUtil.Stringify(legacyObj, false));
                byte[] cipher = DpapiHelper.Protect(plain);
                byte[] full = new byte[SettingsStore.Magic.Length + cipher.Length];
                Array.Copy(SettingsStore.Magic, 0, full, 0, SettingsStore.Magic.Length);
                Array.Copy(cipher, 0, full, SettingsStore.Magic.Length, cipher.Length);
                File.WriteAllBytes(datPath, full);

                Dictionary<string, object> migrated = SettingsStore.ReadSettings(jsonPath, true, datPath, null);
                Assert.IsTrue(JsonUtil.GetBool(migrated, "include_prerelease", false), "dpapi decrypted");
                Assert.IsTrue(File.Exists(jsonPath), "migrated json created");
                Assert.IsFalse(File.Exists(datPath), "legacy dat removed");

                // Corrupt dat triggers backup + reset
                File.Delete(jsonPath);
                byte[] bad = new byte[SettingsStore.Magic.Length + 8];
                Array.Copy(SettingsStore.Magic, 0, bad, 0, SettingsStore.Magic.Length);
                File.WriteAllBytes(datPath, bad);
                string backedUp = null;
                Dictionary<string, object> resetRes = SettingsStore.ReadSettings(jsonPath, true, datPath, delegate(string b) { backedUp = b; });
                Assert.Equal(0, resetRes.Count, "corrupt dat reset empty");
                Assert.IsTrue(!string.IsNullOrEmpty(backedUp) && File.Exists(backedUp), "corrupt dat backed up");
            }
        }

        private static void TestInstalledSoftware()
        {
            Dictionary<string, object> profile = new Dictionary<string, object>();
            profile["name"] = "PowerToys";
            profile["repository"] = "https://github.com/microsoft/PowerToys";
            InstalledRecord r1 = new InstalledRecord { Id = "HKCU:256:PT", Name = "PowerToys (Preview)", Version = "0.101.0", Publisher = "Microsoft" };
            InstalledRecord r2 = new InstalledRecord { Id = "HKCU:256:Helper", Name = "PowerToys Helper", Version = "1.0" };
            Assert.Equal(r1, InstalledSoftware.MatchInstalled(profile, new List<InstalledRecord> { r1 }), "unique match");
            Assert.Equal((InstalledRecord)null, InstalledSoftware.MatchInstalled(profile, new List<InstalledRecord> { r2 }), "non-fuzzy");
            Assert.Equal((InstalledRecord)null, InstalledSoftware.MatchInstalled(profile, new List<InstalledRecord> { r1, new InstalledRecord { Id = "HKLM:256:PT", Name = "PowerToys" } }), "ambiguous");

            string exe, args;
            InstalledSoftware.UninstallCommand("\"C:\\Program Files\\Tool\\uninstall.exe\" /user", out exe, out args);
            Assert.Equal(@"C:\Program Files\Tool\uninstall.exe", exe, "quoted uninstall exe");
            Assert.Equal("/user", args, "uninstall args");

            InstalledSoftware.UninstallCommand(@"MsiExec.exe /I{123} /passive", out exe, out args);
            Assert.Equal("MsiExec.exe", exe, "msiexec exe");
            Assert.Equal("/X{123} /passive", args, "msiexec /I -> /X");
        }

        private static void TestGitHubMirror()
        {
            string prefix = "https://mirror.example/prefix/";
            Assert.Equal(prefix + "https://github.com/o/r/releases/download/v1/a.zip",
                GitHubMirrorUtil.MirrorUrl("https://github.com/o/r/releases/download/v1/a.zip", prefix), "mirror download url");
            Assert.Equal("https://api.github.com/repos/o/r/releases",
                GitHubMirrorUtil.MirrorUrl("https://api.github.com/repos/o/r/releases", prefix), "api not mirrored");
            Assert.Equal("https://host.example/path/", GitHubMirrorUtil.NormalizeMirror(" https://host.example/path/// "), "mirror normalize");
            Assert.Throws(typeof(ArgumentException), delegate { GitHubMirrorUtil.NormalizeMirror("https://user:pass@host/"); }, "mirror userinfo rejected");

            string safe = GitHubMirrorUtil.SafeUrl("https://user:secret@example.com/a.zip?token=topsecret");
            Assert.IsFalse(safe.Contains("secret"), "secret hidden");
            Assert.IsTrue(safe.Contains("?[已隐藏参数]"), "query masked");

            int calls = 0;
            List<string> logs = new List<string>();
            string res = GitHubMirrorUtil.DownloadFallback<string>(
                new NetworkRoute("http://127.0.0.1:7890", "https://mirror.example/", false, null),
                delegate(double? p, string txt) { logs.Add(txt); },
                delegate(NetworkRoute r)
                {
                    calls++;
                    if (!string.IsNullOrEmpty(r.GitHubMirror))
                    {
                        throw new HttpStatusException(r.GitHubMirror + "https://github.com/o/r/releases/download/v1/a.zip", 403, "Forbidden");
                    }
                    return "ok";
                });
            Assert.Equal("ok", res, "mirror fallback succeeded");
            Assert.Equal(2, calls, "fallback retried once");
        }

        private static void TestMultiThreadedDownload()
        {
            byte[] payload = new byte[2 * 1024 * 1024 + 12345];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);
            string expectedSha = FileSafety.Sha256Hex(payload);

            using (MiniHttpServer srv = new MiniHttpServer(delegate(string path, Dictionary<string, string> headers, Stream s)
            {
                string range;
                if (headers.TryGetValue("Range", out range) && range.StartsWith("bytes=", StringComparison.Ordinal))
                {
                    string[] parts = range.Substring(6).Split('-');
                    long start = long.Parse(parts[0], CultureInfo.InvariantCulture);
                    long end = long.Parse(parts[1], CultureInfo.InvariantCulture);
                    int len = (int)(end - start + 1);
                    byte[] slice = new byte[len];
                    Array.Copy(payload, (int)start, slice, 0, len);
                    Dictionary<string, string> h = new Dictionary<string, string>();
                    h["Content-Range"] = string.Format(CultureInfo.InvariantCulture, "bytes {0}-{1}/{2}", start, end, payload.Length);
                    h["ETag"] = "\"v1\"";
                    MiniHttpServer.WriteResponse(s, 206, "Partial Content", h, slice);
                }
                else
                {
                    Dictionary<string, string> h = new Dictionary<string, string>();
                    h["ETag"] = "\"v1\"";
                    MiniHttpServer.WriteResponse(s, 200, "OK", h, payload);
                }
            }))
            using (TempDir td = new TempDir())
            {
                string dest = Path.Combine(td.Path, "out.bin");
                string cacheRoot = Path.Combine(td.Path, "cache");
                string url = string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/app.zip", srv.Port);
                List<string> msgs = new List<string>();
                using (DownloadControl ctrl = new DownloadControl())
                {
                    List<DownloadProgress> transfers = new List<DownloadProgress>();
                    ctrl.TransferProgress = transfers.Add;
                    string actualSha = DownloadEngine.Fetch(url, dest, delegate(double? p, string m) { msgs.Add(m); },
                        new NetworkRoute("", "", false, null), ctrl, cacheRoot, "id1", 2);
                    Assert.Equal(expectedSha, actualSha, "multithread sha256 match");
                    Assert.Equal(payload.Length, (int)new FileInfo(dest).Length, "downloaded length");
                    Assert.Equal("0%", transfers[0].Label, "download starts at zero");
                    Assert.Equal((long)payload.Length, transfers[transfers.Count - 2].Received, "all ranges counted");
                    Assert.Equal("100%", transfers[transfers.Count - 2].Label, "transfer completes before verification");
                    Assert.IsTrue(transfers[transfers.Count - 1] == null, "clear transfer after download");
                    Assert.IsTrue(new DownloadProgress(123, 0).Indeterminate, "unknown length has no percentage");
                }
            }
        }

        private static void TestReleaseCacheAndScoring()
        {
            using (TempDir td = new TempDir())
            {
                ReleaseCache cache = new ReleaseCache(td.Path);
                Dictionary<string, object> assetWin = new Dictionary<string, object>
                {
                    { "name", "tool-windows-amd64-portable.zip" },
                    { "url", "https://github.com/owner/tool/releases/download/v1.0.0/tool-windows-amd64-portable.zip" },
                    { "size", 1024L },
                    { "digest", "" }
                };
                Dictionary<string, object> assetLinux = new Dictionary<string, object>
                {
                    { "name", "tool-linux-amd64.tar.gz" },
                    { "url", "https://github.com/owner/tool/releases/download/v1.0.0/tool-linux-amd64.tar.gz" },
                    { "size", 1024L },
                    { "digest", "" }
                };
                Dictionary<string, object> rel = new Dictionary<string, object>
                {
                    { "repository", "https://github.com/owner/tool" },
                    { "tag", "v1.0.0" },
                    { "notes", "init" },
                    { "assets", new List<object> { assetLinux, assetWin } }
                };
                List<Dictionary<string, object>> cat = new List<Dictionary<string, object>> { rel };
                Assert.IsTrue(cache.Put("https://github.com/owner/tool", cat, false, null), "cache put");
                cache.Flush();

                ReleaseCache reloaded = new ReleaseCache(td.Path);
                List<Dictionary<string, object>> got = reloaded.Get("https://github.com/owner/tool", false, 3600);
                Assert.Equal(1, got.Count, "cache reload count");
                List<Dictionary<string, object>> cands = GitHubBackend.Candidates(got[0], "便携安装");
                Assert.Equal(1, cands.Count, "only zip/exe portable candidate");
                Assert.Equal("tool-windows-amd64-portable.zip", JsonUtil.GetString(cands[0], "name", ""), "selected portable zip");
                string repo = "https://github.com/owner/tool";
                string cacheFile = reloaded.FilePathForKey(reloaded.Key(repo, false));
                using (FileStream locked = File.Open(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.IsFalse(reloaded.Clear(), "report locked cache file");
                    Assert.Equal(0, reloaded.Get(repo, false, null).Count, "ignore invalidated file after delete failure");
                }
                Assert.IsTrue(reloaded.Put(repo, got, false, null), "accept new catalog after invalidation");
                reloaded.Flush();
                Assert.Equal(1, reloaded.Get(repo, false, null).Count, "new catalog remains visible");
                Assert.IsTrue(reloaded.Clear(), "clear after file is unlocked");
                Assert.IsTrue(reloaded.Put(repo, got, true, null), "queue preview catalog");
                Assert.IsTrue(reloaded.Put(repo, got, false, null), "queue stable catalog");
                string blocked = reloaded.FilePathForKey(reloaded.Key(repo, true));
                Directory.CreateDirectory(blocked);
                Assert.Throws(typeof(IOException), delegate { reloaded.Flush(); }, "one blocked cache entry reports failure");
                Assert.IsTrue(File.Exists(cacheFile) && reloaded.PendingCatalog(repo, false) == null, "other entries persist independently");
                Assert.IsTrue(reloaded.PendingCatalog(repo, true) != null, "only failed entry needs retry");
            }
        }

        private static void TestPortableInstallAndBackup()
        {
            using (TempDir td = new TempDir())
            {
                string zipPath = Path.Combine(td.Path, "pkg.zip");
                using (ZipArchive z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry e1 = z.CreateEntry("AppRoot/app.exe");
                    using (StreamWriter sw = new StreamWriter(e1.Open())) sw.Write("NEW_BIN");
                    ZipArchiveEntry e2 = z.CreateEntry("AppRoot/config.txt");
                    using (StreamWriter sw = new StreamWriter(e2.Open())) sw.Write("NEW_CFG");
                }
                string stage = Path.Combine(td.Path, "stage");
                Directory.CreateDirectory(stage);
                string content = PortableBackend.Extract(zipPath, stage);
                Assert.IsTrue(File.Exists(Path.Combine(content, "app.exe")), "single root directory stripped");

                // Test BackupManager discovery & cleanup
                string installDir = Path.Combine(td.Path, "install");
                Directory.CreateDirectory(installDir);
                string repo = "https://github.com/owner/tool";
                string b1 = Path.Combine(installDir, BackupManager.PortableBackupPrefix(repo) + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(b1);
                File.WriteAllText(Path.Combine(b1, "old.txt"), "old");
                Assert.Equal(1, BackupManager.BackupDirectories(installDir, "portable", repo, false).Count, "backup found");
                int deleted = BackupManager.ClearBackups(installDir, "portable", null, null, repo, false, null);
                Assert.Equal(1, deleted, "backup cleared");
                Assert.IsFalse(Directory.Exists(b1), "backup dir deleted");

                string zip2Path = Path.Combine(td.Path, "pkg-v2.zip");
                using (ZipArchive z = ZipFile.Open(zip2Path, ZipArchiveMode.Create))
                {
                    using (StreamWriter sw = new StreamWriter(z.CreateEntry("AppRoot/app.exe").Open())) sw.Write("BIN_V2");
                    using (StreamWriter sw = new StreamWriter(z.CreateEntry("AppRoot/config.txt").Open())) sw.Write("OVERWRITE_CFG");
                    using (StreamWriter sw = new StreamWriter(z.CreateEntry("AppRoot/data/keep.txt").Open())) sw.Write("OVERWRITE_DATA");
                    using (StreamWriter sw = new StreamWriter(z.CreateEntry("AppRoot/extra.txt").Open())) sw.Write("EXTRA");
                }
                byte[] zip1Bytes = File.ReadAllBytes(zipPath);
                byte[] zip2Bytes = File.ReadAllBytes(zip2Path);

                // Test full PortableBackend.Install + preserve subdir + shared directory conflict detection
                using (MiniHttpServer srv = new MiniHttpServer(delegate(string path, Dictionary<string, string> headers, Stream s)
                {
                    bool v2 = path != null && path.IndexOf("v2.zip", StringComparison.Ordinal) >= 0;
                    byte[] zBytes = v2 ? zip2Bytes : zip1Bytes;
                    Dictionary<string, string> h = new Dictionary<string, string>();
                    h["ETag"] = v2 ? "\"zip-v2\"" : "\"zip-v1\"";
                    MiniHttpServer.WriteResponse(s, 200, "OK", h, zBytes);
                }))
                {
                    string prevRoot = AppPaths.Root;
                    AppPaths.Root = td.Path;
                    try
                    {
                        string dlUrl = string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/app.zip", srv.Port);
                        string dlUrl2 = string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/app-v2.zip", srv.Port);
                        string sharedTarget = Path.Combine(td.Path, "shared-app");
                        Directory.CreateDirectory(sharedTarget);
                        Directory.CreateDirectory(Path.Combine(sharedTarget, "data"));
                        File.WriteAllText(Path.Combine(sharedTarget, "data", "keep.txt"), "user-subdir-data");

                        Dictionary<string, object> asset1 = new Dictionary<string, object>
                        {
                            { "name", "app.zip" },
                            { "url", dlUrl },
                            { "size", (long)zip1Bytes.Length },
                            { "digest", "sha256:" + FileSafety.Sha256Hex(zip1Bytes) }
                        };
                        Dictionary<string, object> rel1 = new Dictionary<string, object>
                        {
                            { "repository", repo },
                            { "tag", "v1.0.0" },
                            { "assets", new List<object> { asset1 } }
                        };
                        PortableBackend.Install(rel1, asset1, sharedTarget, "config.txt;data", new NetworkRoute("", "", false, null), null, null, 1);
                        Assert.Equal("NEW_BIN", File.ReadAllText(Path.Combine(sharedTarget, "app.exe"), Encoding.UTF8), "portable v1 installed");
                        Assert.Equal("user-subdir-data", File.ReadAllText(Path.Combine(sharedTarget, "data", "keep.txt"), Encoding.UTF8), "portable preserve subdir");

                        Dictionary<string, object> asset2 = new Dictionary<string, object>
                        {
                            { "name", "app-v2.zip" },
                            { "url", dlUrl2 },
                            { "size", (long)zip2Bytes.Length },
                            { "digest", "sha256:" + FileSafety.Sha256Hex(zip2Bytes) }
                        };
                        Dictionary<string, object> rel2 = new Dictionary<string, object>
                        {
                            { "repository", repo },
                            { "tag", "v2.0.0" },
                            { "assets", new List<object> { asset2 } }
                        };
                        PortableBackend.Install(rel2, asset2, sharedTarget, "config.txt;data", new NetworkRoute("", "", false, null), null, null, 1);
                        Assert.Equal("BIN_V2", File.ReadAllText(Path.Combine(sharedTarget, "app.exe"), Encoding.UTF8), "portable upgrade updated exe");
                        Assert.Equal("EXTRA", File.ReadAllText(Path.Combine(sharedTarget, "extra.txt"), Encoding.UTF8), "portable upgrade added extra");
                        Assert.Equal("NEW_CFG", File.ReadAllText(Path.Combine(sharedTarget, "config.txt"), Encoding.UTF8), "portable upgrade preserved config");
                        Assert.Equal("user-subdir-data", File.ReadAllText(Path.Combine(sharedTarget, "data", "keep.txt"), Encoding.UTF8), "portable upgrade preserved subdir");

                        string conflictRepo = "https://github.com/other/conflict";
                        Dictionary<string, object> conflictRel = new Dictionary<string, object>
                        {
                            { "repository", conflictRepo },
                            { "tag", "v1.0.0" },
                            { "assets", new List<object> { asset1 } }
                        };
                        Assert.Throws(typeof(InvalidOperationException), delegate
                        {
                            PortableBackend.Install(conflictRel, asset1, sharedTarget, "", new NetworkRoute("", "", false, null), null, null, 1);
                        }, "shared dir conflict rejected");
                        Assert.Equal("BIN_V2", File.ReadAllText(Path.Combine(sharedTarget, "app.exe"), Encoding.UTF8), "existing owner exe intact after conflict");
                        // Verify CLI config initialization
                        string cliDir = Path.Combine(td.Path, "cli-dir");
                        Directory.CreateDirectory(cliDir);
                        ProjectBackends.InitializeConfig(ProjectBackends.Cli, cliDir);
                        string h; int p;
                        ProjectBackends.ServerEndpoint(ProjectBackends.Cli, cliDir, null, out h, out p);
                        Assert.Equal("127.0.0.1", h, "cli default host");
                        Assert.Equal(8317, p, "cli default port");

                        string plusDir = Path.Combine(td.Path, "plus-dir");
                        Directory.CreateDirectory(plusDir);
                        ProjectBackends.InitializeConfig(ProjectBackends.Plus, plusDir);
                        ProjectBackends.ServerEndpoint(ProjectBackends.Plus, plusDir, null, out h, out p);
                        Assert.Equal("127.0.0.1", h, "plus default host");
                        Assert.Equal(18317, p, "plus default port");
                        ProjectBackends.SaveAdminKey(plusDir, "my-secret-admin-key");
                        Assert.Equal("my-secret-admin-key", ProjectBackends.FindAdminKey(plusDir), "plus admin key dpapi roundtrip");

                        // Verify ProjectBackends.Install backup, copy, and config preservation
                        File.WriteAllText(Path.Combine(cliDir, "cli-proxy-api.exe"), "OLD_CLI_EXE");
                        string existingCfg = "port: 8317\nsecret: keep\n";
                        File.WriteAllText(Path.Combine(cliDir, "config.yaml"), existingCfg);
                        string cliStage = Path.Combine(td.Path, "cli-stage");
                        Directory.CreateDirectory(Path.Combine(cliStage, "docs"));
                        File.WriteAllText(Path.Combine(cliStage, "cli-proxy-api.exe"), "NEW_CLI_EXE");
                        File.WriteAllText(Path.Combine(cliStage, "docs", "readme.txt"), "NEW_DOC");
                        string backupDir = ProjectBackends.Install(ProjectBackends.Cli, cliStage, cliDir, null);
                        Assert.IsTrue(!string.IsNullOrEmpty(backupDir) && Directory.Exists(backupDir), "cli install created backup");
                        Assert.Equal("OLD_CLI_EXE", File.ReadAllText(Path.Combine(backupDir, "cli-proxy-api.exe")), "backup preserved old exe");
                        Assert.Equal("NEW_CLI_EXE", File.ReadAllText(Path.Combine(cliDir, "cli-proxy-api.exe")), "install updated exe");
                        Assert.Equal("NEW_DOC", File.ReadAllText(Path.Combine(cliDir, "docs", "readme.txt")), "install copied docs");
                        Assert.Equal(existingCfg, File.ReadAllText(Path.Combine(cliDir, "config.yaml")), "install preserved config.yaml");
                    }
                    finally
                    {
                        AppPaths.Root = prevRoot;
                    }
                }
            }
        }

        private static void TestInstallerBackend()
        {
            using (TempDir td = new TempDir())
            {
                string dlDir = Path.Combine(td.Path, "dl");
                Directory.CreateDirectory(dlDir);
                string installerFile = Path.Combine(dlDir, "installer-12345678-AppSetup-2.0.exe");
                byte[] data = Encoding.UTF8.GetBytes("SETUP_DATA");
                File.WriteAllBytes(installerFile, data);
                string sha = FileSafety.Sha256Hex(data);

                Dictionary<string, object> asset = new Dictionary<string, object>
                {
                    { "name", "AppSetup-2.0.exe" },
                    { "url", "https://github.com/owner/app/releases/download/v2.0/AppSetup-2.0.exe" },
                    { "digest", "sha256:" + sha },
                    { "size", (long)data.Length }
                };
                Dictionary<string, object> profile = new Dictionary<string, object>
                {
                    { "id", "p1" },
                    { "name", "app" },
                    { "repository", "https://github.com/owner/app" },
                    { "selected_asset", "AppSetup-2.0.exe" },
                    { "release", new Dictionary<string, object> {
                        { "repository", "https://github.com/owner/app" },
                        { "tag", "v2.0" },
                        { "notes", "n" },
                        { "assets", new List<object> { asset } }
                    }},
                    { "history", new List<object>() }
                };

                string foundPath;
                Dictionary<string, object> updated = InstallerBackend.Prepare(profile, dlDir, new NetworkRoute("", "", false, null), null, null, 4, out foundPath);
                Assert.Equal(installerFile, foundPath, "reused local installer");
                var releases = new ReleaseState(new Dictionary<string, object>(), delegate { throw new Exception("Unexpected catalog lookup"); });
                var tasks = new SoftwareTasks(1);
                var rows = new List<Dictionary<string, object>> { profile };
                var batch = new SoftwareTaskBatch(tasks, "installers", rows, releases, null, 4, false);
                InstallerDownloadResult download = null;
                batch.RunInstaller(profile, "install", dlDir, new List<InstalledRecord>(),
                    delegate(SoftwareJob job, string kind, object value, Dictionary<string, object> current)
                    {
                        if (kind == "error") throw new Exception("Unexpected installer error: " + value);
                        if (kind != "downloaded") return;
                        Assert.IsTrue(ReferenceEquals(profile, current), "same row after preference change");
                        download = (InstallerDownloadResult)value;
                    });
                var empty = new List<Dictionary<string, object>>();
                releases.SavePreferences(true, empty, empty, rows, delegate { });
                DrainSoftwareTasks(tasks);
                Assert.IsTrue(download != null && download.Launch && download.Path == installerFile, "completed download survives preference change");
                Assert.IsTrue(download.History.Count == 1 && !profile.ContainsKey("release"), "preserve history without restoring stale version");
                List<string> errors;
                Dictionary<string, object> cleared = InstallerBackend.ClearHistory(updated, out errors);
                Assert.Equal(0, errors.Count, "clear history no errors");
                Assert.IsFalse(File.Exists(installerFile), "managed installer deleted on clear");
                Assert.Equal("—", InstallerBackend.DownloadedVersion(cleared), "downloaded version cleared");
            }
        }

        private static void TestCatalogAndTasks()
        {
            List<CatalogEntry> entries = SoftwareCatalog.CatalogEntries();
            Assert.IsTrue(entries.Count >= 100, "catalog populated");
            List<CatalogEntry> filtered = SoftwareCatalog.FilterEntries(entries, "网络 / 代理", "clash");
            Assert.IsTrue(filtered.Count >= 2, "catalog filter");

            SoftwareTasks tasks = new SoftwareTasks(2);
            bool completed = false;
            tasks.Submit("p", "r1", "check",
                delegate(Action<string, object> emit, DownloadControl ctrl) { emit("ok", "done"); },
                delegate(SoftwareJob job, string ev, object val) { if (ev == "ok") completed = true; });
            for (int i = 0; i < 40 && !completed; i++)
            {
                Thread.Sleep(25);
                tasks.Drain();
            }
            Assert.IsTrue(completed, "tasks drained");
        }

        private static void DrainSoftwareTasks(SoftwareTasks tasks)
        {
            Stopwatch wait = Stopwatch.StartNew();
            while (tasks.HasPage("custom", null) || tasks.HasPage("installers", null))
            {
                Assert.IsTrue(wait.ElapsedMilliseconds < 5000, "software tasks finish within timeout");
                Thread.Sleep(5);
                tasks.Drain();
            }
        }

        private static void TestSoftwareTaskBatches()
        {
            const string repo = "https://github.com/owner/tool";
            int requests = 0;
            var releases = new ReleaseState(new Dictionary<string, object>(), delegate(string repository, NetworkRoute route, bool preview)
            {
                Interlocked.Increment(ref requests);
                return new List<Dictionary<string, object>> { MakeDummyRelease("v1", preview, "tool-setup.exe") };
            });
            var tasks = new SoftwareTasks(1);
            var portable = new Dictionary<string, object> { { "id", "row" }, { "repository", repo } };
            var installer = new Dictionary<string, object>(portable) { { "name", "Tool" } };
            var custom = new List<Dictionary<string, object>> { portable };
            var installers = new List<Dictionary<string, object>> { installer };
            var installed = new List<InstalledRecord>();
            var events = new List<string>();
            SoftwareTaskHandler handle = delegate(SoftwareJob job, string kind, object value, Dictionary<string, object> current)
            {
                if (kind == "error") throw new Exception("Unexpected software task error: " + value);
                if (kind == "catalog") Assert.IsTrue(ReferenceEquals(current, portable), "resolved portable row");
                if (kind == "profile")
                {
                    Assert.IsTrue(ReferenceEquals(current, installer), "resolved installer row");
                    Assert.Equal("v1", JsonUtil.GetString((Dictionary<string, object>)value, "selected_version", ""), "installer selection");
                }
                events.Add(job.Page + ":" + kind);
            };
            var portableBatch = new SoftwareTaskBatch(tasks, "custom", custom, releases, null, 2, true);
            var installerBatch = new SoftwareTaskBatch(tasks, "installers", installers, releases, null, 2, true);
            Assert.IsTrue(portableBatch.CheckPortable(portable, handle), "first row accepted");
            Assert.IsFalse(portableBatch.CheckPortable(portable, handle), "duplicate rejected");
            Assert.IsTrue(installerBatch.RunInstaller(installer, "check", "", installed, handle), "same id on other page accepted");
            DrainSoftwareTasks(tasks);
            Assert.Equal(1, requests, "batch checks share the release cache");
            Assert.IsTrue(events.Contains("custom:catalog") && events.Contains("installers:profile"), "both results delivered");
            Assert.IsFalse(installer.ContainsKey("release"), "worker never mutates the UI profile");

            events.Clear();
            new SoftwareTaskBatch(tasks, "custom", custom, releases, null, 2, false).CheckPortable(portable, handle);
            new SoftwareTaskBatch(tasks, "installers", installers, releases, null, 2, false).RunInstaller(installer, "check", "", installed, handle);
            var projects = new List<Dictionary<string, object>>();
            releases.SavePreferences(true, projects, custom, installers, delegate { });
            releases.SavePreferences(false, projects, custom, installers, delegate { });
            DrainSoftwareTasks(tasks);
            Assert.Equal(3, requests, "individual checks bypass the cache");
            Assert.IsTrue(events.Contains("custom:stale_release") && events.Contains("installers:stale_release"), "reject both old sessions");
            Assert.IsFalse(events.Contains("custom:catalog") || events.Contains("installers:profile"), "no stale payload reaches pages");
            Assert.IsTrue(events.Contains("custom:done") && events.Contains("installers:done"), "stale jobs still finish");

            events.Clear();
            new SoftwareTaskBatch(tasks, "custom", custom, releases, null, 2, true).CheckPortable(portable, handle);
            new SoftwareTaskBatch(tasks, "installers", installers, releases, null, 2, true).RunInstaller(installer, "check", "", installed, handle);
            portable["repository"] = "https://github.com/owner/other";
            tasks.CancelPage("installers");
            DrainSoftwareTasks(tasks);
            Assert.IsTrue(events.Contains("custom:stale_release") && !events.Contains("custom:catalog"), "reject changed repository");
            Assert.IsTrue(events.Contains("installers:cancelled") && !events.Contains("installers:started"), "queued cancellation is page-local");
        }

        private static void TestSoftwareProfileLookup()
        {
            const string repo = "https://github.com/owner/tool";
            var row = new Dictionary<string, object> { { "id", "one" }, { "repository", repo } };
            var profiles = new List<Dictionary<string, object>> { new Dictionary<string, object>(), row };
            Assert.IsTrue(ReferenceEquals(row, SoftwareProfiles.FindById(profiles, "one", repo)), "find exact task source");
            Assert.IsTrue(SoftwareProfiles.FindById(profiles, "one", repo + "2") == null, "reject old task source");
            Assert.IsTrue(ReferenceEquals(row, SoftwareProfiles.FindByRepository(profiles, "https://github.com/OWNER/Tool.git/releases")), "normalized duplicate after blank row");
            Assert.IsTrue(SoftwareProfiles.FindByRepository(profiles, repo, row) == null, "ignore row being edited");
            Assert.Throws(typeof(ArgumentException), delegate { SoftwareProfiles.FindByRepository(profiles, "invalid"); }, "reject invalid input");
        }

        private static void TestSoftwarePageProgressAndAutoSave()
        {
            var bar = new System.Windows.Controls.ProgressBar();
            var pause = new System.Windows.Controls.Button();
            var log = new List<string>();
            string status = "";
            var progress = new SoftwarePageProgress(bar, pause, text => status = text, log.Add);
            using (var control = new DownloadControl())
            {
                progress.Report(control, null, "正在下载", "Tool：");
                Assert.IsTrue(bar.IsIndeterminate && status == "Tool：正在下载", "indeterminate progress with label");
                progress.Report(control, 20, "Tool：下载：20%");
                Assert.IsTrue(bar.Value == 20 && log.Count == 1, "log throttling does not block progress");
                progress.TogglePause(control);
                progress.Report(control, 40, "下载：40%");
                Assert.IsTrue(control.IsPaused && bar.Value == 20, "ignore progress while paused");
                progress.TogglePause(control);
                progress.Report(control, 75, "正在下载");
                Assert.IsTrue(!control.IsPaused && pause.Visibility == Visibility.Collapsed && log.Count == 2, "show final progress without throttling");
            }

            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timeout.Tick += delegate { frame.Continue = false; };
            int attempts = 0, saves = 0;
            var autoSave = new ProfileAutoSave(() => ++attempts == 1, delegate { saves++; frame.Continue = false; });
            var cancelled = new ProfileAutoSave(() => false, delegate { saves++; });
            try
            {
                timeout.Start();
                cancelled.Schedule();
                cancelled.Stop();
                autoSave.Schedule();
                autoSave.Schedule();
                Dispatcher.PushFrame(frame);
                Assert.IsTrue(attempts == 2 && saves == 1, "defer busy saves, coalesce changes and cancel pending saves");
            }
            finally
            {
                timeout.Stop();
                autoSave.Stop();
                cancelled.Stop();
            }
        }

        private static void TestThemeLoading()
        {
            Application app = Application.Current ?? new Application();
            AppTheme.ApplyToApplication(app);
            Assert.IsTrue(app.Resources.MergedDictionaries.Count > 0, "WPF theme ResourceDictionary loaded");
            Assert.IsTrue(app.TryFindResource("SoftAccentButton") is Style, "SoftAccentButton loaded");
            Assert.IsTrue(app.TryFindResource("MenuItemDanger") is Style, "MenuItemDanger loaded");
            Assert.IsTrue(app.TryFindResource("CardShadow") != null, "CardShadow loaded");
            Assert.IsTrue(app.TryFindResource("MenuShadow") != null, "MenuShadow loaded");
            Assert.IsTrue(app.TryFindResource("ToastShadow") != null, "ToastShadow loaded");
            System.Windows.Media.SolidColorBrush paperBrush = app.TryFindResource("WindowBgBrush") as System.Windows.Media.SolidColorBrush;
            Assert.IsTrue(paperBrush != null && paperBrush.Color == AppTheme.WindowBgColor, "Dose WindowBgBrush token matches AppTheme");
        }

        private static bool TryPackTestZip(string tarExe, string zipPath, string compOption, string baseDir, string entryName)
        {
            ProcessStartInfo psi = new ProcessStartInfo(tarExe,
                string.Format(CultureInfo.InvariantCulture, "-a -cf \"{0}\" --options zip:compression={1} -C \"{2}\" \"{3}\"",
                    zipPath, compOption, baseDir.TrimEnd('\\', '/'), entryName));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                Assert.IsTrue(p.WaitForExit(30000), "tar pack timeout");
                if (p.ExitCode != 0 && compOption != "deflate" &&
                    err.IndexOf(compOption + " compression not supported", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Console.WriteLine("[SKIP] System tar cannot create the " + compOption + " ZIP fixture.");
                    return false;
                }
                Assert.Equal(0, p.ExitCode, "tar pack exit 0 (" + compOption + "): " + err);
                return true;
            }
        }

        private static void TestZipFallbackAndSecurity()
        {
            string tarExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            Assert.IsTrue(File.Exists(tarExe), "system tar.exe present");

            using (TempDir td = new TempDir())
            {
                string payloadSrc = Path.Combine(td.Path, "src");
                string appRoot = Path.Combine(payloadSrc, "AppRoot");
                Directory.CreateDirectory(appRoot);
                File.WriteAllText(Path.Combine(appRoot, "app.exe"), "FAKE_EXE_PAYLOAD", Encoding.UTF8);
                File.WriteAllText(Path.Combine(appRoot, "cpa-manager-plus.exe"), "PLUS_EXE_PAYLOAD", Encoding.UTF8);
                File.WriteAllText(Path.Combine(appRoot, "data.txt"), new string('A', 4096), Encoding.UTF8);

                string[] comps = new string[] { "deflate", "lzma", "zstd" };
                for (int i = 0; i < comps.Length; i++)
                {
                    string comp = comps[i];
                    string zipPath = Path.Combine(td.Path, "pkg-" + comp + ".zip");
                    if (!TryPackTestZip(tarExe, zipPath, comp, payloadSrc, "AppRoot")) continue;

                    string stagePortable = Path.Combine(td.Path, "stage-p-" + comp);
                    Directory.CreateDirectory(stagePortable);
                    string extractedRoot = PortableBackend.Extract(zipPath, stagePortable);
                    Assert.IsTrue(File.Exists(Path.Combine(extractedRoot, "app.exe")), comp + " portable app.exe extracted");
                    Assert.Equal("FAKE_EXE_PAYLOAD", File.ReadAllText(Path.Combine(extractedRoot, "app.exe"), Encoding.UTF8), comp + " app.exe content");

                    string stageProject = Path.Combine(td.Path, "stage-proj-" + comp);
                    Directory.CreateDirectory(stageProject);
                    string projDir = ProjectBackends.ExtractPackage(ProjectBackends.Plus, zipPath, stageProject);
                    Assert.IsTrue(File.Exists(Path.Combine(projDir, "cpa-manager-plus.exe")), comp + " project exe extracted");
                }

                // Corrupt archive must still throw InvalidDataException
                string corruptZip = Path.Combine(td.Path, "corrupt.zip");
                File.WriteAllText(corruptZip, "NOT_A_ZIP_ARCHIVE", Encoding.UTF8);
                string corruptStage = Path.Combine(td.Path, "stage-corrupt");
                Directory.CreateDirectory(corruptStage);
                Assert.Throws(typeof(InvalidDataException), delegate
                {
                    PortableBackend.Extract(corruptZip, corruptStage);
                }, "corrupt zip throws InvalidDataException");

                // Zip-slip traversal entry must be rejected
                string evilZip = Path.Combine(td.Path, "evil.zip");
                using (ZipArchive z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry e = z.CreateEntry("../evil.txt");
                    using (StreamWriter sw = new StreamWriter(e.Open())) sw.Write("EVIL");
                }
                string evilStage = Path.Combine(td.Path, "stage-evil");
                Directory.CreateDirectory(evilStage);
                bool rejected = false;
                try
                {
                    PortableBackend.Extract(evilZip, evilStage);
                }
                catch (ArgumentException) { rejected = true; }
                catch (InvalidOperationException) { rejected = true; }
                Assert.IsTrue(rejected, "traversal entry rejected");
                Assert.IsFalse(File.Exists(Path.Combine(td.Path, "evil.txt")), "no file written outside stageDir");

                // Optional check on real cached Ghost-Downloader package if present locally
                string pkgCache = Path.GetFullPath(Path.Combine(".download-cache", "portable-packages"));
                if (Directory.Exists(pkgCache))
                {
                    string[] dirs = Directory.GetDirectories(pkgCache);
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string meta = Path.Combine(dirs[i], "metadata.json");
                        string pkg = Path.Combine(dirs[i], "package");
                        if (!File.Exists(meta) || !File.Exists(pkg)) continue;
                        string metaText = File.ReadAllText(meta, Encoding.UTF8);
                        if (metaText.IndexOf("Ghost-Downloader-v4.6.4", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string ghostStage = Path.Combine(td.Path, "ghost-stage");
                            Directory.CreateDirectory(ghostStage);
                            string ghostContent = PortableBackend.Extract(pkg, ghostStage);
                            Assert.IsTrue(Directory.GetFiles(ghostContent, "*", SearchOption.AllDirectories).Length > 10, "real ghost zip extracted");
                            break;
                        }
                    }
                }
            }
        }

        private static void TestGitHubRepoRedirectParsing()
        {
            string effective = ProjectBackends.ResolveEffectiveRepo(
                "https://github.com/seakee/CPA-Manager-Plus",
                "https://github.com/cpamp-hq/cpamp/releases/tag/v1.14.10");
            Assert.Equal("https://github.com/cpamp-hq/cpamp", effective, "resolved redirected project repo");

            string oldRepo = "https://github.com/chen08209/FlClash";
            string newRepo = "https://github.com/concord-net/FlClash";
            Dictionary<string, object> apiPayload = new Dictionary<string, object>
            {
                { "tag_name", "v0.9.5" },
                { "html_url", newRepo + "/releases/tag/v0.9.5" },
                { "body", "Redirected release notes" },
                { "assets", new List<object>
                    {
                        new Dictionary<string, object>
                        {
                            { "name", "FlClash-0.9.5-windows-amd64-portable.zip" },
                            { "browser_download_url", newRepo + "/releases/download/v0.9.5/FlClash-0.9.5-windows-amd64-portable.zip" },
                            { "size", 69300000L },
                            { "digest", "" }
                        },
                        new Dictionary<string, object>
                        {
                            { "name", "spoofed-evil.zip" },
                            { "browser_download_url", "https://github.com/someone/other-repo/releases/download/v0.9.5/spoofed-evil.zip" },
                            { "size", 100L },
                            { "digest", "" }
                        }
                    }
                }
            };

            Dictionary<string, object> rel = GitHubBackend.ReleaseData(oldRepo, apiPayload);
            Assert.Equal(oldRepo, JsonUtil.GetString(rel, "repository", ""), "kept configured repo key");
            Assert.Equal(newRepo, JsonUtil.GetString(rel, "canonical_repository", ""), "recorded canonical redirected repo");
            List<object> parsedAssets = JsonUtil.GetList(rel, "assets");
            Assert.Equal(1, parsedAssets.Count, "filtered redirected + rejected spoofed asset");
            Assert.IsTrue(GitHubBackend.ValidRelease(rel, oldRepo), "ValidRelease accepts redirected canonical assets");

            // Unrelated spoofed url without matching canonical_repository must still be rejected
            Assert.Throws(typeof(InvalidOperationException), delegate
            {
                Dictionary<string, object> spoof = new Dictionary<string, object>
                {
                    { "tag_name", "v1.0.0" },
                    { "html_url", oldRepo + "/releases/tag/v1.0.0" },
                    { "assets", new List<object>
                        {
                            new Dictionary<string, object>
                            {
                                { "name", "evil.zip" },
                                { "browser_download_url", "https://github.com/evil/repo/releases/download/v1.0.0/evil.zip" }
                            }
                        }
                    }
                };
                GitHubBackend.ReleaseData(oldRepo, spoof);
            }, "unrelated repo download url rejected");

            using (TempDir td = new TempDir())
            {
                ReleaseCache cache = new ReleaseCache(td.Path);
                List<Dictionary<string, object>> cat = new List<Dictionary<string, object>> { rel };
                Assert.IsTrue(cache.Put(oldRepo, cat, false, null), "cache put redirected release");
                cache.Flush();
                ReleaseCache reloaded = new ReleaseCache(td.Path);
                List<Dictionary<string, object>> got = reloaded.Get(oldRepo, false, 3600);
                Assert.Equal(1, got.Count, "cache reload redirected release");
            }
        }

        private static void TestLogPanelTaskControlsAndCancel()
        {
            Application app = Application.Current ?? new Application();
            AppTheme.ApplyToApplication(app);

            LogPanelControl panel = new LogPanelControl(null, AppConfig.DefaultLogLines, AppConfig.DefaultLogLines);
            SoftwareJob job = new SoftwareJob { Kind = "download" };
            var root = (System.Windows.Controls.Grid)panel.Content;
            var meter = (System.Windows.Controls.Grid)root.Children[0];
            var bar = (System.Windows.Controls.ProgressBar)meter.Children[2];
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "no space reserved when idle");
            panel.UpdateDownload(job, "started", null, "示例软件");
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "cache lookup does not show a download");
            panel.UpdateDownload(job, "transfer_progress", new DownloadProgress(3, 4), "示例软件");
            Assert.Equal(Visibility.Visible, meter.Visibility, "active transfer shows the meter");
            panel.Measure(new Size(1000, 480));
            panel.Arrange(new Rect(0, 0, 1000, 480));
            panel.UpdateLayout();
            Assert.IsTrue(bar.ActualWidth >= 990 && bar.ActualHeight >= 12, "download meter spans the log panel");
            var fill = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
            Assert.IsTrue(Math.Abs(fill.ActualWidth - bar.ActualWidth * 0.75) <= 2, "visible fill matches received bytes");
            panel.UpdateDownload(job, "transfer_progress", null, "示例软件");
            panel.UpdateDownload(job, "done", null, "示例软件");
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "meter hidden after transfer");
            panel.UpdateDownload(job, "transfer_progress", new DownloadProgress(3, 0), "示例软件");
            Assert.IsTrue(bar.IsIndeterminate, "unknown size uses an indeterminate meter");
            panel.UpdateDownload(job, "cancelled", null, "示例软件");
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "cancelled download hides the whole meter");
            Assert.IsFalse(panel.PauseButtonVisible, "pause button hidden initially");
            Assert.IsFalse(panel.StopButtonVisible, "stop button hidden initially");

            panel.UpdateTaskControls(true, false, true);
            Assert.IsTrue(panel.PauseButtonVisible, "pause button visible during download");
            Assert.IsTrue(panel.StopButtonVisible, "stop button visible during task");
            Assert.Equal("⏸ 暂停", panel.PauseButtonText, "pause button label");

            panel.UpdateTaskControls(true, true, true);
            Assert.Equal("▶ 继续", panel.PauseButtonText, "resume button label when paused");

            panel.UpdateTaskControls(false, false, false);
            Assert.IsFalse(panel.PauseButtonVisible, "pause button hidden after done");
            Assert.IsFalse(panel.StopButtonVisible, "stop button hidden after done");

            using (DownloadControl ctrl = new DownloadControl())
            {
                ctrl.Pause();
                Assert.IsTrue(ctrl.IsPaused, "download control paused");
                ctrl.Resume();
                Assert.IsFalse(ctrl.IsPaused, "download control resumed");
                Assert.IsTrue(ctrl.RequestCancel(), "cancel allowed before commit");
                Assert.Throws(typeof(DownloadCancelled), delegate { ctrl.CheckCancel(); }, "CheckCancel throws DownloadCancelled");
            }

            using (DownloadControl commitCtrl = new DownloadControl())
            {
                commitCtrl.BeginCommit();
                Assert.IsFalse(commitCtrl.RequestCancel(), "cancel blocked during commit");
            }
        }

        private static Dictionary<string, object> MakeDummyRelease(string tag, bool prerelease, params string[] assetNames)
        {
            List<object> assets = new List<object>();
            for (int i = 0; i < assetNames.Length; i++)
            {
                assets.Add(new Dictionary<string, object>
                {
                    { "name", assetNames[i] },
                    { "url", "https://github.com/owner/tool/releases/download/" + tag + "/" + assetNames[i] },
                    { "digest", "" },
                    { "size", 1024L }
                });
            }
            return new Dictionary<string, object>
            {
                { "repository", "https://github.com/owner/tool" },
                { "tag", tag },
                { "notes", "n" },
                { "prerelease", prerelease },
                { "assets", assets }
            };
        }

        private static void TestPrereleaseSelectionAndComparison()
        {
            // Dated beta comparison between prereleases vs release
            Assert.IsTrue(VersionUtil.InstalledUpdateAvailable("v0.6.78-beta.20261203.1", "v0.6.78-beta.20261203.2"), "newer dated beta detected");
            Assert.IsFalse(VersionUtil.InstalledUpdateAvailable("0.6.68-beta.20261107.4", "v0.6.68"), "dated beta vs release unchanged");
            Assert.IsTrue(VersionUtil.InstalledVersionGe("v0.6.78-beta.20261203.2", "v0.6.78-beta.20261203.1"), "dated beta >= earlier beta");

            // PromoteBestPrerelease: 7.25.6 stable at index 0 followed by 8.0.2 prerelease
            List<Dictionary<string, object>> list1 = new List<Dictionary<string, object>>
            {
                MakeDummyRelease("7.25.6", false, "v2rayN-windows-64-desktop.zip"),
                MakeDummyRelease("8.0.2", true, "v2rayN-windows-64-desktop.zip")
            };
            GitHubBackend.PromoteBestPrerelease(list1, false);
            Assert.Equal("7.25.6", JsonUtil.GetString(list1[0], "tag", ""), "no promotion when prerelease disabled");
            GitHubBackend.PromoteBestPrerelease(list1, true);
            Assert.Equal("8.0.2", JsonUtil.GetString(list1[0], "tag", ""), "higher prerelease promoted");

            // Non-3-segment version tag (v1.0-beta.1 > v0.9)
            List<Dictionary<string, object>> list2 = new List<Dictionary<string, object>>
            {
                MakeDummyRelease("v0.9", false, "app-windows-amd64.zip"),
                MakeDummyRelease("v1.0-beta.1", true, "app-windows-amd64.zip")
            };
            GitHubBackend.PromoteBestPrerelease(list2, true);
            Assert.Equal("v1.0-beta.1", JsonUtil.GetString(list2[0], "tag", ""), "loose 2-part prerelease promoted");

            // Unnumbered rolling prerelease at index 0 stays at index 0
            List<Dictionary<string, object>> listRolling = new List<Dictionary<string, object>>
            {
                MakeDummyRelease("rolling", true, "app-windows-amd64-setup.exe"),
                MakeDummyRelease("1.26.11", false, "app-windows-amd64-setup.exe")
            };
            GitHubBackend.PromoteBestPrerelease(listRolling, true);
            Assert.Equal("rolling", JsonUtil.GetString(listRolling[0], "tag", ""), "rolling prerelease preserved at top");

            // SelectPreferredRelease skips Linux-only prerelease and picks compatible Windows release
            List<Dictionary<string, object>> linuxFirst = new List<Dictionary<string, object>>
            {
                MakeDummyRelease("v0.6.78-beta.20261203.2", true, "tool-linux-amd64.tar.gz", "tool-darwin-arm64.tar.gz"),
                MakeDummyRelease("v0.6.77", false, "tool-windows-amd64.zip")
            };
            Dictionary<string, object> preferred = GitHubBackend.SelectPreferredRelease(linuxFirst, "便携安装");
            Assert.Equal("v0.6.77", JsonUtil.GetString(preferred, "tag", ""), "skips prerelease with no compatible windows assets");

            var dbx = new Dictionary<string, object>();
            GitHubBackend.RememberAsset(dbx, "DBX_0.6.77_x64-portable.zip", "v0.6.77");
            var toolsOnly = MakeDummyRelease("packages-v0.4.148", false, "dbx-cli-win32-x64.zip");
            var desktop = MakeDummyRelease("v0.6.78-beta.20261204.1", true,
                "dbx-web_0.6.78_x86_64-browser-static.zip", "DBX_0.6.78_arm64-portable.zip", "DBX_0.6.78_x64-portable.zip");
            var catalog = new List<Dictionary<string, object>> { toolsOnly, desktop };
            var saved = JsonUtil.ParseDict(JsonUtil.Stringify(dbx, false));
            Assert.IsTrue(GitHubBackend.SelectPreferredRelease(catalog, "便携安装", saved) == desktop, "skip releases for a different DBX component");
            var match = GitHubBackend.SelectAsset(saved, desktop, GitHubBackend.Candidates(desktop, "便携安装"), "便携安装");
            Assert.Equal("DBX_0.6.78_x64-portable.zip", JsonUtil.GetString(match, "name", ""), "match package variant across versions and restarts");
            Assert.IsTrue(GitHubBackend.SelectAsset(saved, toolsOnly, GitHubBackend.Candidates(toolsOnly, "便携安装"), "便携安装") == null,
                "missing portable build never selects CLI or web");

            // IsReleasePreview detects explicit flag and tag fallback
            Assert.IsTrue(GitHubBackend.IsReleasePreview(MakeDummyRelease("8.0.2", true, "v2rayN-windows-64-desktop.zip"), "8.0.2"), "explicit prerelease true");
            Assert.IsFalse(GitHubBackend.IsReleasePreview(MakeDummyRelease("7.25.6", false, "v2rayN-windows-64-desktop.zip"), "7.25.6"), "explicit prerelease false");
            Assert.IsTrue(GitHubBackend.IsReleasePreview(null, "v0.6.78-beta.20261203.2"), "fallback beta tag");
            Assert.IsTrue(GitHubBackend.IsReleasePreview(null, "rolling"), "fallback rolling tag");
            Assert.IsTrue(GitHubBackend.IsReleasePreview(null, "v1.5.24-preview.1"), "fallback preview tag");
            Assert.IsFalse(GitHubBackend.IsReleasePreview(null, "v1.2.3"), "stable semver not preview");

            SoftwareTableRow row = new SoftwareTableRow();
            Assert.Equal(Visibility.Collapsed, row.PreviewBadgeVisibility, "preview badge hidden initially");
            row.IsPreview = true;
            Assert.Equal(Visibility.Visible, row.PreviewBadgeVisibility, "preview badge visible when IsPreview=true");
        }

        private static void TestReleaseSessionIsolationAndRollback()
        {
            const string repo = "https://github.com/owner/tool";
            int requests = 0;
            Dictionary<string, object> saved = new Dictionary<string, object>
            {
                { "include_prerelease", true }, { "manager_last_check", 123.0 },
                { "manager_release", new List<object> { "v2-beta", "url", "digest" } }
            };
            ReleaseState state = new ReleaseState(saved, delegate(string repository, NetworkRoute route, bool preview)
            {
                Assert.Equal(repo, repository, "normalized repository");
                requests++;
                return new List<Dictionary<string, object>>
                {
                    MakeDummyRelease(preview ? "v2-beta" : "v1", preview, "tool-windows-amd64-setup.exe")
                };
            });
            ReleaseSession initial = state.Current;
            Dictionary<string, object> project = new Dictionary<string, object> { { "checks", "yesterday" }, { "latest", "v2-beta" } };
            Dictionary<string, object> portable = new Dictionary<string, object>
            {
                { "selected_version", "v2-beta" }, { "selected_prerelease", true }, { "selected_asset", "beta.zip" },
                { "preferred_asset", "tool.zip" }, { "local_version", "v1" }, { "latest_version", "v2-beta" }
            };
            Dictionary<string, object> installer = InstallerBackend.Refresh(new Dictionary<string, object>
            {
                { "repository", repo }, { "history", new List<object> { "download" } }, { "installed_id", "id" }
            }, null, initial, false);
            object originalCatalog = installer["release_catalog"];
            initial.Catalog(repo, null, false);
            Assert.Equal(1, requests, "installer and portable share session cache");
            bool persisted = false;
            Action save = delegate { persisted = true; state.WriteTo(saved); };
            Assert.IsFalse(state.SavePreferences(true, new[] { project }, new[] { portable }, new[] { installer }, save), "no change");
            Assert.IsTrue(persisted && state.Current == initial, "unrelated settings save preserves session");
            Assert.Throws(typeof(IOException), delegate
            {
                state.SavePreferences(false, new[] { project }, new[] { portable }, new[] { installer }, delegate
                {
                    Assert.IsFalse(installer.ContainsKey("release"), "invalidate before writing");
                    throw new IOException("write failed");
                });
            }, "propagate settings write failure");
            Assert.IsTrue(state.Current == initial && state.ManagerLastCheck == 123.0, "restore session and check time");
            Assert.Equal("v2-beta", state.ManagerRelease[0], "restore manager version");
            Assert.Equal("yesterday", (string)project["checks"], "restore project checks");
            Assert.Equal("beta.zip", (string)portable["selected_asset"], "restore portable selection");
            Assert.IsTrue(ReferenceEquals(originalCatalog, installer["release_catalog"]), "restore installer catalog");

            Assert.IsTrue(state.SavePreferences(false, new[] { project }, new[] { portable }, new[] { installer }, save), "switch to stable");
            Assert.IsTrue(saved["manager_release"] == null && saved["manager_last_check"] == null && !(bool)saved["include_prerelease"], "reset saved manager fields");
            Assert.IsTrue(project.Count == 0 && portable.Count == 2, "clear derived version fields");
            Assert.Equal("tool.zip", (string)portable["preferred_asset"], "retain asset preference");
            Assert.Equal("v1", (string)portable["local_version"], "retain local version");
            Assert.IsFalse(installer.ContainsKey("release_catalog") || installer.ContainsKey("release") || installer.ContainsKey("selected_asset"), "clear installer selection");
            Assert.Equal("id", (string)installer["installed_id"], "retain installed association");
            Assert.Equal(1, JsonUtil.GetList(installer, "history").Count, "retain download history");
            Assert.Equal("v1", (string)state.Current.Catalog(repo, null, false)[0]["tag"], "stable lookup");
            state.SavePreferences(true, new[] { project }, new[] { portable }, new[] { installer }, save);
            initial.Catalog(repo, null, true);
            Assert.IsFalse(initial == state.Current, "old result stays stale after switching back");
            state.Current.Catalog(repo, null, false);
            Assert.Equal(4, requests, "late old response cannot populate new session cache");
        }

        private static void TestProfileCatalogMigrationAndRestore()
        {
            using (TempDir temp = new TempDir())
            {
                const string repo = "https://github.com/owner/tool";
                const string assetName = "tool-windows-amd64-setup.exe";
                var selected = MakeDummyRelease("v1", false, assetName);
                var newest = MakeDummyRelease("v2", false, assetName);
                newest["notes"] = new string('x', 100000);
                var portable = new List<Dictionary<string, object>>
                {
                    new Dictionary<string, object>
                    {
                        { "repository", repo }, { "preserve", "data" }, { "selected_version", "v3" },
                        { "release_catalog", new List<object> { MakeDummyRelease("v3", false, "portable.zip") } }
                    }
                };
                var installers = InstallerBackend.LoadProfiles(new List<object>
                {
                    new Dictionary<string, object>
                    {
                        { "repository", repo }, { "installed_id", "installed" }, { "pinned", true },
                        { "release", selected }, { "release_catalog", new List<object> { newest } },
                        { "selected_asset", assetName }, { "preferred_asset", assetName },
                        { "history", new List<object> { new Dictionary<string, object> { { "version", "v1" } } } }
                    }
                }, null);
                var pending = new List<Dictionary<string, object>>();
                var store = new SoftwareProfileStore(temp.Path);
                store.Restore(portable, installers, false);
                Assert.IsTrue(store.HasLegacy && store.IsDirty, "embedded catalogs staged for migration");
                Assert.IsFalse(installers[0].ContainsKey("release_catalog"), "profile does not own catalog");
                Assert.Equal("", store.Flush(), "flush both catalog types");
                Assert.IsTrue(store.FinishMigration(), "migration ready for compact settings");
                var settings = new Dictionary<string, object>();
                store.WriteTo(settings, portable, pending, installers, false);
                string json = JsonUtil.Stringify(settings, true);
                Assert.IsTrue(json.Length < 2000 && !json.Contains("\"release_catalog\"") && !json.Contains("\"release\""), "settings exclude all release metadata");
                Assert.IsTrue(InstallerBackend.SelectedAsset(installers[0]) != null, "snapshot preserves live selection");

                var saved = JsonUtil.ParseDict(json);
                var restored = InstallerBackend.LoadProfiles(JsonUtil.GetList(saved, "installer_software"), null);
                var offline = new SoftwareProfileStore(temp.Path);
                offline.Restore(pending, restored, false);
                Assert.IsFalse(offline.HasLegacy || offline.IsDirty, "reload does not rewrite cached catalogs");
                Assert.Equal("v3", (string)offline.Portable.Get(repo, false, null)[0]["tag"], "same repo portable is isolated");
                Assert.Equal(0, offline.InstallerCatalog(restored[0], true).Count, "prerelease cache isolated");
                Assert.Equal(2, offline.InstallerCatalog(restored[0], false).Count, "selection outside old catalog retained");
                Assert.Equal("v1", JsonUtil.GetString(JsonUtil.GetDict(restored[0], "release"), "tag", ""), "older selection restored offline");
                Assert.Equal(assetName, (string)InstallerBackend.SelectedAsset(restored[0])["name"], "installer asset restored offline");
                Assert.Equal("installed", (string)restored[0]["installed_id"], "installed association retained");
                Assert.IsTrue((bool)restored[0]["pinned"] && JsonUtil.GetList(restored[0], "history").Count == 1, "pin and history retained");

                string cacheFile = offline.Installers.FilePathForKey(offline.Installers.Key(repo, false));
                File.WriteAllText(cacheFile, "invalid JSON");
                var missing = new SoftwareProfileStore(temp.Path);
                var profiles = InstallerBackend.LoadProfiles(JsonUtil.GetList(saved, "installer_software"), null);
                missing.Restore(pending, profiles, false);
                Assert.IsTrue(InstallerBackend.SelectedAsset(profiles[0]) == null, "corrupt cache is not trusted");
                Assert.Equal("v1", (string)profiles[0]["selected_version"], "retain tag on cache miss");
                var session = new ReleaseSession(false, delegate { return new List<Dictionary<string, object>> { newest }; });
                Assert.Throws(typeof(InvalidOperationException), delegate
                {
                    InstallerBackend.Refresh(profiles[0], null, session, false, true);
                }, "missing selected version cannot silently install another");
                var changed = new ReleaseSession(false, delegate
                {
                    return new List<Dictionary<string, object>> { MakeDummyRelease("v1", false, "other-setup.exe") };
                });
                Assert.Throws(typeof(InvalidOperationException), delegate
                {
                    InstallerBackend.Refresh(profiles[0], null, changed, false, true);
                }, "missing asset cannot silently select another");
                var updated = InstallerBackend.Refresh(profiles[0], null, session, false);
                Assert.IsTrue(missing.ApplyInstaller(profiles[0], updated, false), "explicit refresh repairs catalog");
                Assert.Equal("", missing.Flush(), "flush refreshed catalog");
                Assert.Equal("v2", (string)profiles[0]["selected_version"], "new selection replaces old tag");
            }
        }

        private static void TestProfileCacheFailureAndRecovery()
        {
            using (TempDir temp = new TempDir())
            {
                string blocked = Path.Combine(temp.Path, "installers");
                File.WriteAllText(blocked, "not a directory");
                var store = new SoftwareProfileStore(temp.Path);
                var empty = new List<Dictionary<string, object>>();
                var installers = InstallerBackend.LoadProfiles(null, new List<Dictionary<string, object>>
                {
                    new Dictionary<string, object>
                    {
                        { "repository", "https://github.com/owner/tool" },
                        { "release", MakeDummyRelease("v1", false, "tool.exe") }, { "selected_asset", "tool.exe" }
                    }
                });
                store.Restore(empty, installers, false);
                Assert.IsTrue(store.Flush().Length > 0 && !store.FinishMigration(), "failed migration can retry");
                var settings = new Dictionary<string, object> { { "log_height", 10L } };
                store.WriteTo(settings, empty, empty, installers, false);
                string path = Path.Combine(temp.Path, SettingsStore.SettingsFilename);
                SettingsStore.WriteSettings(path, JsonUtil.Stringify(settings, true));
                var saved = SettingsStore.ReadSettings(path, false, null, null);
                Assert.Equal(10L, (long)saved["log_height"], "settings can still be saved");
                var old = (Dictionary<string, object>)JsonUtil.GetList(saved, "installer_software")[0];
                Assert.IsTrue(old.ContainsKey("release") && old.ContainsKey("release_catalog"), "preserve embedded data until durable");
                File.Delete(blocked);
                Assert.Equal("", store.Flush(), "retry after restoring directory");
                Assert.IsTrue(store.FinishMigration(), "migration can now finish");
                store.WriteTo(settings, empty, empty, installers, false);
                Assert.IsFalse(JsonUtil.Stringify(settings, false).Contains("release_catalog"), "successful retry removes embedded data");
            }
        }

        private static void TestCoreAndBackendHardening()
        {
            // 1. ProcessRunner timeout
            string stdout, stderr;
            bool timedOut;
            int code = ProcessRunner.Run("cmd.exe", "/c \"ping -n 6 127.0.0.1 >nul\"", Path.GetTempPath(), 250, Encoding.UTF8, out stdout, out stderr, out timedOut);
            Assert.IsTrue(timedOut, "ProcessRunner reports timeout");
            Assert.Equal(-1, code, "ProcessRunner timeout exit code -1");

            // 2. FileSafety.GetFinalPath multi-level non-existent subdirectories
            using (TempDir td = new TempDir())
            {
                string deepPath = Path.Combine(td.Path, "sub1", "sub2", "leaf.txt");
                string resolvedRoot = FileSafety.GetFinalPath(td.Path);
                string resolvedDeep = FileSafety.GetFinalPath(deepPath);
                Assert.IsTrue(FileSafety.IsWithinRoot(resolvedRoot, resolvedDeep), "multi-level missing path within root");
                Assert.IsTrue(resolvedDeep.EndsWith("sub1\\sub2\\leaf.txt", StringComparison.OrdinalIgnoreCase), "multi-level tail preserved");

                // 3. ZipExtractHelper actual extracted byte limit
                string bigZip = Path.Combine(td.Path, "big.zip");
                using (ZipArchive z = ZipFile.Open(bigZip, ZipArchiveMode.Create))
                {
                    using (StreamWriter sw = new StreamWriter(z.CreateEntry("large.txt").Open()))
                    {
                        sw.Write(new string('X', 4096));
                    }
                }
                string extractStage = Path.Combine(td.Path, "extract");
                Directory.CreateDirectory(extractStage);
                Assert.Throws(typeof(InvalidOperationException), delegate
                {
                    ZipExtractHelper.ExtractZip(bigZip, extractStage, 100, 1024);
                }, "declared byte limit enforced");

                byte[] zipBytes = File.ReadAllBytes(bigZip);
                int centralDirectory = BitConverter.ToInt32(zipBytes, zipBytes.Length - 6);
                Assert.Equal(0x02014b50, BitConverter.ToInt32(zipBytes, centralDirectory), "central directory header");
                BitConverter.GetBytes(128).CopyTo(zipBytes, centralDirectory + 24);
                File.WriteAllBytes(bigZip, zipBytes);
                Assert.Throws(typeof(InvalidOperationException), delegate
                {
                    ZipExtractHelper.ExtractZip(bigZip, extractStage, 100, 1024);
                }, "actual byte limit enforced even when declared size is smaller");

                // 4. ReadInstalledMetadata software url/repo fallback
                string repoUrl = "https://github.com/owner/fallback-app";
                string metaContent = "{\"software\":{\"entry1\":{\"url\":\"" + repoUrl + "\",\"version\":\"v1.2.3\"}}}";
                File.WriteAllText(Path.Combine(td.Path, PortableBackend.MetadataFilename), metaContent, Encoding.UTF8);
                Dictionary<string, string> metaRead = PortableBackend.ReadInstalledMetadata(td.Path, null);
                Assert.IsTrue(metaRead != null && metaRead["version"] == "v1.2.3", "SoftwareRecords fallback reads url");

                // 5. BackupManager static regex matching
                string bValid = Path.Combine(td.Path, BackupManager.PortableBackupPrefix(repoUrl) + Guid.NewGuid().ToString("N"));
                string bInvalid = Path.Combine(td.Path, BackupManager.PortableBackupPrefix(repoUrl) + "not-hex");
                Directory.CreateDirectory(bValid);
                Directory.CreateDirectory(bInvalid);
                List<string> foundBackups = BackupManager.BackupDirectories(td.Path, "portable", repoUrl, false);
                Assert.Equal(1, foundBackups.Count, "static regex matches valid 32-hex portable backup only");
            }

            // 6. JsonUtil depth guard & YAML edge cases
            string deepJson = new string('[', 80) + "1" + new string(']', 80);
            Assert.Throws(typeof(FormatException), delegate
            {
                JsonUtil.Parse(deepJson);
            }, "JsonParser rejects excessive nesting");

            string yamlHost;
            int yamlPort;
            JsonUtil.ParseSimpleCliYaml("server:\n  host: \"127.0.0.1\"\n  port: 8317\n", out yamlHost, out yamlPort);
            Assert.Equal("127.0.0.1", yamlHost, "quoted yaml host");
            Assert.Equal(8317, yamlPort, "nested yaml port");
        }
    }
}
