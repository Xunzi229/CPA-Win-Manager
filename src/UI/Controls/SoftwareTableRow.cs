using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace CpaManager
{
    public sealed class TableColumnDef
    {
        public string Key;
        public string Title;
        public double Width;
        public double MinWidth;
        public bool Stretch;
        public bool HasUpdateBadge;
        public bool HasPreviewBadge;

        public TableColumnDef(string key, string title, double width, bool stretch)
        {
            Key = key;
            Title = title;
            Width = width;
            MinWidth = 70;
            Stretch = stretch;
        }
    }

    public sealed class ActionColumnDef
    {
        public string Key;
        public string DefaultLabel;
        public double Width;

        public ActionColumnDef(string key, string defaultLabel, double width)
        {
            Key = key;
            DefaultLabel = defaultLabel;
            Width = width;
        }
    }

    public sealed class SoftwareTableRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        private string _id;
        private bool _pinned;
        private bool _installed;
        private bool _hasUpdate;
        private bool _isPreview;
        private string _col0 = "";
        private string _col1 = "";
        private string _col2 = "";
        private string _col3 = "";
        private string _col4 = "";
        private string _col5 = "";
        public string Id { get { return _id; } set { _id = value; } }

        public bool Pinned
        {
            get { return _pinned; }
            set
            {
                if (_pinned != value)
                {
                    _pinned = value;
                    Notify("Pinned");
                    Notify("DisplayCol0");
                    Notify("FirstColBrush");
                    Notify("RowTextBrush");
                }
            }
        }

        public bool Installed
        {
            get { return _installed; }
            set { _installed = value; }
        }

        public bool HasUpdate
        {
            get { return _hasUpdate; }
            set
            {
                if (_hasUpdate != value)
                {
                    _hasUpdate = value;
                    Notify("HasUpdate");
                    Notify("UpdateBadgeVisibility");
                }
            }
        }

        public Visibility UpdateBadgeVisibility
        {
            get { return _hasUpdate ? Visibility.Visible : Visibility.Collapsed; }
        }

        public bool IsPreview
        {
            get { return _isPreview; }
            set
            {
                if (_isPreview != value)
                {
                    _isPreview = value;
                    Notify("IsPreview");
                    Notify("PreviewBadgeVisibility");
                }
            }
        }

        public Visibility PreviewBadgeVisibility
        {
            get { return _isPreview ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Brush FirstColBrush
        {
            get { return _pinned ? AppTheme.Brush(AppTheme.SelectedFgColor) : AppTheme.Brush(AppTheme.TextMainColor); }
        }

        public string DisplayCol0
        {
            get { return (_pinned ? "↑ " : "") + (_col0 ?? ""); }
        }

        public string Col0 { get { return _col0; } set { if (_col0 != value) { _col0 = value ?? ""; Notify("Col0"); Notify("DisplayCol0"); } } }
        public string Col1 { get { return _col1; } set { if (_col1 != value) { _col1 = value ?? ""; Notify("Col1"); } } }
        public string Col2 { get { return _col2; } set { if (_col2 != value) { _col2 = value ?? ""; Notify("Col2"); } } }
        public string Col3 { get { return _col3; } set { if (_col3 != value) { _col3 = value ?? ""; Notify("Col3"); } } }
        public string Col4 { get { return _col4; } set { if (_col4 != value) { _col4 = value ?? ""; Notify("Col4"); } } }
        public string Col5 { get { return _col5; } set { if (_col5 != value) { _col5 = value ?? ""; Notify("Col5"); } } }

        public string GetByIndex(int index)
        {
            switch (index)
            {
                case 0: return DisplayCol0;
                case 1: return _col1;
                case 2: return _col2;
                case 3: return _col3;
                case 4: return _col4;
                case 5: return _col5;
                default: return "";
            }
        }

        public void SetActionVisual(int idx, string text, bool visible, bool enabled, bool muted, Brush bg, Brush fg, Brush border, string helpText)
        {
            Visibility newVis = visible ? Visibility.Visible : Visibility.Collapsed;
            Brush newBg = (!enabled || muted) ? AppTheme.Brush(AppTheme.DisabledBgColor) : bg;
            Brush newFg = (!enabled || muted) ? AppTheme.Brush(AppTheme.DisabledFgColor) : fg;
            Brush newBorder = (!enabled || muted) ? AppTheme.Brush(AppTheme.DisabledBorderColor) : border;

            if (ActionBtnText[idx] != text)
            {
                ActionBtnText[idx] = text;
                Notify("ActionText" + idx);
            }
            if (ActionBtnVisible[idx] != newVis)
            {
                ActionBtnVisible[idx] = newVis;
                Notify("ActionVis" + idx);
            }
            if (ActionBtnEnabled[idx] != enabled)
            {
                ActionBtnEnabled[idx] = enabled;
                Notify("ActionEnabled" + idx);
            }
            if (!Equals(ActionBtnBg[idx], newBg))
            {
                ActionBtnBg[idx] = newBg;
                Notify("ActionBg" + idx);
            }
            if (!Equals(ActionBtnFg[idx], newFg))
            {
                ActionBtnFg[idx] = newFg;
                Notify("ActionFg" + idx);
            }
            if (!Equals(ActionBtnBorder[idx], newBorder))
            {
                ActionBtnBorder[idx] = newBorder;
                Notify("ActionBorder" + idx);
            }
            if (ActionBtnToolTip[idx] != helpText)
            {
                ActionBtnToolTip[idx] = helpText;
                Notify("ActionTip" + idx);
            }
        }

        public readonly string[] ActionBtnText = new string[4] { "", "", "", "" };
        public readonly Visibility[] ActionBtnVisible = new Visibility[4] { Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed };
        public readonly bool[] ActionBtnEnabled = new bool[4] { true, true, true, true };
        public readonly Brush[] ActionBtnBg = new Brush[4];
        public readonly Brush[] ActionBtnFg = new Brush[4];
        public readonly Brush[] ActionBtnBorder = new Brush[4];
        public readonly string[] ActionBtnToolTip = new string[4];

        public string ActionText0 { get { return ActionBtnText[0]; } }
        public string ActionText1 { get { return ActionBtnText[1]; } }
        public string ActionText2 { get { return ActionBtnText[2]; } }
        public string ActionText3 { get { return ActionBtnText[3]; } }

        public Visibility ActionVis0 { get { return ActionBtnVisible[0]; } }
        public Visibility ActionVis1 { get { return ActionBtnVisible[1]; } }
        public Visibility ActionVis2 { get { return ActionBtnVisible[2]; } }
        public Visibility ActionVis3 { get { return ActionBtnVisible[3]; } }

        public bool ActionEnabled0 { get { return ActionBtnEnabled[0]; } }
        public bool ActionEnabled1 { get { return ActionBtnEnabled[1]; } }
        public bool ActionEnabled2 { get { return ActionBtnEnabled[2]; } }
        public bool ActionEnabled3 { get { return ActionBtnEnabled[3]; } }

        public Brush ActionBg0 { get { return ActionBtnBg[0]; } }
        public Brush ActionBg1 { get { return ActionBtnBg[1]; } }
        public Brush ActionBg2 { get { return ActionBtnBg[2]; } }
        public Brush ActionBg3 { get { return ActionBtnBg[3]; } }

        public Brush ActionFg0 { get { return ActionBtnFg[0]; } }
        public Brush ActionFg1 { get { return ActionBtnFg[1]; } }
        public Brush ActionFg2 { get { return ActionBtnFg[2]; } }
        public Brush ActionFg3 { get { return ActionBtnFg[3]; } }

        public Brush ActionBorder0 { get { return ActionBtnBorder[0]; } }
        public Brush ActionBorder1 { get { return ActionBtnBorder[1]; } }
        public Brush ActionBorder2 { get { return ActionBtnBorder[2]; } }
        public Brush ActionBorder3 { get { return ActionBtnBorder[3]; } }

        public string ActionTip0 { get { return ActionBtnToolTip[0]; } }
        public string ActionTip1 { get { return ActionBtnToolTip[1]; } }
        public string ActionTip2 { get { return ActionBtnToolTip[2]; } }
        public string ActionTip3 { get { return ActionBtnToolTip[3]; } }

        // Extra properties for SoftwareLibrary rows
        public bool IsMutedRow { get; set; }
        public Brush RowTextBrush
        {
            get
            {
                if (_pinned) return AppTheme.Brush(AppTheme.SelectedFgColor);
                return IsMutedRow ? AppTheme.Brush(AppTheme.TextMutedColor) : AppTheme.Brush(AppTheme.TextMainColor);
            }
        }
        public string RepositoryUrl { get; set; }

        public void Notify(string prop)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(prop));
        }
    }
}
