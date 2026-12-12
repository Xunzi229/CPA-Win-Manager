using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace CpaManager
{
    public static class ToastService
    {
        private sealed class ToastItem
        {
            public string Level;
            public string Title;
            public string Message;
        }

        private static readonly object _sync = new object();
        private static readonly Queue<ToastItem> _pending = new Queue<ToastItem>();
        private static Panel _hostPanel;

        public static void Attach(Panel hostPanel)
        {
            lock (_sync)
            {
                _hostPanel = hostPanel;
            }
            FlushPending();
        }

        public static void Detach()
        {
            Panel oldHost;
            lock (_sync)
            {
                oldHost = _hostPanel;
                _hostPanel = null;
                _pending.Clear();
            }
            if (oldHost != null)
            {
                try
                {
                    for (int i = 0; i < oldHost.Children.Count; i++)
                    {
                        FrameworkElement child = oldHost.Children[i] as FrameworkElement;
                        if (child != null && child.Tag is DispatcherTimer)
                        {
                            ((DispatcherTimer)child.Tag).Stop();
                        }
                    }
                    oldHost.Children.Clear();
                }
                catch { }
            }
        }

        public static void FlushPending()
        {
            Application app = Application.Current;
            if (app == null || app.Dispatcher == null) return;
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(FlushPending));
                return;
            }
            List<ToastItem> drained = null;
            Panel host;
            lock (_sync)
            {
                host = _hostPanel;
                if (host == null || _pending.Count == 0) return;
                drained = new List<ToastItem>();
                while (_pending.Count > 0) drained.Add(_pending.Dequeue());
            }
            for (int i = 0; i < drained.Count; i++)
            {
                RenderToast(host, drained[i]);
            }
        }

        public static void Show(string level, string title, string message)
        {
            Application app = Application.Current;
            if (app == null || app.Dispatcher == null) return;
            ToastItem item = new ToastItem
            {
                Level = string.IsNullOrEmpty(level) ? "info" : level,
                Title = title ?? "",
                Message = message ?? ""
            };
            Action post = delegate
            {
                Panel host;
                lock (_sync)
                {
                    host = _hostPanel;
                    if (host == null)
                    {
                        if (_pending.Count < 8) _pending.Enqueue(item);
                        return;
                    }
                }
                RenderToast(host, item);
            };
            if (app.Dispatcher.CheckAccess()) post();
            else app.Dispatcher.BeginInvoke(post);
        }

        private static void Palette(string level, out Color accent, out Color badgeBg, out Color borderColor, out string glyph, out double seconds)
        {
            if (level == "success")
            {
                accent = AppTheme.PrimaryColor;
                badgeBg = AppTheme.SelectedBgColor;
                borderColor = AppTheme.SelectedBorderColor;
                glyph = "✓";
                seconds = 3.8;
            }
            else if (level == "warn")
            {
                accent = AppTheme.WarningColor;
                badgeBg = AppTheme.WarningBgColor;
                borderColor = AppTheme.WarningBorderColor;
                glyph = "!";
                seconds = 5.5;
            }
            else if (level == "error")
            {
                accent = AppTheme.DangerColor;
                badgeBg = AppTheme.DangerBgColor;
                borderColor = AppTheme.DangerBorderColor;
                glyph = "×";
                seconds = 6.0;
            }
            else
            {
                accent = AppTheme.PrimaryDeepColor;
                badgeBg = AppTheme.SurfaceTintColor;
                borderColor = AppTheme.BorderColor;
                glyph = "i";
                seconds = 3.8;
            }
        }

        private static void RenderToast(Panel host, ToastItem item)
        {
            try
            {
                while (host.Children.Count >= 4)
                {
                    FrameworkElement evicted = host.Children[0] as FrameworkElement;
                    if (evicted != null && evicted.Tag is DispatcherTimer)
                    {
                        ((DispatcherTimer)evicted.Tag).Stop();
                    }
                    host.Children.RemoveAt(0);
                }

                Color accentColor, badgeBgColor, borderColor;
                string glyph;
                double durationSec;
                Palette(item.Level, out accentColor, out badgeBgColor, out borderColor, out glyph, out durationSec);

                TranslateTransform slide = new TranslateTransform(24, 0);
                Grid wrap = new Grid
                {
                    Width = 348,
                    Margin = new Thickness(0, 8, 0, 0),
                    Opacity = 0,
                    RenderTransform = slide
                };

                Border shadow = new Border
                {
                    Background = AppTheme.Brush(AppTheme.CardBgColor),
                    CornerRadius = new CornerRadius(10)
                };
                object shadowRes = Application.Current != null ? Application.Current.TryFindResource("ToastShadow") : null;
                if (shadowRes is Effect)
                {
                    shadow.Effect = (Effect)shadowRes;
                }
                else
                {
                    shadow.Effect = new DropShadowEffect
                    {
                        BlurRadius = 20,
                        ShadowDepth = 5,
                        Direction = 270,
                        Opacity = 0.15,
                        Color = AppTheme.TextMainColor
                    };
                }
                wrap.Children.Add(shadow);

                Border card = new Border
                {
                    Background = AppTheme.Brush(AppTheme.CardBgColor),
                    BorderBrush = AppTheme.Brush(borderColor),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    ClipToBounds = true,
                    SnapsToDevicePixels = true
                };

                Grid body = new Grid { Margin = new Thickness(13, 11, 11, 11) };
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border iconBadge = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    Background = AppTheme.Brush(badgeBgColor),
                    BorderBrush = AppTheme.Brush(borderColor),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 0, 0)
                };
                iconBadge.Child = new TextBlock
                {
                    Text = glyph,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Foreground = AppTheme.Brush(accentColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(iconBadge, 0);
                body.Children.Add(iconBadge);

                StackPanel textStack = new StackPanel { Margin = new Thickness(10, 0, 8, 0) };
                textStack.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(item.Title) ? "提示" : item.Title,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = AppTheme.Brush(AppTheme.TextMainColor),
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(item.Message))
                {
                    textStack.Children.Add(new TextBlock
                    {
                        Text = item.Message,
                        FontSize = 12,
                        Foreground = AppTheme.Brush(AppTheme.TextBodyColor),
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                Grid.SetColumn(textStack, 1);
                body.Children.Add(textStack);

                TextBlock closeBtn = new TextBlock
                {
                    Text = "✕",
                    FontSize = 11,
                    Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(4, 0, 4, 2),
                    VerticalAlignment = VerticalAlignment.Top
                };
                closeBtn.MouseEnter += delegate { closeBtn.Foreground = AppTheme.Brush(AppTheme.TextMainColor); };
                closeBtn.MouseLeave += delegate { closeBtn.Foreground = AppTheme.Brush(AppTheme.TextMutedColor); };
                Grid.SetColumn(closeBtn, 2);
                body.Children.Add(closeBtn);

                card.Child = body;
                wrap.Children.Add(card);

                host.Children.Add(wrap);

                bool closing = false;
                DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(durationSec) };
                wrap.Tag = timer;
                Action dismiss = delegate
                {
                    if (closing) return;
                    closing = true;
                    timer.Stop();
                    DoubleAnimation fadeOut = new DoubleAnimation(wrap.Opacity, 0.0, TimeSpan.FromMilliseconds(180));
                    fadeOut.Completed += delegate
                    {
                        try { host.Children.Remove(wrap); } catch { }
                    };
                    wrap.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                };
                timer.Tick += delegate { dismiss(); };
                closeBtn.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    dismiss();
                };
                wrap.MouseEnter += delegate { if (!closing) timer.Stop(); };
                wrap.MouseLeave += delegate { if (!closing) timer.Start(); };

                DoubleAnimation fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220));
                DoubleAnimation slideIn = new DoubleAnimation(24.0, 0.0, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                wrap.BeginAnimation(UIElement.OpacityProperty, fadeIn);
                slide.BeginAnimation(TranslateTransform.XProperty, slideIn);
                timer.Start();
            }
            catch
            {
            }
        }
    }
}
