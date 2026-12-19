using System;

namespace CpaManager
{
    internal abstract class TaskProgressViewModel : ViewModelBase
    {
        protected DownloadControl ActiveControl;
        protected bool PauseAllowed;
        private string _status;

        public readonly string PageKey;
        public readonly OperationLog Log;
        internal TaskCenterViewModel Center { get; set; }
        internal bool Controls(DownloadControl control) { return control != null && ActiveControl == control; }
        public RelayCommand PauseCommand { get; private set; }
        public RelayCommand CancelCommand { get; private set; }
        public event Action ControlsChanged;

        protected TaskProgressViewModel(string pageKey, OperationLog log, string initialStatus)
        {
            PageKey = pageKey;
            Log = log;
            _status = initialStatus;
            PauseCommand = new RelayCommand(TogglePause, () => CanPause);
            CancelCommand = new RelayCommand(RequestStop, () => CanCancel);
        }

        public string Status
        {
            get { return _status; }
            set
            {
                string text = value ?? "";
                if (_status == text) return;
                _status = text;
                Notify("Status");
                OnStatusChanged();
            }
        }

        protected virtual void OnStatusChanged() { }

        public double Percent { get; private set; }
        public bool IsIndeterminate { get; private set; }
        public bool CanPause { get { return PauseAllowed && ActiveControl != null && ActiveControl.CanPause; } }
        public bool IsPaused { get { return ActiveControl != null && ActiveControl.IsPaused; } }
        public string PauseLabel { get { return IsPaused ? "▶" : "⏸"; } }
        public virtual bool ShowProgress { get { return true; } }
        public abstract bool CanCancel { get; }
        public abstract void RequestStop();

        protected void RefreshControls()
        {
            Notify("CanPause");
            Notify("IsPaused");
            Notify("PauseLabel");
            Notify("CanCancel");
            PauseCommand.Refresh();
            CancelCommand.Refresh();
            var item = Center == null ? null : Center.Find(ActiveControl);
            if (item != null) item.Refresh();
            if (ControlsChanged != null) ControlsChanged();
        }

        private void TogglePause()
        {
            if (IsPaused)
            {
                ActiveControl.Resume();
                Status = "正在继续下载…";
            }
            else
            {
                ActiveControl.Pause();
                if (IsPaused)
                {
                    SetProgress(Percent);
                    Status = "已暂停下载，点击 ▶ 继续。";
                }
            }
            RefreshControls();
        }

        protected void SetProgress(double? percent)
        {
            bool indeterminate = !percent.HasValue;
            if (IsIndeterminate != indeterminate)
            {
                IsIndeterminate = indeterminate;
                Notify("IsIndeterminate");
            }
            if (percent.HasValue && Percent != percent.Value)
            {
                Percent = percent.Value;
                Notify("Percent");
            }
        }
    }
}
