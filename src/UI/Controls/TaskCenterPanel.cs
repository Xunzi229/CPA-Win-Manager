using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace CpaManager
{
    internal sealed class TaskCenterPanel : Border
    {
        public TaskCenterPanel(TaskCenterViewModel model, Action close)
        {
            DataContext = model;
            Background = AppTheme.Brush(AppTheme.CardBgColor);
            BorderBrush = AppTheme.Brush(AppTheme.BorderColor);
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(8);
            Margin = new Thickness(16, 0, 16, 8);
            Padding = new Thickness(14, 12, 14, 10);

            var root = new DockPanel();
            var header = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var retry = new Button { Content = "重试失败项", Command = model.RetryFailedCommand };
            AppTheme.ApplyStyle(retry, "SoftAccentButton");
            HelpHintHelper.Attach(retry, "仅重试失败的检查和纯下载，不重复安装或打开安装向导。");
            actions.Children.Add(retry);
            actions.Children.Add(new Button { Content = "清空记录", Command = model.ClearCommand, Margin = new Thickness(8, 0, 8, 0) });
            var back = new Button { Content = "返回软件页" };
            back.Click += delegate { close(); };
            actions.Children.Add(back);
            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);
            var title = new StackPanel();
            title.Children.Add(new TextBlock { Text = "任务中心", FontWeight = FontWeights.Bold, FontSize = 17 });
            var summary = new TextBlock { Margin = new Thickness(0, 4, 0, 0), Foreground = AppTheme.Brush(AppTheme.TextMutedColor), TextWrapping = TextWrapping.Wrap };
            summary.SetBinding(TextBlock.TextProperty, new Binding("Summary"));
            title.Children.Add(summary);
            header.Children.Add(title);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var footer = new StackPanel();
            var notice = new TextBlock { Foreground = AppTheme.Brush(AppTheme.WarningColor), TextWrapping = TextWrapping.Wrap };
            notice.SetBinding(TextBlock.TextProperty, new Binding("Notice"));
            footer.Children.Add(notice);
            footer.Children.Add(new TextBlock
            {
                Text = "仅保留本次运行最近 200 条结束记录。清空记录不影响排队、下载或本地文件。",
                FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextMutedColor), TextWrapping = TextWrapping.Wrap
            });
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var body = new Grid { Margin = new Thickness(0, 12, 0, 8) };
            var table = new DataGrid
            {
                AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
                CanUserReorderColumns = false, CanUserSortColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
                RowHeight = 42, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = AppTheme.Brush(AppTheme.BorderLightColor),
                BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor), Background = Background,
                SelectionMode = DataGridSelectionMode.Single, ItemsSource = model.Items
            };
            table.Columns.Add(Column("软件", "Name", new DataGridLength(1, DataGridLengthUnitType.Star), 100));
            table.Columns.Add(Column("来源", "Source", 110, 80));
            table.Columns.Add(Column("任务", "ActionName", 92, 78));
            table.Columns.Add(Column("状态", "State", 74, 66));
            table.Columns.Add(Column("进度 / 结果", "Detail", new DataGridLength(1.6, DataGridLengthUnitType.Star), 110));
            var buttons = new FrameworkElementFactory(typeof(StackPanel));
            buttons.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            buttons.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            buttons.AppendChild(ActionButton("Pause", null));
            buttons.AppendChild(ActionButton("Cancel", "取消"));
            buttons.AppendChild(ActionButton("Retry", "重试"));
            table.Columns.Add(new DataGridTemplateColumn
            {
                Header = "操作", Width = 136, MinWidth = 132,
                CellTemplate = new DataTemplate { VisualTree = buttons }
            });
            body.Children.Add(table);
            var empty = new TextBlock
            {
                Text = "暂无任务。检查更新、下载或安装后，可在这里查看进度和结果。",
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 34, 12, 0)
            };
            empty.SetBinding(VisibilityProperty, new Binding("Empty") { Converter = new BooleanToVisibilityConverter() });
            body.Children.Add(empty);
            root.Children.Add(body);
            Child = root;
        }

        private static DataGridTextColumn Column(string title, string path, DataGridLength width, double minimum)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding(path)));
            style.Setters.Add(new Setter(MarginProperty, new Thickness(6, 0, 6, 0)));
            if (path == "State")
            {
                style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                style.Triggers.Add(OutcomeColor(TaskOutcome.Success, AppTheme.SuccessColor));
                style.Triggers.Add(OutcomeColor(TaskOutcome.Failed, AppTheme.DangerColor));
                style.Triggers.Add(OutcomeColor(TaskOutcome.Skipped, AppTheme.TextMutedColor));
                style.Triggers.Add(OutcomeColor(TaskOutcome.Cancelled, AppTheme.TextMutedColor));
            }
            return new DataGridTextColumn { Header = title, Binding = new Binding(path), ElementStyle = style, Width = width, MinWidth = minimum };
        }

        private static DataTrigger OutcomeColor(TaskOutcome outcome, Color color)
        {
            var trigger = new DataTrigger { Binding = new Binding("Outcome"), Value = outcome };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, AppTheme.Brush(color)));
            return trigger;
        }

        private static FrameworkElementFactory ActionButton(string name, string label)
        {
            var button = new FrameworkElementFactory(typeof(Button));
            button.SetBinding(Button.CommandProperty, new Binding(name + "Command"));
            button.SetBinding(VisibilityProperty, new Binding("Can" + name) { Converter = new BooleanToVisibilityConverter() });
            if (label == null) button.SetBinding(Button.ContentProperty, new Binding("PauseLabel"));
            else button.SetValue(Button.ContentProperty, label);
            button.SetValue(Button.PaddingProperty, new Thickness(9, 3, 9, 3));
            button.SetValue(MarginProperty, new Thickness(2, 0, 2, 0));
            button.SetValue(MinWidthProperty, 52.0);
            return button;
        }
    }
}
