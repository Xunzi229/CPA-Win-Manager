using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed class ProjectPage : IManagerPage
    {
        private readonly IWindowInteractions _windows;
        private readonly ProjectViewModel _model;
        private readonly OperationLog _log;
        private readonly DispatcherTimer _saveTimer;
        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _dailyTimer;
        private readonly Grid _root;
        private readonly TextBox _folderEntry;
        private readonly TextBlock _serviceText;
        private readonly Button _startBtn;
        private readonly Button _copyKeyBtn;
        private readonly Button _resetKeyBtn;
        private bool _directoryEditing;

        public string PageKey { get { return _model.PageKey; } }
        public bool Busy { get { return _model.Busy; } }
        public bool Checking { get { return _model.Checking; } }
        public bool PendingDownloads { get { return false; } }
        public bool CanPause { get { return _model.CanPause; } }
        public bool IsPaused { get { return _model.IsPaused; } }
        public bool CanCancel { get { return _model.CanCancel; } }
        public UIElement RootElement { get { return _root; } }

        internal ProjectPage(IWindowInteractions windows, ProjectViewModel model)
        {
            _windows = windows;
            _model = model;
            _log = model.Log;
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += delegate { _saveTimer.Stop(); Persist(true); };

            model.Persisting += _saveTimer.Stop;
            model.DashboardRequested += OpenDashboard;
            _root = new Grid { Margin = new Thickness(16), DataContext = model };
            StackPanel stack = new StackPanel();
            _root.Children.Add(stack);

            // Project link
            TextBlock link = new TextBlock();
            link.Text = "项目主页：" + model.Repository;
            link.Foreground = AppTheme.Brush(AppTheme.PrimaryColor);
            link.Cursor = Cursors.Hand;
            link.Margin = new Thickness(0, 0, 0, 10);
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.MouseLeftButtonUp += delegate { OpenUrl(model.Repository); };
            stack.Children.Add(link);

            // Directory row
            Grid dirRow = new Grid();
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock dirLbl = new TextBlock { Text = "解压目录：", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dirLbl, 0);
            dirRow.Children.Add(dirLbl);

            _folderEntry = new TextBox { Text = model.Folder };
            _folderEntry.SetBinding(UIElement.IsEnabledProperty, new Binding("CanEdit") { Mode = BindingMode.OneWay });
            _folderEntry.MouseDoubleClick += delegate { EditDirectory(); };
            _folderEntry.GotFocus += delegate { if (string.IsNullOrWhiteSpace(_folderEntry.Text)) EditDirectory(); };
            _folderEntry.LostFocus += delegate { FinishDirectoryEdit(); };
            _folderEntry.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Return)
                {
                    FinishDirectoryEdit();
                    args.Handled = true;
                }
            };
            _folderEntry.TextChanged += delegate { OnFolderChanged(); };
            Grid.SetColumn(_folderEntry, 1);
            dirRow.Children.Add(_folderEntry);

            var browseBtn = new Button { Content = "选择文件夹", Margin = new Thickness(8, 0, 0, 0) };
            browseBtn.SetBinding(UIElement.IsEnabledProperty, new Binding("CanEdit") { Mode = BindingMode.OneWay });
            browseBtn.Click += delegate { ChooseFolder(); };
            Grid.SetColumn(browseBtn, 2);
            dirRow.Children.Add(browseBtn);
            stack.Children.Add(dirRow);

            // Versions label
            var versionsText = new TextBlock
            {
                Margin = new Thickness(0, 10, 0, 10)
            };
            versionsText.SetBinding(TextBlock.TextProperty, new Binding("Versions") { Mode = BindingMode.OneWay });
            stack.Children.Add(versionsText);

            // Service control GroupBox
            GroupBox serviceBox = new GroupBox { Header = "服务控制" };
            Grid srvGrid = new Grid();
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _serviceText = new TextBlock
            {
                Text = "正在检测…",
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            _serviceText.SetBinding(TextBlock.TextProperty, new Binding("Service") { Mode = BindingMode.OneWay });
            Grid.SetColumn(_serviceText, 0);
            srvGrid.Children.Add(_serviceText);

            _startBtn = new Button { Content = "启动", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            _startBtn.SetBinding(Button.ContentProperty, new Binding("StartLabel") { Mode = BindingMode.OneWay });
            _startBtn.Command = model.StartCommand;
            Grid.SetColumn(_startBtn, 1);
            srvGrid.Children.Add(_startBtn);

            var stopBtn = new Button { Content = "停止", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            ApplyButtonStyle(stopBtn, "DangerButton");
            stopBtn.Command = model.StopCommand;
            Grid.SetColumn(stopBtn, 2);
            srvGrid.Children.Add(stopBtn);

            var restartBtn = new Button { Content = "重启", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            restartBtn.Command = model.RestartCommand;
            Grid.SetColumn(restartBtn, 3);
            srvGrid.Children.Add(restartBtn);

            serviceBox.Content = srvGrid;
            stack.Children.Add(serviceBox);

            // Admin Key or first install note
            if (PageKey == "plus")
            {
                GroupBox keyBox = new GroupBox { Header = "管理员登录 Key", Margin = new Thickness(0, 10, 0, 0) };
                Grid keyGrid = new Grid();
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var adminKeyBox = new TextBox { IsReadOnly = true };
                adminKeyBox.SetBinding(TextBox.TextProperty, new Binding("AdminKey") { Mode = BindingMode.OneWay });
                Grid.SetColumn(adminKeyBox, 0);
                keyGrid.Children.Add(adminKeyBox);

                _copyKeyBtn = new Button { Content = "复制 Key", Margin = new Thickness(8, 0, 0, 0) };
                ApplyButtonStyle(_copyKeyBtn, "PrimaryButton");
                _copyKeyBtn.Click += delegate { CopyKey(); };
                Grid.SetColumn(_copyKeyBtn, 1);
                keyGrid.Children.Add(_copyKeyBtn);

                var importKeyBtn = new Button { Content = "录入已有 Key", Margin = new Thickness(8, 0, 0, 0) };
                importKeyBtn.SetBinding(UIElement.IsEnabledProperty, new Binding("CanEdit") { Mode = BindingMode.OneWay });
                importKeyBtn.Click += delegate { EnterKey(); };
                Grid.SetColumn(importKeyBtn, 2);
                keyGrid.Children.Add(importKeyBtn);

                _resetKeyBtn = new Button { Content = "重置密码", Margin = new Thickness(8, 0, 0, 0) };
                _resetKeyBtn.Click += delegate { ResetKey(); };
                Grid.SetColumn(_resetKeyBtn, 3);
                keyGrid.Children.Add(_resetKeyBtn);

                keyBox.Content = keyGrid;
                stack.Children.Add(keyBox);

                TextBlock keyTip = new TextBlock
                {
                    Text = "首次启动自动捕获 Key；已有 Key 可录入，使用 Windows 当前用户加密保存。",
                    Margin = new Thickness(0, 4, 0, 0)
                };
                stack.Children.Add(keyTip);

                var keyNoticeText = new TextBlock { Foreground = AppTheme.Brush(AppTheme.DangerTextColor) };
                keyNoticeText.SetBinding(TextBlock.TextProperty, new Binding("KeyError") { Mode = BindingMode.OneWay });
                stack.Children.Add(keyNoticeText);
            }
            else
            {
                TextBlock cliTip = new TextBlock
                {
                    Text = "首次安装自动创建本机监听配置；使用前请在 config.yaml 配置上游账号。",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                stack.Children.Add(cliTip);
            }

            var savedText = new TextBlock { Text = "解压目录自动保存", Margin = new Thickness(0, 4, 0, 8) };
            savedText.SetBinding(TextBlock.TextProperty, new Binding("SaveNotice") { Mode = BindingMode.OneWay });
            stack.Children.Add(savedText);

            // Action buttons row
            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            var checkBtn = new Button { Content = "检查最新版" };
            checkBtn.Command = model.CheckCommand;
            actions.Children.Add(checkBtn);

            var installBtn = new Button { Content = "安装 / 升级", Margin = new Thickness(10, 0, 0, 0) };
            installBtn.SetBinding(Button.ContentProperty, new Binding("InstallLabel") { Mode = BindingMode.OneWay });
            ApplyButtonStyle(installBtn, "PrimaryButton");
            installBtn.Command = model.InstallCommand;
            actions.Children.Add(installBtn);

            var clearBackupBtn = new Button { Content = "清空安装备份", Margin = new Thickness(10, 0, 10, 0) };
            clearBackupBtn.SetBinding(Button.ContentProperty, new Binding("BackupLabel") { Mode = BindingMode.OneWay });
            clearBackupBtn.SetBinding(UIElement.IsEnabledProperty, new Binding("CanEdit"));
            clearBackupBtn.Click += delegate { ClearBackups(); };
            actions.Children.Add(clearBackupBtn);

            var updateIndicator = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            updateIndicator.SetBinding(UIElement.VisibilityProperty, new Binding("HasUpdate") { Converter = new BooleanToVisibilityConverter() });
            updateIndicator.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = AppTheme.Brush(AppTheme.BadgeDotColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            });
            updateIndicator.Children.Add(new TextBlock
            {
                Text = "有新版本",
                Foreground = AppTheme.Brush(AppTheme.DangerTextColor),
                VerticalAlignment = VerticalAlignment.Center
            });
            actions.Children.Add(updateIndicator);
            stack.Children.Add(actions);

            stack.Children.Add(new TaskProgressPanel(model, 6, statusBottom: 6));
            model.StateChanged += UpdateButtonStates;
            UpdateButtonStates();

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _refreshTimer.Tick += delegate { if (_root.IsVisible) model.Scan(); };
            model.Scan();
            _log.Info("管理页面就绪，解压目录：" + TargetDirectory());

            if (!model.Smoke)
            {
                _dailyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PageKey == "cli" ? 900 : 1200) };
                _dailyTimer.Tick += delegate
                {
                    if (model.DailyCheck()) _dailyTimer.Stop();
                    else _dailyTimer.Interval = TimeSpan.FromSeconds(1);
                };
                _dailyTimer.Start();
            }
        }

        private static void ApplyButtonStyle(Button btn, string resourceKey)
        {
            AppTheme.ApplyStyle(btn, resourceKey);
        }

        public string TargetDirectory() { return _model.Target; }
        public bool Persist(bool quiet) { return _model.Persist(quiet); }
        public void TogglePause() { _model.PauseCommand.Execute(null); }
        public void RequestStop() { _model.RequestStop(); }

        public void SetActive(bool active)
        {
            if (!active)
            {
                _refreshTimer.Stop();
                return;
            }
            _model.PublishState();
            _model.Scan();
            _refreshTimer.Start();
        }

        private void UpdateButtonStates()
        {
            ApplyButtonStyle(_startBtn, _model.Running == true ? "PrimaryButton" : "SuccessButton");
            _serviceText.Foreground = AppTheme.Brush(_model.Running == true ? AppTheme.SuccessColor :
                _model.Running == false ? AppTheme.DangerTextColor : AppTheme.TextMutedColor);
            if (Busy) _directoryEditing = false;
            _folderEntry.IsReadOnly = !Busy && !string.IsNullOrWhiteSpace(_folderEntry.Text) && !_directoryEditing;
            if (PageKey == "plus")
            {
                _copyKeyBtn.IsEnabled = !string.IsNullOrEmpty(_model.AdminKey);
                _resetKeyBtn.IsEnabled = _model.Installed && _model.CanEdit;
            }
        }

        private void ChooseFolder()
        {
            string target = TargetDirectory();
            string initial = Directory.Exists(target) ? target : AppPaths.Root;
            string picked = _windows.PickFolder("选择解压目录", initial);
            if (!string.IsNullOrEmpty(picked))
            {
                _directoryEditing = false;
                _folderEntry.Text = picked;
            }
        }

        private void EditDirectory()
        {
            if (!_model.CanEdit) return;
            _directoryEditing = true;
            _folderEntry.IsReadOnly = false;
            _folderEntry.Focus();
            _folderEntry.SelectAll();
        }

        private void FinishDirectoryEdit()
        {
            _directoryEditing = false;
            UpdateButtonStates();
        }

        private void OnFolderChanged()
        {
            _saveTimer.Stop();
            _model.ChangeFolder(_folderEntry.Text);
            _saveTimer.Start();
        }

        private void OpenDashboard()
        {
            string url = _model.DashboardUrl();
            if (!OpenUrl(url)) return;
            string notice = "已在默认浏览器打开后台：" + url;
            if (_model.Running != true) notice += "（提示：服务尚未启动）";
            _model.Status = notice;
            _log.Info(notice);
        }

        private void CopyKey()
        {
            if (!_windows.Copy(_log, _model.AdminKey)) return;
            _model.Status = "登录 Key 已复制。";
            _windows.Success("已复制", "管理员登录 Key 已复制到剪贴板。");
        }

        private void EnterKey()
        {
            string value = _windows.AskString("录入已有 Key", "填写已有登录 Key，不会重置服务凭据：", "", true);
            _model.ImportKey(value);
        }

        private void ResetKey()
        {
            if (PageKey != "plus" || !_model.CanEdit) return;
            if (!_model.Installed)
            {
                _model.Status = "请先安装 CPA-Manager-Plus 或检查解压目录。";
                return;
            }
            if (_windows.Confirm("重置管理员密码",
                "确定要重置 CPA-Manager-Plus 管理员登录 Key 吗？\n\n将生成新的登录 Key，原 Key 将失效。若服务正在运行，会先停止并在完成后恢复。新 Key 会自动填入并使用 Windows 当前用户加密保存。",
                false))
            {
                _model.Run(ProjectAction.ResetKey);
            }
        }

        private void ClearBackups()
        {
            if (!_model.CanEdit) return;
            string target = TargetDirectory();
            int count = _model.BackupCount();
            if (count == 0) return;
            if (_windows.Confirm("清空安装备份",
                string.Format(CultureInfo.InvariantCulture, "删除此目录中的 {0} 个安装备份？\n{1}\n\n清空后无法使用它们恢复旧文件。", count, target),
                false))
            {
                _model.Run(ProjectAction.ClearBackups);
            }
        }

        public void DisposeResources()
        {
            _saveTimer.Stop();
            _refreshTimer.Stop();
            if (_dailyTimer != null) _dailyTimer.Stop();
            _model.StateChanged -= UpdateButtonStates;
            _model.Persisting -= _saveTimer.Stop;
            _model.DashboardRequested -= OpenDashboard;
            _model.Dispose();
        }

        private bool OpenUrl(string url)
        {
            return _windows.Open(_log, url, "打开链接失败", text => _model.Status = text);
        }
    }
}
