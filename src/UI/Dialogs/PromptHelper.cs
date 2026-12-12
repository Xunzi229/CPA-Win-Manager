using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CpaManager
{
    public static class PromptHelper
    {
        public static void Info(Window owner, string title, string message)
        {
            ToastService.Show("info", title, message);
        }

        public static void Success(Window owner, string title, string message)
        {
            ToastService.Show("success", title, message);
        }

        public static void Warn(Window owner, string title, string message)
        {
            ToastService.Show("warn", title, message);
        }

        public static void Error(Window owner, string title, string message)
        {
            ToastService.Show("error", title, message);
        }

        public static bool Confirm(Window owner, string title, string message, bool defaultNo)
        {
            Window dlg = new Window();
            dlg.Title = title ?? "确认";
            dlg.Owner = owner;
            dlg.ResizeMode = ResizeMode.NoResize;
            dlg.SizeToContent = SizeToContent.WidthAndHeight;
            dlg.WindowStyle = WindowStyle.SingleBorderWindow;
            dlg.Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(dlg);
            if (owner != null && owner.Icon != null) dlg.Icon = owner.Icon;
            DialogPositioner.CenterToOwner(dlg, owner);

            bool destructive = defaultNo ||
                (title != null && (title.Contains("卸载") || title.Contains("清空") || title.Contains("清理") || title.Contains("移除") || title.Contains("重置")));
            Color accent = destructive ? AppTheme.DangerColor : AppTheme.PrimaryColor;
            Color badgeBg = destructive ? AppTheme.DangerBgColor : AppTheme.SelectedBgColor;
            Color badgeBorder = destructive ? AppTheme.DangerBorderColor : AppTheme.SelectedBorderColor;

            Border frame = new Border
            {
                Margin = new Thickness(16),
                Background = AppTheme.Brush(AppTheme.CardBgColor),
                BorderBrush = AppTheme.Brush(AppTheme.BorderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 16, 18, 16)
            };

            StackPanel root = new StackPanel();
            root.MinWidth = 350;
            root.MaxWidth = 470;

            Grid contentRow = new Grid { Margin = new Thickness(0, 0, 0, 16) };
            contentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            contentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border badge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Background = AppTheme.Brush(badgeBg),
                BorderBrush = AppTheme.Brush(badgeBorder),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 12, 0)
            };
            badge.Child = new TextBlock
            {
                Text = destructive ? "!" : "?",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = AppTheme.Brush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 0);
            contentRow.Children.Add(badge);

            StackPanel textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(new TextBlock
            {
                Text = title ?? "确认",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = AppTheme.Brush(AppTheme.TextMainColor),
                TextWrapping = TextWrapping.Wrap
            });
            textCol.Children.Add(new TextBlock
            {
                Text = message ?? "",
                FontSize = 12.5,
                Foreground = AppTheme.Brush(AppTheme.TextBodyColor),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(textCol, 1);
            contentRow.Children.Add(textCol);
            root.Children.Add(contentRow);

            StackPanel btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Button cancelBtn = new Button
            {
                Content = "取消",
                IsCancel = true,
                MinWidth = 76,
                Margin = new Thickness(0, 0, 8, 0)
            };
            cancelBtn.Click += delegate { dlg.DialogResult = false; };

            Button okBtn = new Button
            {
                Content = "确定",
                IsDefault = !defaultNo,
                MinWidth = 82
            };
            string okKey = destructive ? "DangerButton" : "PrimaryButton";
            object okStyle = Application.Current != null ? Application.Current.TryFindResource(okKey) : null;
            if (okStyle is Style) okBtn.Style = (Style)okStyle;
            okBtn.Click += delegate { dlg.DialogResult = true; };

            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            root.Children.Add(btnRow);
            frame.Child = root;
            dlg.Content = frame;

            dlg.Loaded += delegate
            {
                if (defaultNo) cancelBtn.Focus();
                else okBtn.Focus();
            };

            return dlg.ShowDialog() == true;
        }

        public static string AskString(Window owner, string title, string prompt, string initialValue, bool isPassword)
        {
            Window dlg = new Window();
            dlg.Title = title;
            dlg.Owner = owner;
            dlg.ResizeMode = ResizeMode.NoResize;
            dlg.SizeToContent = SizeToContent.WidthAndHeight;
            dlg.WindowStyle = WindowStyle.SingleBorderWindow;
            dlg.Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(dlg);
            if (owner != null && owner.Icon != null) dlg.Icon = owner.Icon;
            DialogPositioner.CenterToOwner(dlg, owner);

            Border frame = new Border
            {
                Margin = new Thickness(16),
                Background = AppTheme.Brush(AppTheme.CardBgColor),
                BorderBrush = AppTheme.Brush(AppTheme.BorderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 16, 18, 16)
            };

            StackPanel root = new StackPanel();
            root.MinWidth = 380;

            TextBlock lbl = new TextBlock();
            lbl.Text = prompt;
            lbl.FontWeight = FontWeights.SemiBold;
            lbl.TextWrapping = TextWrapping.Wrap;
            lbl.Margin = new Thickness(0, 0, 0, 10);
            lbl.Foreground = AppTheme.Brush(AppTheme.TextMainColor);
            root.Children.Add(lbl);

            TextBox tb = null;
            PasswordBox pb = null;
            if (isPassword)
            {
                pb = new PasswordBox();
                pb.Margin = new Thickness(0, 0, 0, 16);
                root.Children.Add(pb);
            }
            else
            {
                tb = new TextBox();
                tb.Text = initialValue ?? "";
                tb.Margin = new Thickness(0, 0, 0, 16);
                root.Children.Add(tb);
            }

            StackPanel btnRow = new StackPanel();
            btnRow.Orientation = Orientation.Horizontal;
            btnRow.HorizontalAlignment = HorizontalAlignment.Right;

            Button cancelBtn = new Button();
            cancelBtn.Content = "取消";
            cancelBtn.IsCancel = true;
            cancelBtn.MinWidth = 76;
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Click += delegate { dlg.DialogResult = false; };

            Button okBtn = new Button();
            okBtn.Content = "确定";
            okBtn.IsDefault = true;
            okBtn.MinWidth = 82;
            object primaryStyle = Application.Current != null ? Application.Current.TryFindResource("PrimaryButton") : null;
            if (primaryStyle is Style) okBtn.Style = (Style)primaryStyle;
            okBtn.Click += delegate { dlg.DialogResult = true; };

            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            root.Children.Add(btnRow);
            frame.Child = root;
            dlg.Content = frame;

            dlg.Loaded += delegate
            {
                if (pb != null) pb.Focus();
                else if (tb != null) { tb.Focus(); tb.SelectAll(); }
            };

            bool? ok = dlg.ShowDialog();
            if (ok == true)
            {
                return pb != null ? pb.Password : tb.Text;
            }
            return null;
        }
    }
}
