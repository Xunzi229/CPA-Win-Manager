using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Shapes;

namespace CpaManager
{
    internal sealed class PageNavigator : IDisposable
    {
        private sealed class Entry
        {
            public string Key;
            public TabItem Tab;
            public IManagerPage Page;
            public TaskProgressViewModel Model;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly ManagerSettings _settings;
        private readonly LogPanelControl _panel;
        private readonly OperationLog _log;
        private bool _started;
        private bool _updating;
        private bool _suspended;
        private bool _disposed;
        public readonly TabControl Tabs = new TabControl { Margin = new Thickness(16, 0, 16, 8) };
        public IManagerPage ActivePage { get; private set; }

        public PageNavigator(ManagerSettings settings, LogPanelControl panel, OperationLog log)
        {
            _settings = settings;
            _panel = panel;
            _log = log;
            _panel.SetTaskActionHandlers(TogglePause, StopTask);
        }

        public void Register(string key, IManagerPage page, TaskProgressViewModel model)
        {
            if (_disposed) throw new ObjectDisposedException("PageNavigator");
            if (_started) throw new InvalidOperationException("请在启动导航前注册页面。");
            if (page.PageKey != model.PageKey) throw new ArgumentException("页面与任务模型不匹配：" + key);
            if (_entries.Exists(entry => entry.Key == key || entry.Page.PageKey == page.PageKey))
                throw new ArgumentException("页面重复注册：" + key);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = AppConfig.TabTitles[key], VerticalAlignment = VerticalAlignment.Center });
            if (model is ProjectViewModel)
            {
                var dot = new Ellipse
                {
                    Width = 9, Height = 9, Fill = AppTheme.Brush(AppTheme.BadgeDotColor),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
                };
                dot.SetBinding(UIElement.VisibilityProperty, new Binding("HasUpdate")
                {
                    Source = model, Converter = new BooleanToVisibilityConverter()
                });
                header.Children.Add(dot);
            }
            var scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = page.RootElement
            };
            var tab = new TabItem { Header = header, Content = scroller };
            _entries.Add(new Entry { Key = key, Tab = tab, Page = page, Model = model });
            model.ControlsChanged += RefreshControls;
            var software = model as SoftwareTasksViewModel;
            if (software != null) software.DownloadChanged += _panel.UpdateDownload;
        }

        public void Start()
        {
            if (_disposed) throw new ObjectDisposedException("PageNavigator");
            if (_started) return;
            _started = true;
            Tabs.SelectionChanged += OnSelectionChanged;
            _settings.VisibleTabsChanged += ApplyVisibleTabs;
            ApplyVisibleTabs();
        }

        private void ApplyVisibleTabs()
        {
            _updating = true;
            try
            {
                var selected = Tabs.SelectedItem as TabItem;
                TabItem first = null;
                int count = 0, index = 0;
                foreach (string key in _settings.TabOrder)
                {
                    var entry = _entries.Find(item => item.Key == key);
                    if (entry == null) continue;
                    int current = Tabs.Items.IndexOf(entry.Tab);
                    if (current != index)
                    {
                        if (current >= 0) Tabs.Items.RemoveAt(current);
                        Tabs.Items.Insert(index, entry.Tab);
                    }
                    index++;
                    bool visible = _settings.VisibleTabs.Contains(entry.Key);
                    entry.Tab.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                    if (!visible) continue;
                    if (first == null) first = entry.Tab;
                    count++;
                }
                Tabs.Tag = count == 1 ? "SingleTab" : null;
                Tabs.SelectedItem = selected != null && selected.Visibility == Visibility.Visible ? selected : first;
            }
            finally { _updating = false; }
            ActivateSelected();
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!_updating && args.OriginalSource == Tabs) ActivateSelected();
        }

        public void SetSuspended(bool suspended)
        {
            _suspended = suspended;
            ActivateSelected();
        }

        private void ActivateSelected()
        {
            var selected = _entries.Find(entry => entry.Tab == Tabs.SelectedItem && entry.Tab.Visibility == Visibility.Visible);
            var page = _suspended || selected == null ? null : selected.Page;
            if (ActivePage != page)
            {
                if (ActivePage != null) ActivePage.SetActive(false);
                ActivePage = page;
                if (page != null) page.SetActive(true);
            }
            RefreshControls();
        }

        public IManagerPage TaskPage
        {
            get
            {
                if (ActivePage != null && (ActivePage.CanPause || ActivePage.CanCancel)) return ActivePage;
                foreach (var entry in _entries)
                    if (entry.Page.CanPause || entry.Page.CanCancel) return entry.Page;
                return null;
            }
        }

        public void RefreshControls()
        {
            if (_disposed) return;
            var page = TaskPage;
            string stopLabel = page != null && page.PageKey == "custom" ? "取消免安装页全部" :
                page != null && page.PageKey == "installers" ? "取消安装向导页全部" : "停止任务";
            _panel.UpdateTaskControls(page != null && page.CanPause, page != null && page.IsPaused, page != null && page.CanCancel, stopLabel);
        }

        private void TogglePause()
        {
            var page = TaskPage;
            if (page != null && page.CanPause) page.TogglePause();
            RefreshControls();
        }

        private void StopTask()
        {
            var page = TaskPage;
            if (page != null && page.CanCancel) page.RequestStop();
            RefreshControls();
        }

        public bool HasWork
        {
            get { return _entries.Exists(entry => entry.Page.Busy || entry.Page.Checking || entry.Page.PendingDownloads); }
        }

        public void RequestStop()
        {
            foreach (var entry in _entries) entry.Page.RequestStop();
        }

        public bool Persist()
        {
            return _entries.TrueForAll(entry => entry.Page.Persist(false));
        }

        public void WriteSmokeReport(Dictionary<string, object> report)
        {
            var tabs = new List<object>();
            var directories = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (TabItem tab in Tabs.Items)
            {
                var entry = _entries.Find(item => item.Tab == tab);
                if (tab.Visibility == Visibility.Visible) tabs.Add(AppConfig.TabTitles[entry.Key]);
                directories[entry.Page.PageKey] = entry.Page.TargetDirectory();
            }
            report["tabs"] = tabs;
            report["directories"] = directories;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Tabs.SelectionChanged -= OnSelectionChanged;
            _settings.VisibleTabsChanged -= ApplyVisibleTabs;
            _panel.SetTaskActionHandlers(null, null);
            SetSuspended(true);
            foreach (var entry in _entries)
            {
                entry.Model.ControlsChanged -= RefreshControls;
                var software = entry.Model as SoftwareTasksViewModel;
                if (software != null) software.DownloadChanged -= _panel.UpdateDownload;
                try { entry.Page.DisposeResources(); }
                catch (Exception error) { _log.Report("释放页面资源失败：" + entry.Key, error); }
            }
            _entries.Clear();
            Tabs.Items.Clear();
        }
    }
}
