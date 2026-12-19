using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace CpaManager
{
    internal sealed class TaskProgressPanel : StackPanel
    {
        public TaskProgressPanel(TaskProgressViewModel tasks, int spacing, Button restartAdmin = null, int statusBottom = 8)
        {
            DataContext = tasks;
            var visibility = new BooleanToVisibilityConverter();
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, spacing, 0, statusBottom) };
            status.SetBinding(TextBlock.TextProperty, new Binding("Status") { Mode = BindingMode.OneWay });
            Children.Add(status);
            if (restartAdmin != null)
            {
                restartAdmin.SetBinding(VisibilityProperty, new Binding("ShowRestartAdmin") { Converter = visibility });
                Children.Add(restartAdmin);
            }

            var row = new Grid { Margin = new Thickness(0, 0, 0, spacing) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var bar = new ProgressBar { Maximum = 100, Minimum = 0, VerticalAlignment = VerticalAlignment.Center };
            bar.SetBinding(ProgressBar.ValueProperty, new Binding("Percent") { Mode = BindingMode.OneWay });
            bar.SetBinding(ProgressBar.IsIndeterminateProperty, new Binding("IsIndeterminate"));
            bar.SetBinding(VisibilityProperty, new Binding("ShowProgress") { Converter = visibility });
            row.Children.Add(bar);

            var pause = new Button { Width = 34, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(8, 0, 0, 0) };
            pause.SetBinding(Button.CommandProperty, new Binding("PauseCommand"));
            pause.SetBinding(Button.ContentProperty, new Binding("PauseLabel"));
            pause.SetBinding(VisibilityProperty, new Binding("CanPause") { Converter = visibility });
            Grid.SetColumn(pause, 1);
            row.Children.Add(pause);

            var cancel = new Button { Content = tasks is SoftwareTasksViewModel ? "取消本页全部" : "取消任务", Margin = new Thickness(8, 0, 0, 0) };
            cancel.SetBinding(Button.CommandProperty, new Binding("CancelCommand"));
            cancel.SetBinding(VisibilityProperty, new Binding("CanCancel") { Converter = visibility });
            Grid.SetColumn(cancel, 2);
            row.Children.Add(cancel);
            Children.Add(row);
        }
    }
}
