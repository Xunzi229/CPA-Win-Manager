using System;
using System.Windows;

namespace CpaManager
{
    public static class DialogPositioner
    {
        public static void CenterToOwner(Window dialog, Window owner)
        {
            if (dialog == null || owner == null) return;
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            EventHandler onLoaded = null;
            onLoaded = delegate(object s, EventArgs e)
            {
                dialog.SourceInitialized -= onLoaded;
                try
                {
                    double w = dialog.ActualWidth > 0 ? dialog.ActualWidth : dialog.Width;
                    double h = dialog.ActualHeight > 0 ? dialog.ActualHeight : dialog.Height;
                    if (double.IsNaN(w) || w <= 0) w = 540;
                    if (double.IsNaN(h) || h <= 0) h = 420;
                    double centerX = owner.Left + owner.ActualWidth / 2.0;
                    double centerY = owner.Top + owner.ActualHeight / 2.0;
                    double left, top, right, bottom;
                    RuntimeInfo.MonitorWorkAreaDip(centerX, centerY, owner, 0, 0,
                        SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight,
                        out left, out top, out right, out bottom);
                    double x = Math.Max(left + 8, Math.Min(centerX - w / 2.0, right - w - 8));
                    double y = Math.Max(top + 8, Math.Min(centerY - h / 2.0, bottom - h - 8));
                    dialog.Left = x;
                    dialog.Top = y;
                }
                catch { }
            };
            dialog.SourceInitialized += onLoaded;
        }
    }
}
