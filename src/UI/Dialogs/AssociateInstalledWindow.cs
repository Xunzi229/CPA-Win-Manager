using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace CpaManager
{
    public sealed class AssociateInstalledWindow : Window
    {
        public AssociateInstalledWindow(Window owner, string profileName, List<InstalledRecord> snapshot, Func<InstalledRecord, bool> onConfirm)
        {
            Title = "关联已安装软件 — " + profileName;
            Owner = owner;
            Width = 850;
            Height = 440;
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            if (owner != null && owner.Icon != null) Icon = owner.Icon;
            DialogPositioner.CenterToOwner(this, owner);

            Grid root = new Grid();
            root.Margin = new Thickness(14);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock tip = new TextBlock();
            tip.Text = "选择本机已安装的软件，关联后自动读取其版本和安装位置。名称不同也可以手动关联。";
            Grid.SetRow(tip, 0);
            root.Children.Add(tip);

            TextBox searchBox = new TextBox();
            searchBox.Margin = new Thickness(0, 8, 0, 8);
            Grid.SetRow(searchBox, 1);
            root.Children.Add(searchBox);

            ObservableCollection<SoftwareTableRow> rows = new ObservableCollection<SoftwareTableRow>();
            Dictionary<string, InstalledRecord> byId = new Dictionary<string, InstalledRecord>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Count; i++) byId[snapshot[i].Id] = snapshot[i];

            DataGrid grid = new DataGrid();
            grid.AutoGenerateColumns = false;
            grid.IsReadOnly = true;
            grid.SelectionMode = DataGridSelectionMode.Single;
            grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            grid.HorizontalGridLinesBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            grid.Background = AppTheme.Brush(AppTheme.CardBgColor);
            grid.BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            grid.BorderThickness = new Thickness(1);
            grid.RowHeight = 30;
            grid.ItemsSource = rows;

            grid.Columns.Add(BuildTextColumn("已安装软件", "Col0", 240, false));
            grid.Columns.Add(BuildTextColumn("版本", "Col1", 110, false));
            grid.Columns.Add(BuildTextColumn("安装目录", "Col2", 420, true));

            Grid.SetRow(grid, 2);
            root.Children.Add(grid);

            Button confirmBtn = new Button();
            confirmBtn.Content = "关联所选软件";
            object pStyle = Application.Current != null ? Application.Current.TryFindResource("PrimaryButton") : null;
            if (pStyle is Style) confirmBtn.Style = (Style)pStyle;
            confirmBtn.HorizontalAlignment = HorizontalAlignment.Right;
            confirmBtn.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(confirmBtn, 3);
            root.Children.Add(confirmBtn);

            Content = root;

            Action populate = delegate
            {
                rows.Clear();
                string q = (searchBox.Text ?? "").Trim().ToLowerInvariant();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    InstalledRecord rec = snapshot[i];
                    if (string.IsNullOrEmpty(q) || rec.Name.ToLowerInvariant().Contains(q))
                    {
                        SoftwareTableRow r = new SoftwareTableRow();
                        r.Id = rec.Id;
                        r.Col0 = rec.Name;
                        r.Col1 = string.IsNullOrEmpty(rec.Version) ? "未知" : rec.Version;
                        r.Col2 = string.IsNullOrEmpty(rec.Directory) ? "未知" : rec.Directory;
                        rows.Add(r);
                    }
                }
            };

            Action confirm = delegate
            {
                SoftwareTableRow sel = grid.SelectedItem as SoftwareTableRow;
                if (sel == null) return;
                InstalledRecord rec;
                if (byId.TryGetValue(sel.Id, out rec) && onConfirm(rec))
                {
                    Close();
                }
            };

            populate();
            searchBox.TextChanged += delegate { populate(); };
            grid.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e)
            {
                if (grid.SelectedItem != null) confirm();
            };
            confirmBtn.Click += delegate { confirm(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            };
            Loaded += delegate { searchBox.Focus(); };
        }

        private static DataGridTemplateColumn BuildTextColumn(string header, string bindingPath, double width, bool star)
        {
            DataGridTemplateColumn col = new DataGridTemplateColumn();
            col.Header = header;
            col.Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width, DataGridLengthUnitType.Pixel);
            DataTemplate tpl = new DataTemplate();
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(bindingPath));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tpl.VisualTree = tb;
            col.CellTemplate = tpl;
            return col;
        }
    }
}
