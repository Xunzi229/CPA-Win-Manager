using System.Windows;
using System.Windows.Controls;

namespace CpaManager
{
    public static class HelpHintHelper
    {
        public static void Attach(FrameworkElement element, string text)
        {
            if (element == null || string.IsNullOrEmpty(text)) return;
            ToolTipService.SetInitialShowDelay(element, 800);
            ToolTipService.SetShowDuration(element, 20000);
            ToolTipService.SetBetweenShowDelay(element, 200);
            ToolTip tt = new ToolTip();
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.TextWrapping = TextWrapping.Wrap;
            tb.MaxWidth = 380;
            tt.Content = tb;
            element.ToolTip = tt;
        }
    }
}
