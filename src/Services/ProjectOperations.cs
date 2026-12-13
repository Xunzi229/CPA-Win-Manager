using System;
using System.Collections.Generic;
using System.IO;

namespace CpaManager
{
    internal enum ProjectAction { Check, Install, Start, Stop, Restart, ClearBackups, ResetKey }

    internal sealed class ProjectSnapshot
    {
        public bool Installed;
        public bool? Running;
        public string Service;
        public string Local;
        public string AdminKey;
        public string KeyError;
        public string BackupText;
    }

    internal sealed class ProjectOperation
    {
        public readonly ProjectAction Action;
        public readonly string Target;
        public readonly NetworkRoute Route;
        public readonly ReleaseSession Session;
        public readonly int Workers;
        public readonly DownloadControl Control = new DownloadControl();
        public readonly Action<double?, string> Report;
        public readonly Action<string, string> Versions;
        public readonly Action<string> AdminKey;

        public ProjectOperation(ProjectAction action, string target, NetworkRoute route, ReleaseSession session, int workers,
            Action<double?, string> report, Action<string, string> versions, Action<string> adminKey)
        {
            Action = action;
            Target = target;
            Route = route;
            Session = session;
            Workers = workers;
            Report = report;
            Versions = versions;
            AdminKey = adminKey;
        }
    }

    internal interface IProjectOperations
    {
        ProjectSnapshot Capture(string target);
        void Execute(ProjectOperation operation);
    }

    internal sealed class ProjectOperations : IProjectOperations
    {
        private readonly ProjectBackendConfig _backend;
        private readonly VersionCache _versionCache = new VersionCache();

        public ProjectOperations(ProjectBackendConfig backend)
        {
            _backend = backend;
        }

        public ProjectSnapshot Capture(string target)
        {
            bool installed = File.Exists(Path.Combine(target, _backend.Executable));
            bool? running = false;
            string service = "尚未安装，请点击“安装最新版”";
            string version = null;
            if (installed)
            {
                List<DiscoveredServer> servers = ProjectBackends.RunningServers(_backend, target);
                bool active;
                ProjectBackends.ServerStatus(_backend, target, servers, out active, out service);
                running = active;
                version = _versionCache.Read(target, _backend.Executable, delegate(string dir) { return ProjectBackends.LocalVersion(_backend, dir); });
            }
            string key = "";
            string keyError = "";
            if (_backend.Key == "plus" && Directory.Exists(target))
            {
                try { key = ProjectBackends.FindAdminKey(target); }
                catch { keyError = "登录 Key 无法读取，可重新录入；服务控制仍可正常使用。"; }
            }
            string backupText = "清空安装备份";
            if (Directory.Exists(target))
            {
                try { backupText = BackupManager.BackupButtonText(target, "project", null); }
                catch { }
            }
            return new ProjectSnapshot
            {
                Installed = installed,
                Running = running,
                Service = service,
                Local = version,
                AdminKey = key,
                KeyError = keyError,
                BackupText = backupText
            };
        }

        public void Execute(ProjectOperation operation)
        {
            DownloadControl control = operation.Control;
            string target = operation.Target;
            var report = operation.Report;
            control.CheckCancel();
            switch (operation.Action)
            {
                case ProjectAction.Start:
                case ProjectAction.Stop:
                case ProjectAction.Restart:
                    control.BeginCommit();
                    ProjectBackends.ControlServer(_backend, operation.Action.ToString().ToLowerInvariant(), report, target);
                    break;
                case ProjectAction.ClearBackups:
                    BackupManager.ClearBackups(target, "project", report, control, null, false, null);
                    break;
                case ProjectAction.ResetKey:
                    if (_backend.Key != "plus") throw new InvalidOperationException("当前项目不支持重置管理员登录 Key。");
                    control.BeginCommit();
                    report(null, "正在重置管理员登录 Key…");
                    operation.AdminKey(ProjectBackends.ResetAdminKey(target, report));
                    report(100, "管理员密码重置成功，新 Key 已加密保存，可点击“复制 Key”使用。");
                    break;
                case ProjectAction.Install:
                case ProjectAction.Check:
                    if (operation.Action == ProjectAction.Install) Directory.CreateDirectory(target);
                    ProjectBackends.Update(_backend, operation.Route, report, operation.Action == ProjectAction.Check, target,
                        operation.Versions, operation.Session.IncludePrerelease, operation.Workers, control);
                    break;
                default:
                    throw new ArgumentOutOfRangeException("operation");
            }
        }

        public static int DashboardPort(ProjectBackendConfig backend, string target)
        {
            int defaultPort = backend.DefaultPort;
            try
            {
                List<DiscoveredServer> servers = ProjectBackends.RunningServers(backend, target);
                DiscoveredServer srv = servers.Count > 0 ? servers[0] : null;
                string host;
                int port;
                ProjectBackends.ServerEndpoint(backend, target, srv, out host, out port);
                if (port >= 1 && port <= 65535) return port;
            }
            catch { }
            return defaultPort;
        }
    }
}
