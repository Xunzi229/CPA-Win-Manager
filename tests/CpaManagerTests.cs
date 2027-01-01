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
using System.Threading.Tasks;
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
            if (args.Length == 1 && args[0] == "--portable-test-process")
            {
                Console.ReadLine();
                return 0;
            }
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
                new KeyValuePair<string, Action>("TypedTaskCancellation", TestTypedTaskCancellation),
                new KeyValuePair<string, Action>("BoundedWorkScheduler", TestBoundedWorkScheduler),
                new KeyValuePair<string, Action>("OperationFailureClassification", TestOperationFailureClassification),
                new KeyValuePair<string, Action>("ScopedOperationLog", TestScopedOperationLog),
                new KeyValuePair<string, Action>("TaskFailureDelivery", TestTaskFailureDelivery),
                new KeyValuePair<string, Action>("DispatcherEventBatches", TestDispatcherEventBatches),
                new KeyValuePair<string, Action>("CrossPageCancellation", TestCrossPageCancellation),
                new KeyValuePair<string, Action>("TaskCenterQueueAndControls", TestTaskCenterQueue),
                new KeyValuePair<string, Action>("TaskCenterRetryAndHistory", TestTaskCenterRetry),
                new KeyValuePair<string, Action>("TaskCenterDownloadSelection", TestTaskCenterDownload),
                new KeyValuePair<string, Action>("NetworkCancellation", TestNetworkCancellation),
                new KeyValuePair<string, Action>("TypedProfileRoundTrip", TestTypedProfileRoundTrip),
                new KeyValuePair<string, Action>("TypedReleaseCompatibility", TestTypedReleaseCompatibility),
                new KeyValuePair<string, Action>("SoftwareProfileLookup", TestSoftwareProfileLookup),
                new KeyValuePair<string, Action>("ThemeResourceDictionaryLoads", TestThemeLoading),
                new KeyValuePair<string, Action>("ManagerSettingsTransactions", ViewModelTests.SettingsTransactions),
                new KeyValuePair<string, Action>("ProjectStateAndVersions", ViewModelTests.ProjectStateAndVersions),
                new KeyValuePair<string, Action>("ProjectProgressAndCancellation", ViewModelTests.ProjectProgressAndCancellation),
                new KeyValuePair<string, Action>("ManagerCheckLifecycle", ViewModelTests.ManagerCheckLifecycle),
                new KeyValuePair<string, Action>("ManagerRestartGuards", ViewModelTests.ManagerRestartGuards),
                new KeyValuePair<string, Action>("ManagerUpdateBindings", ViewModelTests.ManagerUpdateBindings),
                new KeyValuePair<string, Action>("PageNavigationAndTaskRouting", NavigationTests.PageNavigationAndTaskRouting),
                new KeyValuePair<string, Action>("WindowInteractionOwnership", NavigationTests.WindowInteractionOwnership),
                new KeyValuePair<string, Action>("CloseRetryAndCleanup", NavigationTests.CloseRetryAndCleanup),
                new KeyValuePair<string, Action>("PortableTasksViewModel", TestPortableTasksViewModel),
                new KeyValuePair<string, Action>("InstallerTasksViewModel", TestInstallerTasksViewModel),
                new KeyValuePair<string, Action>("PrereleaseOnce", TestPrereleaseOnce),
                new KeyValuePair<string, Action>("SoftwareTaskPanelBindings", TestSoftwareTaskPanelBindings),
                new KeyValuePair<string, Action>("ProfileAutoSave", TestProfileAutoSave),
                new KeyValuePair<string, Action>("ZipFallbackAndSecurity", TestZipFallbackAndSecurity),
                new KeyValuePair<string, Action>("GitHubRepoRedirectParsing", TestGitHubRepoRedirectParsing),
                new KeyValuePair<string, Action>("LogPanelTaskControlsAndCancel", TestLogPanelTaskControlsAndCancel),
                new KeyValuePair<string, Action>("PrereleaseSelectionAndComparison", TestPrereleaseSelectionAndComparison),
                new KeyValuePair<string, Action>("ReleaseSessionIsolationAndRollback", TestReleaseSessionIsolationAndRollback),
                new KeyValuePair<string, Action>("ProfileCatalogMigrationAndRestore", TestProfileCatalogMigrationAndRestore),
                new KeyValuePair<string, Action>("ProfileCacheFailureAndRecovery", TestProfileCacheFailureAndRecovery),
                new KeyValuePair<string, Action>("CoreAndBackendHardening", TestCoreAndBackendHardening),
                new KeyValuePair<string, Action>("WindowCloseWaitsForCommit", TestWindowCloseWaitsForCommit)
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

            List<string> tabs = AppConfig.ParseTabKeys(new List<object> { "package", "unknown", "cli", "cli" });
            Assert.Equal(2, tabs.Count, "visible tabs count");
            Assert.Equal("package", tabs[0], "preserve saved tab order 0");
            Assert.Equal("cli", tabs[1], "preserve saved tab order 1");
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

        private static Process StartPortableTestProcess(string path)
        {
            File.Copy(typeof(TestRunner).Assembly.Location, path, true);
            return Process.Start(new ProcessStartInfo(path, "--portable-test-process")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                CreateNoWindow = true
            });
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
                    using (StreamWriter sw = new StreamWriter(z.CreateEntry("AppRoot/data/keep.exe").Open())) sw.Write("OVERWRITE_PROTECTED_EXE");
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

                        string movedRepo = "https://github.com/new-owner/tool";
                        PortableBackend.MigrateRepository(sharedTarget, movedRepo, old => null, delegate { });
                        Assert.Equal("v1.0.0", PortableBackend.LocalVersion(sharedTarget, repo), "same name alone cannot transfer ownership");
                        PortableBackend.MigrateRepository(sharedTarget, movedRepo, old => movedRepo, delegate { });
                        Assert.Equal("v1.0.0", PortableBackend.LocalVersion(sharedTarget, movedRepo), "migrated installation remains upgradable");

                        Dictionary<string, object> asset2 = new Dictionary<string, object>
                        {
                            { "name", "app-v2.zip" },
                            { "url", dlUrl2 },
                            { "size", (long)zip2Bytes.Length },
                            { "digest", "sha256:" + FileSafety.Sha256Hex(zip2Bytes) }
                        };
                        Dictionary<string, object> rel2 = new Dictionary<string, object>
                        {
                            { "repository", movedRepo },
                            { "tag", "v2.0.0" },
                            { "assets", new List<object> { asset2 } }
                        };
                        using (Process sibling = StartPortableTestProcess(Path.Combine(sharedTarget, "other.exe")))
                        using (Process preserved = StartPortableTestProcess(Path.Combine(sharedTarget, "data", "keep.exe")))
                        using (Process target = StartPortableTestProcess(Path.Combine(sharedTarget, "app.exe")))
                        {
                            try
                            {
                                PortableBackend.Install(rel2, asset2, sharedTarget, "config.txt;data", new NetworkRoute("", "", false, null), null, null, 1);
                                Assert.IsTrue(target.HasExited, "ZIP update stops the replaced executable");
                                Assert.IsFalse(sibling.HasExited, "ZIP update leaves other software running");
                                Assert.IsFalse(preserved.HasExited, "ZIP update leaves protected executables running");
                            }
                            finally
                            {
                                foreach (Process process in new[] { target, preserved, sibling })
                                {
                                    process.StandardInput.Close();
                                    process.WaitForExit(5000);
                                }
                            }
                        }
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
                batch.RunInstaller(new SoftwareProfile(profile), InstallerAction.Install, dlDir, new List<InstalledRecord>(),
                    delegate(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile current)
                    {
                        if (message.Kind == SoftwareEventKind.Error) throw new Exception("Unexpected installer error: " + message.Text);
                        if (message.Kind != SoftwareEventKind.Downloaded) return;
                        Assert.IsTrue(ReferenceEquals(profile, current.Data), "same row after preference change");
                        download = message.Download;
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
            tasks.Submit("p", "r1", SoftwareJobKind.Check,
                delegate(Action<SoftwareTaskEvent> emit, DownloadControl ctrl) { emit(SoftwareTaskEvent.Log("ok")); },
                delegate(SoftwareJob job, SoftwareTaskEvent message) { if (message.Kind == SoftwareEventKind.Log && message.Text == "ok") completed = true; });
            for (int i = 0; i < 40 && !completed; i++)
            {
                Thread.Sleep(25);
                tasks.Drain();
            }
            Assert.IsTrue(completed, "tasks drained");
        }

        private static void DrainSoftwareTasks(SoftwareTasks tasks)
        {
            DrainUntil(tasks, () => !tasks.HasPage("custom") && !tasks.HasPage("installers"));
        }

        private static void DrainUntil(SoftwareTasks tasks, Func<bool> complete)
        {
            Stopwatch wait = Stopwatch.StartNew();
            while (!complete())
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
            var portableProfile = new SoftwareProfile(portable);
            var installerProfile = new SoftwareProfile(installer);
            var portableEvents = new List<SoftwareEventKind>();
            var installerEvents = new List<SoftwareEventKind>();
            SoftwareTaskHandler handle = delegate(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile current)
            {
                if (message.Kind == SoftwareEventKind.Error) throw new Exception("Unexpected software task error: " + message.Text);
                if (message.Kind == SoftwareEventKind.Catalog)
                {
                    Assert.IsTrue(ReferenceEquals(current.Data, portable), "resolved portable row");
                    Assert.Equal("v1", message.Catalog.Tags()[0], "portable catalog payload");
                }
                if (message.Kind == SoftwareEventKind.InstallerRefresh)
                {
                    Assert.IsTrue(ReferenceEquals(current.Data, installer), "resolved installer row");
                    Assert.Equal("v1", message.Refresh.Selection.Tag, "installer selection");
                }
                if (message.Kind == SoftwareEventKind.StaleRelease)
                    Assert.IsTrue(message.Catalog == null && message.Refresh == null, "stale event cannot carry release data");
                (job.Page == "custom" ? portableEvents : installerEvents).Add(message.Kind);
            };
            var portableBatch = new SoftwareTaskBatch(tasks, "custom", custom, releases, null, 2, true);
            var installerBatch = new SoftwareTaskBatch(tasks, "installers", installers, releases, null, 2, true);
            Assert.IsTrue(portableBatch.CheckPortable(portableProfile, handle), "first row accepted");
            Assert.IsFalse(portableBatch.CheckPortable(portableProfile, handle), "duplicate rejected");
            Assert.IsTrue(installerBatch.RunInstaller(installerProfile, InstallerAction.Check, "", installed, handle), "same id on other page accepted");
            DrainSoftwareTasks(tasks);
            Assert.Equal(1, requests, "batch checks share the release cache");
            Assert.IsTrue(portableEvents.Contains(SoftwareEventKind.Catalog) && installerEvents.Contains(SoftwareEventKind.InstallerRefresh), "both results delivered");
            Assert.IsFalse(installer.ContainsKey("release"), "worker never mutates the UI profile");

            portableEvents.Clear();
            installerEvents.Clear();
            new SoftwareTaskBatch(tasks, "custom", custom, releases, null, 2, false).CheckPortable(portableProfile, handle);
            new SoftwareTaskBatch(tasks, "installers", installers, releases, null, 2, false).RunInstaller(installerProfile, InstallerAction.Check, "", installed, handle);
            var projects = new List<Dictionary<string, object>>();
            releases.SavePreferences(true, projects, custom, installers, delegate { });
            releases.SavePreferences(false, projects, custom, installers, delegate { });
            DrainSoftwareTasks(tasks);
            Assert.Equal(3, requests, "individual checks bypass the cache");
            Assert.IsTrue(portableEvents.Contains(SoftwareEventKind.StaleRelease) && installerEvents.Contains(SoftwareEventKind.StaleRelease), "reject both old sessions");
            Assert.IsFalse(portableEvents.Contains(SoftwareEventKind.Catalog) || installerEvents.Contains(SoftwareEventKind.InstallerRefresh), "no stale payload reaches pages");
            Assert.IsTrue(portableEvents.Contains(SoftwareEventKind.Done) && installerEvents.Contains(SoftwareEventKind.Done), "stale jobs still finish");

            portableEvents.Clear();
            installerEvents.Clear();
            new SoftwareTaskBatch(tasks, "custom", custom, releases, null, 2, true).CheckPortable(portableProfile, handle);
            new SoftwareTaskBatch(tasks, "installers", installers, releases, null, 2, true).RunInstaller(installerProfile, InstallerAction.Check, "", installed, handle);
            portable["repository"] = "https://github.com/owner/other";
            tasks.CancelPage("installers");
            DrainSoftwareTasks(tasks);
            Assert.IsTrue(portableEvents.Contains(SoftwareEventKind.StaleRelease) && !portableEvents.Contains(SoftwareEventKind.Catalog), "reject changed repository");
            Assert.IsTrue(installerEvents.Contains(SoftwareEventKind.Cancelled) && !installerEvents.Contains(SoftwareEventKind.Started), "queued cancellation is page-local");
        }

        private static void TestTypedTaskCancellation()
        {
            var tasks = new SoftwareTasks(1);
            var events = new List<SoftwareEventKind>();
            var result = new InstallerDownloadResult(new Dictionary<string, object>(), "cached.exe", false);
            tasks.Submit("installers", "row", SoftwareJobKind.Download,
                delegate(Action<SoftwareTaskEvent> emit, DownloadControl control)
                {
                    control.RequestCancel();
                    emit(SoftwareTaskEvent.Progress(50, "late progress"));
                    emit(SoftwareTaskEvent.Downloaded(result));
                    control.CheckCancel();
                },
                delegate(SoftwareJob job, SoftwareTaskEvent message)
                {
                    events.Add(message.Kind);
                    if (message.Kind == SoftwareEventKind.Downloaded)
                        Assert.IsTrue(ReferenceEquals(result, message.Download), "completed download retains typed payload");
                });
            DrainSoftwareTasks(tasks);
            Assert.Equal(5, events.Count, "suppress cancelled progress only");
            Assert.IsTrue(events[0] == SoftwareEventKind.Queued && events[1] == SoftwareEventKind.Started, "queue lifecycle order");
            Assert.IsTrue(events[2] == SoftwareEventKind.Downloaded && events[3] == SoftwareEventKind.Cancelled &&
                events[4] == SoftwareEventKind.Done, "committed result arrives before cancellation and cleanup");
        }

        private static void TestOperationFailureClassification()
        {
            Assert.Equal(FailureKind.Cancelled, OperationFailure.FromException(new DownloadCancelled("stop")).Kind, "download cancellation");
            Assert.Equal(FailureKind.Cancelled, OperationFailure.FromException(new AggregateException(new TaskCanceledException())).Kind, "aggregate cancellation");
            var mixed = new AggregateException(new TaskCanceledException(), new UnauthorizedAccessException("restricted"));
            Assert.Equal(FailureKind.Permission, OperationFailure.FromException(mixed).Kind, "do not hide a real error behind cancellation");
            Assert.Equal(FailureKind.Timeout, OperationFailure.FromException(new WebException("slow", WebExceptionStatus.Timeout)).Kind, "network timeout");
            Assert.Equal(FailureKind.Network, OperationFailure.FromException(new HttpStatusException("https://example.com/", 403, "forbidden")).Kind, "HTTP response");
            Assert.Equal(FailureKind.Storage, OperationFailure.FromException(new BackupCleanupError(2, new List<string> { "busy" })).Kind, "partial cleanup");
            Assert.Equal(FailureKind.Validation, OperationFailure.FromException(new FormatException("invalid")).Kind, "bad input");
            Assert.Equal(FailureKind.System, OperationFailure.FromException(new System.ComponentModel.Win32Exception(2)).Kind, "native error");
            Assert.Equal(FailureKind.Operation, OperationFailure.FromException(new InvalidOperationException("failed")).Kind, "domain error");
            Assert.Equal(FailureKind.Unexpected, OperationFailure.FromException(new Exception()).Kind, "fallback");
        }

        private static void TestScopedOperationLog()
        {
            var entries = new List<LogEntry>();
            var notifications = new List<string>();
            var log = new OperationLog("管理器", entries.Add, (title, message) => notifications.Add(title + "：" + message));
            var settings = log.ForSource("设置");
            log.Info("  ");
            log.Info("第一行\r\n\r第二行");
            string[] lines = entries[0].Format().Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length, "skip blank lines");
            Assert.IsTrue(lines[0].EndsWith("[信息] [管理器] 第一行") && lines[1].EndsWith("[信息] [管理器] 第二行"), "prefix every line");
            Assert.Equal(lines[0].Substring(0, 8), lines[1].Substring(0, 8), "single timestamp per record");
            string status = settings.Report("保存失败", new InvalidOperationException("无法保存", new IOException("file locked")));
            Assert.Equal("保存失败：无法保存", status, "short status keeps outer context");
            Assert.IsTrue(entries[1].Format().Contains("[错误] [设置] [文件] 保存失败：无法保存（原因：file locked）"), "log includes root cause");
            settings.Report("配置", new ArgumentException("格式无效"));
            Assert.Equal(LogLevel.Warning, entries[2].Level, "validation is a warning");
            settings.Report(null, new OperationCanceledException("cancel"), true);
            Assert.Equal(LogLevel.Info, entries[3].Level, "cancellation is informational");
            Assert.Equal(0, notifications.Count, "silent save and cancellation never notify");
            settings.Report("保存失败", new UnauthorizedAccessException("denied"), true);
            Assert.Equal(1, notifications.Count, "single explicit notification");
            Assert.Equal("设置 保存失败：denied", notifications[0], "scoped notification");
            Assert.Equal(5, entries.Count, "each report logs once");
            string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.exe");
            Assert.IsFalse(DesktopActions.Open(log, missing, "打开失败", text => status = text), "missing file not launched");
            Assert.IsTrue(status.Contains(missing) && entries[5].Category == FailureKind.Storage && notifications.Count == 1, "inline shell failure");
        }

        private static void TestTaskFailureDelivery()
        {
            var tasks = new SoftwareTasks(1);
            var messages = new List<SoftwareTaskEvent>();
            int done = 0;
            Action<SoftwareJob, SoftwareTaskEvent> receive = delegate(SoftwareJob job, SoftwareTaskEvent message)
            {
                if (message.Failure != null) messages.Add(message);
                if (message.Kind == SoftwareEventKind.Done) done++;
            };
            tasks.Submit("custom", "failed", SoftwareJobKind.Check, delegate
            {
                throw new InvalidOperationException("检查失败", new WebException("offline"));
            }, receive);
            tasks.Submit("custom", "cancelled", SoftwareJobKind.Check, delegate { throw new OperationCanceledException(); }, receive);
            DrainSoftwareTasks(tasks);
            Assert.Equal(2, done, "error and cancellation both release their slot");
            Assert.Equal(2, messages.Count, "one failure event per job");
            Assert.IsTrue(messages[0].Kind == SoftwareEventKind.Error && messages[0].Failure.Kind == FailureKind.Network, "typed worker failure reaches UI");
            Assert.Equal("检查失败", messages[0].Text, "preserve software event message");
            Assert.IsTrue(messages[1].Kind == SoftwareEventKind.Cancelled && messages[1].Failure.IsCancelled, "standard cancellation maps to cancelled");
        }

        private static void TestBoundedWorkScheduler()
        {
            var scheduler = new WorkScheduler(1);
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                Task<bool> first = scheduler.Run(delegate
                {
                    started.Set();
                    return release.Wait(5000) && TaskScheduler.Current == TaskScheduler.Default;
                });
                Assert.IsTrue(started.Wait(3000), "first worker started");
                Task<bool> next = scheduler.Run(() => first.IsCompleted);
                try { Assert.IsFalse(next.Wait(100), "parallelism capped while first worker is busy"); }
                finally { release.Set(); }
                Assert.IsTrue(next.Wait(3000) && next.Result, "queued work resumes in order");
                Assert.IsTrue(first.Result, "nested tasks do not inherit the limited scheduler");
            }
        }

        private static void TestDispatcherEventBatches()
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timeout.Tick += delegate { frame.Continue = false; };
            int posts = 0, received = 0;
            bool ordered = true;
            var queue = new TaskEventQueue<int>(drain =>
            {
                Interlocked.Increment(ref posts);
                dispatcher.BeginInvoke(DispatcherPriority.Background, drain);
            }, value =>
            {
                ordered &= dispatcher.CheckAccess() && value == received;
                if (++received == 100) frame.Continue = false;
            });
            try
            {
                Task producer = Task.Run(delegate
                {
                    for (int index = 0; index < 100; index++) queue.Enqueue(index);
                });
                Assert.IsTrue(producer.Wait(3000), "worker never waits for the UI thread");
                Assert.Equal(1, posts, "burst schedules only one dispatcher callback");
                timeout.Start();
                Dispatcher.PushFrame(frame);
                Assert.IsTrue(ordered && received == 100 && posts > 1, "ordered UI delivery yields between batches");
                queue.Enqueue(100);
                queue.Dispose();
                queue.Enqueue(101);
                queue.Drain();
                Assert.Equal(100, received, "disposed queue drops pending and late events");
            }
            finally { timeout.Stop(); queue.Dispose(); }
        }

        private static void TestCrossPageCancellation()
        {
            var tasks = new SoftwareTasks(1);
            var events = new List<string>();
            Action<SoftwareJob, SoftwareTaskEvent> record = (job, message) => events.Add(job.RowId + ":" + message.Kind);
            using (var started = new ManualResetEventSlim())
            {
                tasks.Submit("custom", "first", SoftwareJobKind.Download, delegate(Action<SoftwareTaskEvent> emit, DownloadControl control)
                {
                    control.Pause();
                    started.Set();
                    control.CheckCancel();
                }, record);
                Assert.IsTrue(started.Wait(3000), "first download paused");
                tasks.Submit("custom", "waiting", SoftwareJobKind.Download, delegate { throw new Exception("must not run"); }, record);
                tasks.Submit("installers", "other", SoftwareJobKind.Download, delegate { }, record);
                Assert.IsFalse(events.Contains("other:Started"), "only one active software download");
                Assert.IsTrue(tasks.CancelPage("custom"), "cancel active and waiting jobs together");
                Assert.IsFalse(tasks.Contains("custom", "waiting"), "remove waiting job immediately");
                DrainSoftwareTasks(tasks);
                Assert.Equal("first:Queued,first:Started,waiting:Queued,other:Queued,waiting:Cancelled,waiting:Done,first:Cancelled,first:Done,other:Started,other:Done",
                    string.Join(",", events), "cancelled jobs finish exactly once and other page continues");
            }
        }

        private static void TestTaskCenterQueue()
        {
            var queue = new SoftwareTasks(1);
            var session = TestSession(queue, new ReleaseState(new Dictionary<string, object>(), null));
            var center = new TaskCenterViewModel(() => false);
            var log = new OperationLog("test", delegate { }, null);
            var portable = new PortableTasksViewModel(session, new List<Dictionary<string, object>>(), log) { Center = center };
            var installers = new InstallerTasksViewModel(session, new List<Dictionary<string, object>>(), log) { Center = center };
            var profile = new SoftwareProfile(new Dictionary<string, object> { { "name", "Test" }, { "id", "one" } });
            var panel = new TaskCenterPanel(center, delegate { });
            var started = new List<string>();
            Action<SoftwareJob, SoftwareTaskEvent> receive = delegate(SoftwareJob job, SoftwareTaskEvent message)
            {
                if (message.Kind == SoftwareEventKind.Started) started.Add(job.Key);
                SoftwareTasksViewModel model = job.Page == "custom" ? (SoftwareTasksViewModel)portable : installers;
                model.Handle(job, message, profile);
            };
            using (var release = new ManualResetEventSlim())
            using (var committing = new ManualResetEventSlim())
            using (var finish = new ManualResetEventSlim())
            {
                queue.Submit("custom", "one", SoftwareJobKind.Download, delegate(Action<SoftwareTaskEvent> emit, DownloadControl control)
                {
                    release.Wait(5000);
                    control.CheckCancel();
                }, receive);
                queue.Submit("custom", "middle", SoftwareJobKind.Download, delegate { throw new Exception("cancelled job started"); }, receive);
                queue.Submit("installers", "one", SoftwareJobKind.Download, delegate(Action<SoftwareTaskEvent> emit, DownloadControl control)
                {
                    control.BeginCommit();
                    committing.Set();
                    finish.Wait(5000);
                    emit(SoftwareTaskEvent.Downloaded(new InstallerDownloadResult(profile.Data, "tool.exe", false)));
                }, receive);
                try
                {
                    var active = center.Items[0];
                    var waiting = center.Items[1];
                    var other = center.Items[2];
                    Assert.IsTrue(center.ButtonLabel.Contains("3") && waiting.State == "排队中" && !waiting.CanPause, "shared queue with running and waiting states");
                    panel.Measure(new Size(758, 400));
                    panel.Arrange(new Rect(0, 0, 758, 400));
                    panel.UpdateLayout();
                    var layout = (System.Windows.Controls.DockPanel)panel.Child;
                    var body = (System.Windows.Controls.Grid)layout.Children[2];
                    var table = (System.Windows.Controls.DataGrid)body.Children[0];
                    var presenter = (System.Windows.Controls.ContentPresenter)table.Columns[5].GetCellContent(active);
                    var buttons = (System.Windows.Controls.StackPanel)System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0);
                    var pause = (System.Windows.Controls.Button)buttons.Children[0];
                    Assert.IsTrue(pause.Command == active.PauseCommand && pause.Visibility == Visibility.Visible, "visible pause button bound to the running task");
                    pause.Command.Execute(null);
                    Assert.IsTrue(portable.IsPaused && active.PauseLabel == "继续" && !other.CanPause, "pause targets only the current download");
                    active.PauseCommand.Execute(null);
                    Assert.IsFalse(portable.IsPaused, "resume via task center");
                    var old = queue.GetJob("custom", "middle");
                    waiting.CancelCommand.Execute(null);
                    Assert.IsTrue(waiting.Outcome == TaskOutcome.Cancelled && !waiting.CanRetry && !queue.Contains("custom", "middle"), "only the waiting row removed");
                    Assert.IsTrue(queue.Contains("custom", "one") && queue.Contains("installers", "one"), "same page and other page preserved");
                    queue.Submit("custom", "middle", SoftwareJobKind.Download, delegate { }, receive);
                    Assert.IsFalse(queue.Cancel(old), "stale button cannot cancel a replacement job");
                    center.ClearCommand.Execute(null);
                    Assert.Equal(3, center.Items.Count, "clear history keeps live tasks");
                    active.CancelCommand.Execute(null);
                    release.Set();
                    DrainUntil(queue, () => committing.IsSet);
                    Assert.IsTrue(!other.CanCancel && !other.CanPause && other.State == "写入中", "no controls in commit phase");
                    other.CancelCommand.Execute(null);
                    Assert.IsFalse(queue.GetJob("installers", "one").CancelRequested, "commit cannot be cancelled by the row");
                    finish.Set();
                    DrainSoftwareTasks(queue);
                    Assert.IsTrue(active.Outcome == TaskOutcome.Cancelled && other.Outcome == TaskOutcome.Success &&
                        other.Detail.Contains("安装包已就绪"), "distinguish cancellation and prepared package");
                    Assert.Equal("custom\0one,installers\0one,custom\0middle", string.Join(",", started), "remaining jobs keep their order");
                    Assert.IsTrue(center.Summary.Contains("成功 2") && center.Summary.Contains("已取消 1"), "summarize completed tasks");
                }
                finally
                {
                    release.Set();
                    finish.Set();
                    queue.CancelPage("custom");
                    queue.CancelPage("installers");
                    DrainSoftwareTasks(queue);
                }
            }
        }

        private static void TestTaskCenterRetry()
        {
            int requests = 0;
            var queue = new SoftwareTasks(1);
            var releases = new ReleaseState(new Dictionary<string, object>(), delegate
            {
                if (Interlocked.Increment(ref requests) == 1) throw new IOException("offline");
                return new List<Dictionary<string, object>> { MakeDummyRelease("v1", false, "tool.zip") };
            });
            bool blocked = false;
            var center = new TaskCenterViewModel(() => blocked);
            var row = new Dictionary<string, object> { { "id", "tool" }, { "name", "Tool" }, { "repository", "https://github.com/owner/tool" } };
            var rows = new List<Dictionary<string, object>> { row, new Dictionary<string, object> { { "id", "empty" }, { "name", "Empty" } } };
            var model = new PortableTasksViewModel(TestSession(queue, releases), rows, new OperationLog("test", delegate { }, null)) { Center = center };
            model.Check(true, null);
            DrainSoftwareTasks(queue);
            var failed = center.Items[0];
            Assert.IsTrue(failed.CanRetry && failed.Detail == "offline" && center.Summary.Contains("跳过 1"), "failure and preflight skip are distinct");
            blocked = true;
            failed.RetryCommand.Execute(null);
            Assert.IsFalse(model.Checking, "no submissions during shutdown or manager update");
            blocked = false;
            row["repository"] = "https://github.com/owner/different";
            center.RetryFailedCommand.Execute(null);
            Assert.IsFalse(model.Checking, "do not retry a different repository");
            row["repository"] = "https://github.com/owner/tool";
            center.RetryFailedCommand.Execute(null);
            Assert.IsTrue(model.Checking && !failed.CanRetry, "retry consumed exactly once");
            DrainSoftwareTasks(queue);
            Assert.IsTrue(requests == 2 && center.Items[0].Outcome == TaskOutcome.Success && !center.RetryFailedCommand.CanExecute(null), "only failed checks retry");
            var profile = new SoftwareProfile(row);
            queue.Submit("custom", profile.Id, SoftwareJobKind.Download, delegate { throw new IOException("installation failed"); },
                (job, message) => model.Handle(job, message, profile));
            DrainSoftwareTasks(queue);
            Assert.IsTrue(center.Items[0].Outcome == TaskOutcome.Failed && !center.Items[0].CanRetry, "never replay installation");
            for (int i = 0; i < 205; i++) center.Skip(model, profile, "下载", "无需下载");
            Assert.Equal(200, center.Items.Count, "bounded history");
            center.ClearCommand.Execute(null);
            Assert.IsTrue(center.Empty && center.Summary.Contains("跳过 0"), "clear resets counts");
        }

        private static void TestTaskCenterDownload()
        {
            using (var temp = new TempDir())
            {
                const string asset = "tool-setup-1.0.exe";
                File.WriteAllBytes(Path.Combine(temp.Path, asset), new byte[1024]);
                var row = new Dictionary<string, object> {
                    { "id", "tool" }, { "name", "Tool" }, { "repository", "https://github.com/owner/tool" },
                    { "selected_version", "v1.0" }, { "selected_asset", asset }
                };
                int requests = 0, launches = 0;
                var releases = new ReleaseState(new Dictionary<string, object>(), delegate
                {
                    if (Interlocked.Increment(ref requests) == 1) throw new IOException("offline");
                    return new List<Dictionary<string, object>> {
                        MakeDummyRelease("v2.0", false, "tool-setup-2.0.exe"), MakeDummyRelease("v1.0", false, asset)
                    };
                });
                var queue = new SoftwareTasks(1);
                var center = new TaskCenterViewModel(() => false);
                var model = new InstallerTasksViewModel(TestSession(queue, releases), new List<Dictionary<string, object>> { row },
                    new OperationLog("test", delegate { }, null)) { Center = center };
                string directory = temp.Path;
                model.CurrentDirectory = () => directory;
                model.LaunchRequested += delegate { launches++; };
                model.SaveHistory = profile => true;
                model.Run(InstallerAction.Download, true, null, directory);
                DrainSoftwareTasks(queue);
                var failed = center.Items[0];
                Assert.IsTrue(failed.CanRetry, "download-only failure can retry");
                directory = temp.Path + "-changed";
                failed.RetryCommand.Execute(null);
                directory = temp.Path;
                row["selected_asset"] = "different.exe";
                failed.RetryCommand.Execute(null);
                row["selected_asset"] = asset;
                row["selected_version"] = "v2.0";
                failed.RetryCommand.Execute(null);
                Assert.IsFalse(model.PendingDownloads, "refuse changed folder, asset or version");
                row["selected_version"] = "v1.0";
                failed.RetryCommand.Execute(null);
                DrainSoftwareTasks(queue);
                Assert.IsTrue(center.Items[0].Outcome == TaskOutcome.Success && center.Items[0].Detail.Contains("已就绪"), "download retried successfully");
                Assert.IsTrue(requests == 2 && launches == 0 && new SoftwareProfile(row).SelectedVersion == "v1.0", "retry pins the old selection and never launches");
            }
        }

        private static void TestNetworkCancellation()
        {
            using (var reading = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var control = new DownloadControl())
            using (var server = new MiniHttpServer(delegate(string path, Dictionary<string, string> headers, Stream stream)
            {
                byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\na");
                stream.Write(response, 0, response.Length);
                stream.Flush();
                release.Wait(10000);
            }))
            {
                var original = new NetworkRoute("", "", false, null);
                var route = original.WithControl(control).WithReport(null).WithoutMirror(null);
                Assert.IsTrue(original.Control == null && ReferenceEquals(control, route.Control), "per-job control survives route copies");
                string url = "http://127.0.0.1:" + server.Port + "/slow";
                Task<bool> worker = Task.Run(delegate
                {
                    try
                    {
                        using (var response = HttpEngine.Open(url, route, "test", null, 10000))
                        {
                            var buffer = new byte[1];
                            if (response.Read(buffer) != 1) return false;
                            reading.Set();
                            response.Read(buffer);
                        }
                        return false;
                    }
                    catch (DownloadCancelled) { return true; }
                });
                try
                {
                    Assert.IsTrue(reading.Wait(5000), "received first response byte");
                    Assert.IsFalse(worker.Wait(100), "second byte pending");
                    control.RequestCancel();
                    Assert.IsTrue(worker.Wait(3000) && worker.Result, "interrupt blocked response body read");
                    Assert.Throws(typeof(DownloadCancelled), () => HttpEngine.ReadReleaseText(url, route, "test"), "no release retry after cancel");
                    Assert.Equal(1, server.Requests.Count, "cancelled route sends no new request");
                }
                finally { release.Set(); }
            }
        }

        private static void TestWindowCloseWaitsForCommit()
        {
            Application app = Application.Current ?? new Application();
            ShutdownMode previousMode = app.ShutdownMode;
            string previousRoot = AppPaths.Root;
            using (var directory = new TempDir())
            using (var committing = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                var frame = new DispatcherFrame();
                var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                timeout.Tick += delegate { frame.Continue = false; };
                try
                {
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    AppPaths.Root = directory.Path;
                    var window = new MainWindow(null) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                    bool done = false, closed = false;
                    window.Closed += delegate { closed = true; frame.Continue = false; };
                    window.Show();
                    window.SharedTasks.Submit("custom", "commit", SoftwareJobKind.Download,
                        delegate(Action<SoftwareTaskEvent> emit, DownloadControl control)
                        {
                            control.BeginCommit();
                            committing.Set();
                            release.Wait(5000);
                        }, delegate(SoftwareJob job, SoftwareTaskEvent message)
                        {
                            if (message.Kind == SoftwareEventKind.Done)
                                done = !closed && job.CancelRequested && !job.Control.IsCancelled && window.Dispatcher.CheckAccess();
                        });
                    Assert.IsTrue(committing.Wait(3000), "worker entered commit");
                    window.Close();
                    Assert.IsTrue(window.IsClosing && !closed, "close deferred during commit");
                    release.Set();
                    timeout.Start();
                    Dispatcher.PushFrame(frame);
                    Assert.IsTrue(done && closed, "UI completion delivered before automatic close");
                }
                finally
                {
                    release.Set();
                    timeout.Stop();
                    app.ShutdownMode = previousMode;
                    AppPaths.Root = previousRoot;
                }
            }
        }

        private static void TestTypedProfileRoundTrip()
        {
            const string repo = "https://github.com/owner/tool";
            var source = new Dictionary<string, object>
            {
                { "name", "Tool" }, { "id", "row" }, { "repository", repo }, { "pinned", "true" },
                { "extension", new List<object> { "preserve" } }, { "history", new List<object>() }
            };
            SoftwareProfile profile = SoftwareProfile.FromCustomSettings(source);
            Assert.IsFalse(profile.Pinned, "pin must be an actual boolean");
            profile.SelectPortable("v2-beta", true, "tool.zip");
            SoftwareProfile snapshot = profile.Snapshot();
            snapshot.History.Add("worker");
            snapshot.SelectPortable("v1", false, "old.zip");
            Assert.IsTrue(profile.History.Count == 0 && profile.SelectedPrerelease && profile.SelectedVersion == "v2-beta", "snapshot is isolated");
            Assert.IsFalse(source.ContainsKey("selected_version"), "loading a profile does not modify the parsed file");
            var installers = InstallerBackend.LoadProfiles(new List<object> { source }, null);
            var settings = new Dictionary<string, object>();
            using (var temp = new TempDir())
            {
                var store = new SoftwareProfileStore(temp.Path);
                store.WriteTo(settings, new List<Dictionary<string, object>> { profile.Data }, new List<Dictionary<string, object>>(), installers, false);
            }
            var saved = JsonUtil.ParseDict(JsonUtil.Stringify(settings, false));
            var restored = SoftwareProfile.FromCustomSettings(JsonUtil.GetList(saved, "custom_software")[0]);
            Assert.IsTrue(restored.SelectedPrerelease && restored.SelectedAsset == "tool.zip", "portable selection round trip");
            var installer = InstallerBackend.LoadProfiles(JsonUtil.GetList(saved, "installer_software"), null)[0];
            Assert.IsTrue(JsonUtil.JsonEquals(source["extension"], restored.Data["extension"]) &&
                JsonUtil.JsonEquals(source["extension"], installer["extension"]), "unknown fields survive both profile formats");
            source["directory"] = 123L;
            Assert.IsTrue(SoftwareProfile.FromCustomSettings(source) == null, "invalid optional field rejected");
        }

        private static void TestTypedReleaseCompatibility()
        {
            var legacy = new List<object> { "v1", "package.zip", "SHA256SUMS.txt" };
            var saved = new Dictionary<string, object> { { "manager_release", legacy } };
            var state = new ReleaseState(saved, null);
            Assert.Equal("package.zip", state.ManagerRelease.PackageUrl, "package URL is not the checksums URL");
            Assert.Equal("SHA256SUMS.txt", state.ManagerRelease.ChecksumsUrl, "checksums URL preserved");
            state.WriteTo(saved);
            Assert.IsTrue(JsonUtil.JsonEquals(legacy, saved["manager_release"]), "manager release keeps the original JSON layout");
            Assert.IsTrue(ManagerReleaseInfo.FromSettings(new List<object> { "v1", "url" }) == null, "truncated release ignored");
            Assert.IsTrue(ManagerReleaseInfo.FromSettings(new List<object> { "v1", 42L, "sums" }) == null, "invalid release field ignored");
            var session = new ReleaseSession(false, delegate
            {
                return new List<Dictionary<string, object>> { MakeDummyRelease("v1", false, "tool.zip") };
            });
            Assert.Throws(typeof(InvalidOperationException), delegate
            {
                session.Catalog("https://github.com/other/repo", null, true);
            }, "reject catalog for another repository before publishing a result");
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

        private static SoftwareTaskSession TestSession(SoftwareTasks queue, ReleaseState releases)
        {
            var store = new SoftwareProfileStore(Path.Combine(Path.GetTempPath(), "cpa-test-" + Guid.NewGuid().ToString("N")));
            return new SoftwareTaskSession(queue, store, releases, () => null, () => 2);
        }

        private static void TestPortableTasksViewModel()
        {
            var entries = new List<LogEntry>();
            var queue = new SoftwareTasks(1);
            var releases = new ReleaseState(new Dictionary<string, object>(), delegate(string repo, NetworkRoute route, bool preview)
            {
                if (repo.Contains("broken")) throw new IOException("offline");
                return new List<Dictionary<string, object>> { MakeDummyRelease("v1", false, "tool.zip") };
            });
            var rows = new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { { "id", "ok" }, { "repository", "https://github.com/owner/tool" } },
                new Dictionary<string, object> { { "id", "bad" }, { "repository", "https://github.com/owner/broken" } },
                new Dictionary<string, object> { { "id", "empty" } }
            };
            var session = TestSession(queue, releases);
            var tasks = new PortableTasksViewModel(session, rows, new OperationLog("test", entries.Add, null));
            int catalogs = 0, saves = 0, commandChanges = 0;
            session.CatalogChanged += delegate { saves++; };
            tasks.CatalogReady += delegate { catalogs++; };
            tasks.CancelCommand.CanExecuteChanged += delegate { commandChanges++; };
            tasks.Check(true, null);
            Assert.IsTrue(tasks.Checking && tasks.CancelCommand.CanExecute(null) && !tasks.CanPause, "check is cancellable but not pausable");
            Assert.Equal("检查中", tasks.ActionLabel("ok", "check"), "row state from queue");
            DrainSoftwareTasks(queue);
            Assert.Equal(1, catalogs, "only successful catalog applied");
            Assert.IsTrue(saves == 1 && tasks.Catalog("https://github.com/owner/tool").Count == 1, "catalog ready before save request");
            Assert.Equal("全部检查完成：成功 1，失败 1，跳过 1。", tasks.Status, "batch result");
            Assert.IsTrue(commandChanges > 0 && !tasks.CancelCommand.CanExecute(null), "command re-evaluated after done");
            Assert.IsTrue(entries.Exists(entry => entry.Source == "免安装软件" && entry.Level == LogLevel.Error), "failure recorded by page log");

            tasks.Check(false, rows[0]);
            rows[0]["repository"] = "https://github.com/owner/changed";
            DrainSoftwareTasks(queue);
            Assert.IsTrue(catalogs == 1 && tasks.Status.Contains("软件源已更改") && !tasks.Checking, "ignore stale catalog, still finish");
            releases.SavePreferences(true, new List<Dictionary<string, object>>(), rows, new List<Dictionary<string, object>>(), delegate { });
            Assert.IsTrue(saves == 1 && tasks.Catalog("https://github.com/owner/tool").Count == 0, "catalog reads follow current preference");
            DownloadControl cleanup = tasks.BeginCleanup();
            cleanup.BeginCommit();
            tasks.CancelCommand.Execute(null);
            Assert.IsTrue(tasks.Cleaning && !cleanup.IsCancelled && tasks.Status.Contains("正在写入"), "cleanup commit resists cancellation");
            cleanup.Finish();
            tasks.EndCleanup();
            Assert.IsFalse(tasks.CanCancel, "cleanup releases controls");
        }

        private static void TestInstallerTasksViewModel()
        {
            var row = new Dictionary<string, object> { { "name", "Tool" }, { "id", "tool" }, { "repository", "https://github.com/owner/tool" } };
            var rows = new List<Dictionary<string, object>> { row };
            var queue = new SoftwareTasks(1);
            var releases = new ReleaseState(new Dictionary<string, object>(),
                delegate { return new List<Dictionary<string, object>> { MakeDummyRelease("v1.0", false, "tool-setup.exe") }; });
            var tasks = new InstallerTasksViewModel(TestSession(queue, releases), rows, new OperationLog("test", delegate { }, null));
            var profile = new SoftwareProfile(row);
            tasks.Run(InstallerAction.Check, false, row, "");
            DrainSoftwareTasks(queue);
            Assert.IsTrue(profile.Release != null && tasks.Catalog(profile).Count == 1, "installer refresh applied to profile and cache");
            var records = new List<InstalledRecord> { new InstalledRecord { Name = "Tool", Id = "local", Version = "2.0" } };
            Assert.IsTrue(tasks.ApplyInstalled(records, true) && tasks.Scanned, "scan auto-associates matching software");
            Assert.IsFalse(tasks.ApplyInstalled(records, true), "repeat scan does not dirty settings");
            tasks.Run(InstallerAction.Download, true, null, "");
            Assert.IsTrue(tasks.Status.Contains("跳过安装") && !tasks.PendingDownloads, "skip installed batch");

            var job = new SoftwareJob { Kind = SoftwareJobKind.Download, Started = true, RowId = profile.Id };
            using (job.Control)
            {
                tasks.Handle(job, SoftwareTaskEvent.Started, profile);
                Assert.IsFalse(tasks.CanPause, "do not pause metadata lookup");
                tasks.Handle(job, SoftwareTaskEvent.Transfer, profile);
                Assert.IsTrue(tasks.CanPause, "allow pause once transferring");
                job.Control.BeginCommit();
                tasks.Handle(job, SoftwareTaskEvent.Progress(35, "写入"), profile);
                Assert.IsFalse(tasks.CanPause, "commit overrides percentage");
                bool saved = false, launched = false;
                tasks.SaveHistory = current => saved = true;
                tasks.LaunchRequested += delegate { launched = true; };
                job.CancelRequested = true;
                tasks.Handle(job, SoftwareTaskEvent.Downloaded(new InstallerDownloadResult(row, "tool.exe", true)), profile);
                Assert.IsTrue(saved && !launched, "cancel during commit saves history without launching");
                tasks.Handle(job, SoftwareTaskEvent.Done, null);
            }
        }

        private static void TestPrereleaseOnce()
        {
            const string repo = "https://github.com/owner/tool";
            var releases = new ReleaseState(new Dictionary<string, object>(), delegate(string url, NetworkRoute route, bool preview)
            {
                var catalog = new List<Dictionary<string, object>>();
                if (preview) catalog.Add(MakeDummyRelease("v2-beta", true, "tool.zip", "tool-setup.exe"));
                catalog.Add(MakeDummyRelease("v1", false, "tool.zip", "tool-setup.exe"));
                return catalog;
            });
            var queue = new SoftwareTasks(1);
            var store = new SoftwareProfileStore(Path.Combine(Path.GetTempPath(), "cpa-test-" + Guid.NewGuid().ToString("N")));
            var session = new SoftwareTaskSession(queue, store, releases, () => null, () => 2);
            var log = new OperationLog("test", delegate { }, null);
            var row = new Dictionary<string, object> { { "id", "portable" }, { "repository", repo } };
            var profile = new SoftwareProfile(new Dictionary<string, object> { { "id", "installer" }, { "repository", repo } });
            var portable = new PortableTasksViewModel(session, new List<Dictionary<string, object>> { row }, log);
            var installer = new InstallerTasksViewModel(session, new List<Dictionary<string, object>> { profile.Data }, log);
            ReleaseCatalog received = null;
            portable.CatalogReady += (current, catalog) => received = catalog;

            portable.Check(false, row);
            installer.Run(InstallerAction.Check, false, profile.Data, "");
            DrainSoftwareTasks(queue);
            Assert.Equal("v1", string.Join(",", received.Tags()), "ordinary portable check excludes prereleases");
            Assert.Equal("v1", profile.SelectedVersion, "ordinary installer check selects stable");

            portable.Check(false, row, prereleaseOnce: true);
            installer.Run(InstallerAction.Check, false, profile.Data, "", prereleaseOnce: true);
            DrainSoftwareTasks(queue);
            Assert.Equal("v2-beta,v1", string.Join(",", received.Tags()), "portable preview includes stable choices");
            Assert.Equal("v2-beta", profile.SelectedVersion, "installer preview selected");
            Assert.Equal("tool-setup.exe", profile.SelectedAsset, "preview has an installable asset");
            ReleaseCatalog choices = installer.Catalog(profile);
            Assert.Equal("v2-beta,v1", string.Join(",", choices.Tags()), "installer preview choices");
            Assert.Equal("v1", ReleaseSelection.Installer(profile, choices.Find("v1")).Tag, "stable remains selectable");
            Assert.IsFalse(releases.Current.IncludePrerelease, "temporary checks leave global preferences alone");
            Assert.Equal("v1", string.Join(",", portable.Catalog(repo).Tags()), "saved portable catalog stays stable");
            Assert.Equal("v1", string.Join(",", releases.Current.Catalog(repo, null, false).Tags()), "stable cache preserved");
            var saved = new Dictionary<string, object>();
            store.WriteTo(saved, portable.Profiles, new List<Dictionary<string, object>>(), installer.Profiles, false);
            Assert.Equal("v1", JsonUtil.GetString((Dictionary<string, object>)JsonUtil.GetList(saved, "installer_software")[0],
                "selected_version", ""), "autosave retains regular version during a one-time check");

            portable.Check(true, null);
            installer.Run(InstallerAction.Check, false, profile.Data, "");
            DrainSoftwareTasks(queue);
            Assert.Equal("v1", string.Join(",", received.Tags()), "portable check all returns to stable");
            Assert.Equal("v1", string.Join(",", installer.Catalog(profile).Tags()), "ordinary installer check restores stable catalog");
            Assert.Equal("v1", profile.SelectedVersion, "ordinary installer check restores stable selection");
        }

        private static void TestSoftwareTaskPanelBindings()
        {
            var queue = new SoftwareTasks(1);
            var entries = new List<LogEntry>();
            var profile = new SoftwareProfile(new Dictionary<string, object> { { "id", "row" }, { "name", "Tool" } });
            var session = TestSession(queue, new ReleaseState(new Dictionary<string, object>(), null));
            var tasks = new PortableTasksViewModel(session, new List<Dictionary<string, object>> { profile.Data },
                new OperationLog("test", entries.Add, null));
            var restart = new System.Windows.Controls.Button();
            var panel = new TaskProgressPanel(tasks, 8, restart);
            var status = (System.Windows.Controls.TextBlock)panel.Children[0];
            var grid = (System.Windows.Controls.Grid)panel.Children[2];
            var bar = (System.Windows.Controls.ProgressBar)grid.Children[0];
            var pause = (System.Windows.Controls.Button)grid.Children[1];
            var cancel = (System.Windows.Controls.Button)grid.Children[2];
            var changes = new List<string>();
            tasks.PropertyChanged += (sender, args) => changes.Add(args.PropertyName);
            using (var finish = new ManualResetEventSlim(false))
            {
                queue.Submit("custom", profile.Id, SoftwareJobKind.Download, delegate { finish.Wait(5000); },
                    (current, message) => tasks.Handle(current, message, profile));
                try
                {
                    SoftwareJob job = queue.GetJob("custom", profile.Id);
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
                    Assert.IsTrue(pause.Visibility == Visibility.Visible && cancel.Visibility == Visibility.Visible, "active buttons bound");
                    tasks.Handle(job, SoftwareTaskEvent.Progress(null, "正在下载"), profile);
                    Assert.IsTrue(bar.IsIndeterminate && status.Text == "Tool：正在下载", "indeterminate progress with label");
                    tasks.Handle(job, SoftwareTaskEvent.Progress(20, "下载：20%"), profile);
                    Assert.IsTrue(bar.Value == 20 && entries.Count == 1, "throttling only affects log");
                    pause.Command.Execute(null);
                    tasks.Handle(job, SoftwareTaskEvent.Progress(40, "下载：40%"), profile);
                    Assert.IsTrue(job.Control.IsPaused && bar.Value == 20 && (string)pause.Content == "▶", "ignore progress while paused");
                    pause.Command.Execute(null);
                    tasks.Handle(job, SoftwareTaskEvent.Progress(75, "正在下载"), profile);
                    Assert.IsTrue(!job.Control.IsPaused && pause.Visibility == Visibility.Collapsed && entries.Count == 2, "unthrottled late progress");
                    Assert.IsFalse(pause.Command.CanExecute(null), "late pause disabled");
                    cancel.Command.Execute(null);
                    Assert.IsTrue(job.Control.IsCancelled && changes.Contains("Percent"), "cancel command reaches active job");
                }
                finally
                {
                    finish.Set();
                    DrainSoftwareTasks(queue);
                }
            }
            Assert.IsTrue(cancel.Visibility == Visibility.Collapsed && !tasks.PendingDownloads, "done resets bindings");
            tasks.Status = "无法停止占用安装目录的服务，请以管理员身份运行管理器";
            Assert.Equal(Visibility.Visible, restart.Visibility, "administrator action follows status");
            tasks.Status = null;
            Assert.Equal(Visibility.Collapsed, restart.Visibility, "clear administrator action");
        }

        private static void TestProfileAutoSave()
        {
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

            foreach (string configured in new[] { oldRepo, newRepo + "/releases" })
            using (var td = new TempDir())
            {
                var installed = new Dictionary<string, object>
                {
                    { "repository", oldRepo }, { "version", "v0.9.4" }, { "files", new List<object> { "concrt140.dll" } }
                };
                var metadata = new Dictionary<string, object>
                {
                    { "repository", oldRepo }, { "version", "v0.9.4" },
                    { "software", new Dictionary<string, object>
                        {
                            { oldRepo.ToLowerInvariant(), installed },
                            { "other/tool", new Dictionary<string, object> { { "version", "v3" } } }
                        }
                    }
                };
                string path = Path.Combine(td.Path, PortableBackend.MetadataFilename);
                File.WriteAllText(path, JsonUtil.Stringify(metadata, false));
                var queue = new SoftwareTasks(1);
                var releases = new ReleaseState(new Dictionary<string, object>(), (repo, route, preview) =>
                    new List<Dictionary<string, object>> { GitHubBackend.ReleaseData(repo, apiPayload) });
                var row = new Dictionary<string, object> { { "id", "fl" }, { "directory", td.Path }, { "repository", configured } };
                var rows = new List<Dictionary<string, object>>
                {
                    row, new Dictionary<string, object> { { "id", "other" }, { "repository", "https://github.com/other/tool" } }
                };
                var tasks = new PortableTasksViewModel(TestSession(queue, releases), rows, new OperationLog("test", delegate { }, null));
                tasks.Check(false, row);
                DrainSoftwareTasks(queue);
                Assert.Equal(newRepo, RepositoryUtil.Normalize(new SoftwareProfile(row).Repository), "check updates repository");
                Assert.Equal("v0.9.4", PortableBackend.LocalVersion(td.Path, newRepo), "local version follows redirect");
                Assert.IsTrue(PortableBackend.LocalVersion(td.Path, oldRepo) == null, "no stale owner");
                Assert.Equal("v3", PortableBackend.LocalVersion(td.Path, "other/tool"), "unrelated owner preserved");
                var migrated = JsonUtil.ParseDict(File.ReadAllText(path));
                Assert.Equal(newRepo, migrated["repository"], "top-level metadata follows redirect");
                var entry = JsonUtil.GetDict(JsonUtil.GetDict(migrated, "software"), newRepo.ToLowerInvariant());
                Assert.Equal("concrt140.dll", JsonUtil.GetList(entry, "files")[0], "file ownership retained");
                Assert.IsTrue(GitHubBackend.ValidRelease(tasks.Catalog(newRepo).Latest, newRepo), "cache uses new address");
                Assert.Equal(newRepo, releases.Current.Catalog(oldRepo, null, false).RedirectedRepository, "old cache remains intact");
            }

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
            SoftwareJob job = new SoftwareJob { Kind = SoftwareJobKind.Download };
            var root = (System.Windows.Controls.Grid)panel.Content;
            var meter = (System.Windows.Controls.Grid)root.Children[0];
            var bar = (System.Windows.Controls.ProgressBar)meter.Children[2];
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "no space reserved when idle");
            panel.UpdateDownload(job, SoftwareTaskEvent.Started, "示例软件");
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "cache lookup does not show a download");
            panel.UpdateDownload(job, SoftwareTaskEvent.TransferProgress(new DownloadProgress(3, 4)), "示例软件");
            Assert.Equal(Visibility.Visible, meter.Visibility, "active transfer shows the meter");
            panel.Measure(new Size(1000, 480));
            panel.Arrange(new Rect(0, 0, 1000, 480));
            panel.UpdateLayout();
            Assert.IsTrue(bar.ActualWidth >= 990 && bar.ActualHeight >= 12, "download meter spans the log panel");
            var fill = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
            Assert.IsTrue(Math.Abs(fill.ActualWidth - bar.ActualWidth * 0.75) <= 2, "visible fill matches received bytes");
            panel.UpdateDownload(job, SoftwareTaskEvent.TransferProgress(null), "示例软件");
            panel.UpdateDownload(job, SoftwareTaskEvent.Done, "示例软件");
            Assert.Equal(Visibility.Collapsed, meter.Visibility, "meter hidden after transfer");
            panel.UpdateDownload(job, SoftwareTaskEvent.TransferProgress(new DownloadProgress(3, 0)), "示例软件");
            Assert.IsTrue(bar.IsIndeterminate, "unknown size uses an indeterminate meter");
            panel.UpdateDownload(job, SoftwareTaskEvent.Cancelled(""), "示例软件");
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
                commitCtrl.Pause();
                Assert.IsFalse(commitCtrl.CanPause || commitCtrl.IsPaused, "commit cannot be paused");
                commitCtrl.Finish();
                Assert.IsFalse(commitCtrl.CanPause, "finished task cannot be paused while waiting for UI delivery");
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
            const string encoded = "/concord-net/FlClash/releases/tag/v0.9.8-pre.1%2B2";
            string page = "<section aria-labelledby=\"release\"><a href=\"" + encoded + "\">Pre-release</a></section>";
            var tags = GitHubBackend.ParseReleaseTags(page, "concord-net/FlClash", true);
            Assert.Equal("v0.9.8-pre.1+2", tags[0].Tag, "HTML tags are decoded before fetching expanded assets");
            Assert.Throws(typeof(InvalidOperationException), delegate
            {
                GitHubBackend.ParseReleaseTags(page, "concord-net/FlClash", false);
            }, "ordinary checks exclude preview-only pages");
            var fallback = GitHubBackend.ParseReleaseTags(encoded.Replace("/tag/", "/expanded_assets/"), "concord-net/FlClash", true);
            Assert.IsTrue(fallback[0].IsPre && fallback[0].Tag == tags[0].Tag, "encoded expanded asset fallback");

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
            Dictionary<string, object> installer = new Dictionary<string, object>
            {
                { "repository", repo }, { "history", new List<object> { "download" } }, { "installed_id", "id" }
            };
            SoftwareProfile profile = new SoftwareProfile(installer);
            InstallerRefresh refresh = InstallerBackend.Refresh(profile, null, initial, false);
            refresh.ApplyTo(profile);
            Assert.IsFalse(installer.ContainsKey("release_catalog"), "refresh does not embed catalog in live profile");
            object originalCatalog = new List<object>(refresh.Catalog.Records);
            installer["release_catalog"] = originalCatalog;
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
            Assert.Equal("v2-beta", state.ManagerRelease.Tag, "restore manager version");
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
            Assert.Equal("v1", state.Current.Catalog(repo, null, false).Tags()[0], "stable lookup");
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
                SoftwareProfile restoredProfile = new SoftwareProfile(restored[0]);
                Assert.Equal(0, offline.InstallerCatalog(restoredProfile, true).Count, "prerelease cache isolated");
                Assert.Equal(2, offline.InstallerCatalog(restoredProfile, false).Count, "selection outside old catalog retained");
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
                var installerProfile = new SoftwareProfile(profiles[0]);
                Assert.Throws(typeof(InvalidOperationException), delegate
                {
                    InstallerBackend.Refresh(installerProfile, null, session, false, true);
                }, "missing selected version cannot silently install another");
                var changed = new ReleaseSession(false, delegate
                {
                    return new List<Dictionary<string, object>> { MakeDummyRelease("v1", false, "other-setup.exe") };
                });
                Assert.Throws(typeof(InvalidOperationException), delegate
                {
                    InstallerBackend.Refresh(installerProfile, null, changed, false, true);
                }, "missing asset cannot silently select another");
                var updated = InstallerBackend.Refresh(installerProfile, null, session, false);
                Assert.IsTrue(missing.ApplyInstaller(installerProfile, updated, false), "explicit refresh repairs catalog");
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
