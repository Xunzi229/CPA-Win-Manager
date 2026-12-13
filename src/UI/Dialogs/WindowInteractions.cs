using System;
using System.Collections.Generic;
using System.Windows;

namespace CpaManager
{
    internal interface IWindowInteractions
    {
        bool Confirm(string title, string message, bool defaultNo);
        string AskString(string title, string prompt, string initialValue, bool isPassword);
        string PickFolder(string title, string initialDirectory);
        void Success(string title, string message);
        bool Copy(OperationLog log, string text);
        bool Open(OperationLog log, string target, string context, Action<string> status = null);
        void ShowLibrary(bool portable, Func<CatalogEntry, bool> add, Func<string, bool> contains, Func<bool> allowed);
        void AssociateInstalled(string name, List<InstalledRecord> records, Func<InstalledRecord, bool> confirm);
        void RestartAsAdmin(OperationLog log);
    }

    internal sealed class WindowInteractions : IWindowInteractions
    {
        private readonly Window _owner;
        private readonly ManagerSettings _settings;
        private readonly OperationLog _log;
        private Window _dialog;

        public WindowInteractions(Window owner, ManagerSettings settings, OperationLog log)
        {
            _owner = owner;
            _settings = settings;
            _log = log;
        }

        private Window Parent { get { return _dialog ?? _owner; } }

        private void ShowModal(Func<Window> create)
        {
            if (_dialog != null)
            {
                _dialog.Activate();
                return;
            }
            _dialog = create();
            try { _dialog.ShowDialog(); }
            finally { _dialog = null; }
        }

        public void ShowSettings(ManagerUpdateViewModel update)
        {
            ShowModal(() => new SettingsWindow(_owner, _settings, update, _log));
        }

        public bool SaveSettings(bool close)
        {
            var settings = _dialog as SettingsWindow;
            return settings == null || (close ? settings.CloseWithCheck(true) : settings.Persist(false));
        }

        public void ShowLibrary(bool portable, Func<CatalogEntry, bool> add, Func<string, bool> contains, Func<bool> allowed)
        {
            if (!allowed()) return;
            ShowModal(() => new SoftwareLibraryWindow(_owner, _log, add, contains, allowed, _settings.BuildNetworkRoute, portable));
        }

        public void AssociateInstalled(string name, List<InstalledRecord> records, Func<InstalledRecord, bool> confirm)
        {
            ShowModal(() => new AssociateInstalledWindow(_owner, name, records, confirm));
        }

        public bool Confirm(string title, string message, bool defaultNo)
        {
            return PromptHelper.Confirm(Parent, title, message, defaultNo);
        }

        public string AskString(string title, string prompt, string initialValue, bool isPassword)
        {
            return PromptHelper.AskString(Parent, title, prompt, initialValue, isPassword);
        }

        public string PickFolder(string title, string initialDirectory)
        {
            return FolderPicker.PickFolder(Parent, title, initialDirectory);
        }

        public void Success(string title, string message) { PromptHelper.Success(Parent, title, message); }
        public void Info(string title, string message) { PromptHelper.Info(Parent, title, message); }
        public bool Copy(OperationLog log, string text) { return DesktopActions.Copy(log, text); }

        public bool Open(OperationLog log, string target, string context, Action<string> status = null)
        {
            return DesktopActions.Open(log, target, context, status);
        }

        public void RestartAsAdmin(OperationLog log)
        {
            try { Elevation.LaunchElevatedManager(); }
            catch (Exception error)
            {
                log.Report("管理员重启失败", error, true);
                return;
            }
            _owner.Close();
        }
    }
}
