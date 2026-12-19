using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CpaManager
{
    internal enum TaskOutcome { Active, Success, Failed, Skipped, Cancelled }

    internal sealed class TaskCenterItem : ViewModelBase
    {
        private TaskProgressViewModel _owner;
        private DownloadControl _control;
        private Action _cancel;
        private string _stage;
        internal Func<bool> Retry;
        internal readonly string Key;
        internal OperationFailure Failure;
        internal string SkipReason;
        internal string Completion;
        internal bool Transferring;

        public string Name { get; private set; }
        public string Source { get; private set; }
        public string ActionName { get; private set; }
        public string Detail { get; private set; }
        public TaskOutcome Outcome { get; private set; }
        public RelayCommand PauseCommand { get; private set; }
        public RelayCommand CancelCommand { get; private set; }
        public RelayCommand RetryCommand { get; private set; }
        public bool CanRetry { get { return Outcome == TaskOutcome.Failed && Retry != null; } }
        public bool CanCancel { get { return _cancel != null && _control.CanCancel; } }
        public bool CanPause { get { return _owner != null && _owner.Controls(_control) && _owner.CanPause; } }
        public string PauseLabel { get { return _control != null && _control.IsPaused ? "继续" : "暂停"; } }
        public string State
        {
            get
            {
                if (_control == null) return _stage;
                if (_control.IsCancelled) return "取消中";
                if (_control.Phase == "committing") return "写入中";
                if (_control.IsPaused) return "已暂停";
                return _stage;
            }
        }

        public TaskCenterItem(TaskCenterViewModel center, TaskProgressViewModel owner, DownloadControl control,
            string key, string name, string action, Action cancel, Func<bool> retry)
        {
            _owner = owner;
            _control = control;
            _cancel = cancel;
            Key = key;
            Name = string.IsNullOrWhiteSpace(name) ? "未命名软件" : name;
            Source = owner.PageKey == "custom" ? AppConfig.TabTitles["portable"] :
                owner.PageKey == "installers" ? AppConfig.TabTitles["package"] : "内置项目";
            ActionName = action;
            Retry = retry;
            _stage = "排队中";
            PauseCommand = new RelayCommand(() => _owner.PauseCommand.Execute(null), () => CanPause);
            CancelCommand = new RelayCommand(delegate { _cancel(); Refresh(); }, () => CanCancel);
            RetryCommand = new RelayCommand(() => center.RetryItem(this), () => CanRetry);
        }

        public void Update(string stage, string detail)
        {
            if (stage != null && stage != _stage) { _stage = stage; Notify("State"); }
            if (detail != null && detail != Detail) { Detail = detail; Notify("Detail"); }
        }

        public void Refresh()
        {
            Notify("State");
            Notify("CanPause");
            Notify("CanCancel");
            Notify("PauseLabel");
            Notify("CanRetry");
            PauseCommand.Refresh();
            CancelCommand.Refresh();
            RetryCommand.Refresh();
        }

        public void Complete()
        {
            bool cancelled = _control != null && _control.IsCancelled && Completion == null;
            _owner = null;
            _control = null;
            _cancel = null;
            if (Failure != null && !Failure.IsCancelled)
            {
                Outcome = TaskOutcome.Failed;
                Update("失败", Failure.Message);
            }
            else if (cancelled || (Failure != null && Failure.IsCancelled))
            {
                Outcome = TaskOutcome.Cancelled;
                Update("已取消", Completion ?? (Failure == null ? "任务已取消。" : Failure.Message));
            }
            else if (SkipReason != null && Completion == null)
            {
                Outcome = TaskOutcome.Skipped;
                Update("跳过", SkipReason);
            }
            else
            {
                Outcome = TaskOutcome.Success;
                Update("成功", Completion ?? "操作完成。");
            }
            if (Outcome != TaskOutcome.Failed) Retry = null;
            Notify("Outcome");
            Refresh();
        }
    }

    // Mutated only by the same UI-thread events that update the four pages.
    internal sealed class TaskCenterViewModel : ViewModelBase
    {
        private const int HistoryLimit = 200;
        private readonly Dictionary<DownloadControl, TaskCenterItem> _active = new Dictionary<DownloadControl, TaskCenterItem>();
        private readonly Func<bool> _blocked;
        private string _notice;
        public ObservableCollection<TaskCenterItem> Items { get; private set; }
        public RelayCommand RetryFailedCommand { get; private set; }
        public RelayCommand ClearCommand { get; private set; }
        public string Notice { get { return _notice; } private set { _notice = value; Notify("Notice"); } }
        public string ButtonLabel { get { return _active.Count == 0 ? "任务中心" : "任务中心 (" + _active.Count + ")"; } }
        public string Summary { get; private set; }
        public bool Empty { get { return Items.Count == 0; } }

        public TaskCenterViewModel(Func<bool> blocked)
        {
            _blocked = blocked;
            Items = new ObservableCollection<TaskCenterItem>();
            RetryFailedCommand = new RelayCommand(RetryFailed, () => HasRetry);
            ClearCommand = new RelayCommand(Clear, () => Items.Count > _active.Count);
            Changed();
        }

        private bool HasRetry { get; set; }

        public TaskCenterItem Find(DownloadControl control)
        {
            TaskCenterItem item;
            return control != null && _active.TryGetValue(control, out item) ? item : null;
        }

        public TaskCenterItem Begin(TaskProgressViewModel owner, DownloadControl control, string rowId, string name,
            string action, Action cancel, Func<bool> retry)
        {
            string key = owner.PageKey + "\0" + rowId;
            // A newer attempt supersedes the old retry, even if submitted from a page.
            for (int i = _active.Count; i < Items.Count; i++)
            {
                var old = Items[i];
                if (old.Key != key || !old.CanRetry) continue;
                old.Retry = null;
                old.Refresh();
            }
            var item = new TaskCenterItem(this, owner, control, key, name, action, cancel, retry);
            Items.Insert(_active.Count, item);
            if (control != null) _active.Add(control, item);
            Notice = "";
            Changed();
            return item;
        }

        public void Skip(TaskProgressViewModel owner, SoftwareProfile profile, string action, string reason)
        {
            var item = Begin(owner, null, profile.Id, profile.Name, action, null, null);
            item.SkipReason = reason;
            item.Complete();
            Changed();
        }

        public void Finish(DownloadControl control, OperationFailure failure = null)
        {
            var item = Find(control);
            if (item == null) return;
            if (failure != null) item.Failure = failure;
            item.Complete();
            _active.Remove(control);
            int index = Items.IndexOf(item);
            if (index != _active.Count) Items.Move(index, _active.Count);
            Changed();
        }

        private void Changed()
        {
            while (Items.Count > _active.Count + HistoryLimit) Items.RemoveAt(Items.Count - 1);
            int success = 0, failed = 0, skipped = 0, cancelled = 0;
            HasRetry = false;
            for (int i = _active.Count; i < Items.Count; i++)
            {
                var item = Items[i];
                switch (item.Outcome)
                {
                    case TaskOutcome.Success: success++; break;
                    case TaskOutcome.Failed: failed++; HasRetry |= item.CanRetry; break;
                    case TaskOutcome.Skipped: skipped++; break;
                    case TaskOutcome.Cancelled: cancelled++; break;
                }
            }
            Summary = string.Format("未完成 {0}    成功 {1}    失败 {2}    跳过 {3}    已取消 {4}",
                _active.Count, success, failed, skipped, cancelled);
            Notify("Summary");
            Notify("ButtonLabel");
            Notify("Empty");
            RetryFailedCommand.Refresh();
            ClearCommand.Refresh();
        }

        internal void RetryItem(TaskCenterItem item)
        {
            if (!item.CanRetry || !Items.Contains(item)) return;
            if (_blocked()) { Notice = "管理器正忙，暂时无法重试。"; return; }
            try
            {
                if (!item.Retry()) Notice = "无法重试 " + item.Name + "：任务忙或配置已变化，请回原页面重新检查。";
            }
            catch (Exception error) { Notice = "重试失败：" + error.Message; }
        }

        private void RetryFailed()
        {
            var failed = new List<TaskCenterItem>();
            foreach (var item in Items) if (item.CanRetry) failed.Add(item);
            int remaining = 0;
            foreach (var item in failed)
            {
                RetryItem(item);
                if (item.CanRetry) remaining++;
            }
            if (remaining > 0) Notice = remaining + " 项未重试，请检查软件配置或等待操作完成。";
        }

        private void Clear()
        {
            while (Items.Count > _active.Count) Items.RemoveAt(Items.Count - 1);
            Notice = "";
            Changed();
        }
    }
}
