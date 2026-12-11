// Hallmark · theme: Dose (3/3, seed cpa-unified-manager-windows-b8c7·72f91af7·2026-12-02·r0) · scope: app · redesign: restyle · v2.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace CpaManager
{
    public static class AppTheme
    {
        // Warm morning paper & botanical emerald palette (Dose tokens)
        public static readonly Color WindowBgColor = (Color)ColorConverter.ConvertFromString("#F7F5EE");
        public static readonly Color SurfaceTintColor = (Color)ColorConverter.ConvertFromString("#F0F6F2");
        public static readonly Color SurfaceWellColor = (Color)ColorConverter.ConvertFromString("#EDEBE2");
        public static readonly Color CardBgColor = (Color)ColorConverter.ConvertFromString("#FDFCF8");
        public static readonly Color LogBgColor = (Color)ColorConverter.ConvertFromString("#FAF9F3");
        public static readonly Color BorderColor = (Color)ColorConverter.ConvertFromString("#CBD6CE");
        public static readonly Color BorderLightColor = (Color)ColorConverter.ConvertFromString("#E2EAE4");

        public static readonly Color TextMainColor = (Color)ColorConverter.ConvertFromString("#131F1A");
        public static readonly Color TextBodyColor = (Color)ColorConverter.ConvertFromString("#2A3932");
        public static readonly Color TextMutedColor = (Color)ColorConverter.ConvertFromString("#55685F");

        public static readonly Color DisabledBgColor = (Color)ColorConverter.ConvertFromString("#EFECE3");
        public static readonly Color DisabledBorderColor = (Color)ColorConverter.ConvertFromString("#DDD9CE");
        public static readonly Color DisabledFgColor = (Color)ColorConverter.ConvertFromString("#6E7B73");

        public static readonly Color PrimaryColor = (Color)ColorConverter.ConvertFromString("#0F7A5A");
        public static readonly Color PrimaryDeepColor = (Color)ColorConverter.ConvertFromString("#0B5E45");
        public static readonly Color PrimaryInkColor = (Color)ColorConverter.ConvertFromString("#F9FDFB");
        public static readonly Color FocusRingColor = (Color)ColorConverter.ConvertFromString("#0D6B4E");
        public static readonly Color SuccessColor = (Color)ColorConverter.ConvertFromString("#0F7A5A");

        public static readonly Color WarningColor = (Color)ColorConverter.ConvertFromString("#8A5A10");
        public static readonly Color WarningBgColor = (Color)ColorConverter.ConvertFromString("#FAF2E1");
        public static readonly Color WarningBorderColor = (Color)ColorConverter.ConvertFromString("#E0C796");

        public static readonly Color DangerColor = (Color)ColorConverter.ConvertFromString("#B43B3E");
        public static readonly Color DangerTextColor = (Color)ColorConverter.ConvertFromString("#992B2E");
        public static readonly Color DangerBgColor = (Color)ColorConverter.ConvertFromString("#FBECEB");
        public static readonly Color DangerBorderColor = (Color)ColorConverter.ConvertFromString("#E6B9B7");
        public static readonly Color BadgeDotColor = (Color)ColorConverter.ConvertFromString("#C94A3E");

        public static readonly Color SelectedBgColor = (Color)ColorConverter.ConvertFromString("#E4F4EC");
        public static readonly Color SelectedRowBgColor = (Color)ColorConverter.ConvertFromString("#DDF0E6");
        public static readonly Color SelectedBorderColor = (Color)ColorConverter.ConvertFromString("#A8D4BD");
        public static readonly Color SelectedFgColor = (Color)ColorConverter.ConvertFromString("#0B5E45");
        public static readonly Color FeatureOnBgColor = (Color)ColorConverter.ConvertFromString("#E4F4EC");

        private static readonly object _brushLock = new object();
        private static readonly Dictionary<Color, SolidColorBrush> _brushCache = new Dictionary<Color, SolidColorBrush>();

        public static SolidColorBrush Brush(Color c)
        {
            lock (_brushLock)
            {
                SolidColorBrush cached;
                if (_brushCache.TryGetValue(c, out cached)) return cached;
                SolidColorBrush b = new SolidColorBrush(c);
                b.Freeze();
                _brushCache[c] = b;
                return b;
            }
        }

        public static void ApplyStyle(FrameworkElement element, string key)
        {
            if (element == null || string.IsNullOrEmpty(key) || Application.Current == null) return;
            object style = Application.Current.TryFindResource(key);
            if (style is Style) element.Style = (Style)style;
        }

        public static bool SafeShellOpen(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            string trimmed = target.Trim();
            Uri uri;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out uri))
            {
                if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                        return true;
                    }
                    catch { return false; }
                }
            }
            if (File.Exists(trimmed) || Directory.Exists(trimmed))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(trimmed) { UseShellExecute = true });
                    return true;
                }
                catch { return false; }
            }
            return false;
        }

        private const string ThemeXaml = @"
<ResourceDictionary xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">

    <FontFamily x:Key=""AppFont"">Microsoft YaHei UI, Segoe UI, sans-serif</FontFamily>

    <SolidColorBrush x:Key=""WindowBgBrush"" Color=""#F7F5EE""/>
    <SolidColorBrush x:Key=""SurfaceTintBrush"" Color=""#F0F6F2""/>
    <SolidColorBrush x:Key=""SurfaceWellBrush"" Color=""#EDEBE2""/>
    <SolidColorBrush x:Key=""CardBgBrush"" Color=""#FDFCF8""/>
    <SolidColorBrush x:Key=""BorderBrushDefault"" Color=""#CBD6CE""/>
    <SolidColorBrush x:Key=""BorderLightBrush"" Color=""#E2EAE4""/>
    <SolidColorBrush x:Key=""TextMainBrush"" Color=""#131F1A""/>
    <SolidColorBrush x:Key=""TextBodyBrush"" Color=""#2A3932""/>
    <SolidColorBrush x:Key=""TextMutedBrush"" Color=""#55685F""/>
    <SolidColorBrush x:Key=""PrimaryBrush"" Color=""#0F7A5A""/>
    <SolidColorBrush x:Key=""PrimaryHoverBrush"" Color=""#0D6B4E""/>
    <SolidColorBrush x:Key=""PrimaryDeepBrush"" Color=""#0B5E45""/>
    <SolidColorBrush x:Key=""PrimaryInkBrush"" Color=""#F9FDFB""/>
    <SolidColorBrush x:Key=""FocusRingBrush"" Color=""#0D6B4E""/>
    <SolidColorBrush x:Key=""SuccessBrush"" Color=""#0F7A5A""/>
    <SolidColorBrush x:Key=""DangerBrush"" Color=""#B43B3E""/>
    <SolidColorBrush x:Key=""DangerDeepBrush"" Color=""#992B2E""/>
    <SolidColorBrush x:Key=""DangerBgBrush"" Color=""#FBECEB""/>
    <SolidColorBrush x:Key=""SelectedBgBrush"" Color=""#E4F4EC""/>
    <SolidColorBrush x:Key=""SelectedRowBgBrush"" Color=""#DDF0E6""/>
    <SolidColorBrush x:Key=""SelectedFgBrush"" Color=""#0B5E45""/>

    <DropShadowEffect x:Key=""CardShadow"" BlurRadius=""14"" ShadowDepth=""2"" Direction=""270"" Opacity=""0.06"" Color=""#131F1A""/>
    <DropShadowEffect x:Key=""MenuShadow"" BlurRadius=""18"" ShadowDepth=""4"" Direction=""270"" Opacity=""0.14"" Color=""#131F1A""/>
    <DropShadowEffect x:Key=""ToastShadow"" BlurRadius=""20"" ShadowDepth=""5"" Direction=""270"" Opacity=""0.15"" Color=""#131F1A""/>

    <!-- Keep Foreground inherited so Button / DataGridRow / MenuItem TextBlocks do not turn dark -->
    <Style TargetType=""TextBlock"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
    </Style>

    <Style TargetType=""Label"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""{StaticResource TextBodyBrush}""/>
        <Setter Property=""Padding"" Value=""0""/>
    </Style>

    <!-- Warm Ivory Floating ToolTip -->
    <Style TargetType=""ToolTip"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""Foreground"" Value=""#2A3932""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""11,8""/>
        <Setter Property=""HasDropShadow"" Value=""False""/>
        <Setter Property=""TextOptions.TextFormattingMode"" Value=""Display""/>
        <Setter Property=""TextOptions.TextRenderingMode"" Value=""ClearType""/>
        <Setter Property=""UseLayoutRounding"" Value=""True""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""ToolTip"">
                    <Grid Margin=""6,4,6,8"">
                        <Border Background=""{TemplateBinding Background}"" CornerRadius=""8"" Effect=""{StaticResource CardShadow}""/>
                        <Border Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""{TemplateBinding BorderThickness}""
                                CornerRadius=""8""
                                Padding=""{TemplateBinding Padding}""
                                SnapsToDevicePixels=""True"">
                            <ContentPresenter/>
                        </Border>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Dose Rounded ContextMenu & MenuItem -->
    <Style x:Key=""{x:Static MenuItem.SeparatorStyleKey}"" TargetType=""Separator"">
        <Setter Property=""Height"" Value=""1""/>
        <Setter Property=""Margin"" Value=""6,5""/>
        <Setter Property=""Background"" Value=""#E2EAE4""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Separator"">
                    <Border Height=""1"" Background=""{TemplateBinding Background}"" SnapsToDevicePixels=""True""/>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""ContextMenu"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""HasDropShadow"" Value=""False""/>
        <Setter Property=""TextOptions.TextFormattingMode"" Value=""Display""/>
        <Setter Property=""TextOptions.TextRenderingMode"" Value=""ClearType""/>
        <Setter Property=""UseLayoutRounding"" Value=""True""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""ContextMenu"">
                    <Grid Margin=""8,4,8,10"">
                        <Border Background=""#FDFCF8"" CornerRadius=""10"" Effect=""{StaticResource MenuShadow}""/>
                        <Border Background=""#FDFCF8""
                                BorderBrush=""#CBD6CE""
                                BorderThickness=""1""
                                CornerRadius=""10""
                                Padding=""6""
                                SnapsToDevicePixels=""True"">
                            <ItemsPresenter KeyboardNavigation.DirectionalNavigation=""Cycle""/>
                        </Border>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""MenuItem"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""MinHeight"" Value=""31""/>
        <Setter Property=""Padding"" Value=""10,5""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""MenuItem"">
                    <Grid>
                        <Border x:Name=""bd""
                                Background=""{TemplateBinding Background}""
                                CornerRadius=""6""
                                Padding=""{TemplateBinding Padding}"">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width=""*""/>
                                    <ColumnDefinition Width=""Auto""/>
                                </Grid.ColumnDefinitions>
                                <ContentPresenter Grid.Column=""0""
                                                  ContentSource=""Header""
                                                  VerticalAlignment=""Center""
                                                  RecognizesAccessKey=""True""/>
                                <TextBlock x:Name=""PART_Arrow""
                                           Grid.Column=""1""
                                           Text=""›""
                                           FontSize=""14""
                                           Margin=""16,0,0,1""
                                           VerticalAlignment=""Center""
                                           Foreground=""#55685F""
                                           Visibility=""Collapsed""/>
                            </Grid>
                        </Border>
                        <Popup x:Name=""PART_Popup""
                               AllowsTransparency=""True""
                               Placement=""Right""
                               HorizontalOffset=""-2""
                               VerticalOffset=""-6""
                               IsOpen=""{TemplateBinding IsSubmenuOpen}""
                               Focusable=""False""
                               PopupAnimation=""Fade"">
                            <Grid Margin=""6,4,8,10"">
                                <Border Background=""#FDFCF8"" CornerRadius=""10"" Effect=""{StaticResource MenuShadow}""/>
                                <Border Background=""#FDFCF8""
                                        BorderBrush=""#CBD6CE""
                                        BorderThickness=""1""
                                        CornerRadius=""10""
                                        Padding=""6""
                                        SnapsToDevicePixels=""True"">
                                    <StackPanel IsItemsHost=""True"" KeyboardNavigation.DirectionalNavigation=""Cycle""/>
                                </Border>
                            </Grid>
                        </Popup>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""Role"" Value=""SubmenuHeader"">
                            <Setter TargetName=""PART_Arrow"" Property=""Visibility"" Value=""Visible""/>
                        </Trigger>
                        <Trigger Property=""IsHighlighted"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#E4F4EC""/>
                            <Setter Property=""Foreground"" Value=""#0B5E45""/>
                            <Setter TargetName=""PART_Arrow"" Property=""Foreground"" Value=""#0F7A5A""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""MenuItemDanger"" TargetType=""MenuItem"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#992B2E""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""MinHeight"" Value=""31""/>
        <Setter Property=""Padding"" Value=""10,5""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""MenuItem"">
                    <Border x:Name=""bd""
                            Background=""{TemplateBinding Background}""
                            CornerRadius=""6""
                            Padding=""{TemplateBinding Padding}"">
                        <ContentPresenter ContentSource=""Header""
                                          VerticalAlignment=""Center""
                                          RecognizesAccessKey=""True""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsHighlighted"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#FBECEB""/>
                            <Setter Property=""Foreground"" Value=""#7F1D20""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter Property=""Foreground"" Value=""#B7ACA6""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Tactile Moulded Buttons (Dose Physical Keys) -->
    <Style TargetType=""Button"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""Padding"" Value=""13,5""/>
        <Setter Property=""MinHeight"" Value=""32""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Button"">
                    <Border x:Name=""focusRing"" BorderBrush=""Transparent"" BorderThickness=""1.5"" CornerRadius=""9"" Padding=""1"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""1,1,1,3""
                                CornerRadius=""8"">
                            <Border x:Name=""glint"" BorderBrush=""#80FFFFFF"" BorderThickness=""0,1,0,0""
                                    CornerRadius=""7"" Padding=""{TemplateBinding Padding}"">
                                <ContentPresenter HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""
                                                  VerticalAlignment=""{TemplateBinding VerticalContentAlignment}""
                                                  RecognizesAccessKey=""True""/>
                            </Border>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#F0F6F2""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#A8BEB0""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#E7EFEA""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1,1,1,1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,2,0,0""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""focusRing"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,1,0,1""/>
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""PrimaryButton"" TargetType=""Button"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""FontWeight"" Value=""SemiBold""/>
        <Setter Property=""Background"" Value=""#0F7A5A""/>
        <Setter Property=""Foreground"" Value=""#F9FDFB""/>
        <Setter Property=""BorderBrush"" Value=""#0B5E45""/>
        <Setter Property=""Padding"" Value=""14,5""/>
        <Setter Property=""MinHeight"" Value=""32""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Button"">
                    <Border x:Name=""focusRing"" BorderBrush=""Transparent"" BorderThickness=""1.5"" CornerRadius=""9"" Padding=""1"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""1,1,1,3""
                                CornerRadius=""8"">
                            <Border x:Name=""glint"" BorderBrush=""#3BFDFCF8"" BorderThickness=""0,1,0,0""
                                    CornerRadius=""7"" Padding=""{TemplateBinding Padding}"">
                                <ContentPresenter HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""
                                                  VerticalAlignment=""{TemplateBinding VerticalContentAlignment}""/>
                            </Border>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#0B5E45""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1,1,1,1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,2,0,0""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""focusRing"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,1,0,1""/>
                            <Setter TargetName=""glint"" Property=""BorderBrush"" Value=""Transparent""/>
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""SoftAccentButton"" TargetType=""Button"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""FontWeight"" Value=""SemiBold""/>
        <Setter Property=""Background"" Value=""#E4F4EC""/>
        <Setter Property=""Foreground"" Value=""#0B5E45""/>
        <Setter Property=""BorderBrush"" Value=""#A8D4BD""/>
        <Setter Property=""Padding"" Value=""13,5""/>
        <Setter Property=""MinHeight"" Value=""32""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Button"">
                    <Border x:Name=""focusRing"" BorderBrush=""Transparent"" BorderThickness=""1.5"" CornerRadius=""9"" Padding=""1"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""1,1,1,3""
                                CornerRadius=""8"">
                            <Border x:Name=""glint"" BorderBrush=""#99FDFCF8"" BorderThickness=""0,1,0,0""
                                    CornerRadius=""7"" Padding=""{TemplateBinding Padding}"">
                                <ContentPresenter HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""
                                                  VerticalAlignment=""{TemplateBinding VerticalContentAlignment}""/>
                            </Border>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#D6EEE2""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#8BC4A7""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#C6E6D6""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1,1,1,1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,2,0,0""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""focusRing"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,1,0,1""/>
                            <Setter TargetName=""glint"" Property=""BorderBrush"" Value=""Transparent""/>
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""SuccessButton"" TargetType=""Button"" BasedOn=""{StaticResource PrimaryButton}""/>

    <Style x:Key=""DangerButton"" TargetType=""Button"" BasedOn=""{StaticResource PrimaryButton}"">
        <Setter Property=""Background"" Value=""#B43B3E""/>
        <Setter Property=""BorderBrush"" Value=""#8E2A2D""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Button"">
                    <Border x:Name=""focusRing"" BorderBrush=""Transparent"" BorderThickness=""1.5"" CornerRadius=""9"" Padding=""1"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""1,1,1,3""
                                CornerRadius=""8"">
                            <Border x:Name=""glint"" BorderBrush=""#38FDFCF8"" BorderThickness=""0,1,0,0""
                                    CornerRadius=""7"" Padding=""{TemplateBinding Padding}"">
                                <ContentPresenter HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""
                                                  VerticalAlignment=""{TemplateBinding VerticalContentAlignment}""/>
                            </Border>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#9F3134""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#8E2A2D""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1,1,1,1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,2,0,0""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""focusRing"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,1,0,1""/>
                            <Setter TargetName=""glint"" Property=""BorderBrush"" Value=""Transparent""/>
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""RowActionButton"" TargetType=""Button"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""11.5""/>
        <Setter Property=""Padding"" Value=""6,2""/>
        <Setter Property=""MinHeight"" Value=""23""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Button"">
                    <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                            BorderBrush=""{TemplateBinding BorderBrush}""
                            BorderThickness=""1,1,1,2""
                            CornerRadius=""6""
                            Padding=""{TemplateBinding Padding}"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.88""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.95""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1,1,1,1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,1,0,0""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter TargetName=""bd"" Property=""Opacity"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0""/>
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                            <Setter Property=""Cursor"" Value=""Arrow""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key=""ChipButton"" TargetType=""Button"" BasedOn=""{StaticResource {x:Type Button}}"">
        <Setter Property=""Padding"" Value=""12,4""/>
        <Setter Property=""MinHeight"" Value=""28""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Button"">
                    <Border x:Name=""focusRing"" BorderBrush=""Transparent"" BorderThickness=""1.5"" CornerRadius=""15"" Padding=""1"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""1,1,1,2""
                                CornerRadius=""14""
                                Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#E4F4EC""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#A8D4BD""/>
                            <Setter Property=""Foreground"" Value=""#0B5E45""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#D6EEE2""/>
                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,1,0,0""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""focusRing"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- TextBox & PasswordBox -->
    <Style TargetType=""TextBox"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""9,5""/>
        <Setter Property=""MinHeight"" Value=""32""/>
        <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""TextBox"">
                    <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                            BorderBrush=""{TemplateBinding BorderBrush}""
                            BorderThickness=""{TemplateBinding BorderThickness}""
                            CornerRadius=""8"">
                        <ScrollViewer x:Name=""PART_ContentHost"" Margin=""2,0"" VerticalAlignment=""{TemplateBinding VerticalContentAlignment}""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#9EB0A4""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                        <Trigger Property=""IsReadOnly"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#F7F5EE""/>
                        </Trigger>
                        <Trigger Property=""IsEnabled"" Value=""False"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                            <Setter Property=""Foreground"" Value=""#6E7B73""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""PasswordBox"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""9,5""/>
        <Setter Property=""MinHeight"" Value=""32""/>
        <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""PasswordBox"">
                    <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                            BorderBrush=""{TemplateBinding BorderBrush}""
                            BorderThickness=""{TemplateBinding BorderThickness}""
                            CornerRadius=""8"">
                        <ScrollViewer x:Name=""PART_ContentHost"" Margin=""2,0"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Moulded Botanical ComboBox & ComboBoxItem -->
    <Style TargetType=""ComboBoxItem"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Padding"" Value=""9,5""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""ComboBoxItem"">
                    <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" CornerRadius=""6"" Padding=""{TemplateBinding Padding}"">
                        <ContentPresenter VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsHighlighted"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#E4F4EC""/>
                            <Setter Property=""Foreground"" Value=""#0B5E45""/>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#DDF0E6""/>
                            <Setter Property=""Foreground"" Value=""#0B5E45""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""ComboBox"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""10,4,6,4""/>
        <Setter Property=""MinHeight"" Value=""32""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""ComboBox"">
                    <Grid>
                        <ToggleButton x:Name=""ToggleBtn""
                                      IsChecked=""{Binding Path=IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}""
                                      Focusable=""False""
                                      ClickMode=""Press""
                                      Cursor=""Hand"">
                            <ToggleButton.Template>
                                <ControlTemplate TargetType=""ToggleButton"">
                                    <Border x:Name=""bd"" Background=""#FDFCF8"" BorderBrush=""#CBD6CE"" BorderThickness=""1,1,1,2"" CornerRadius=""8"">
                                        <Grid>
                                            <Grid.ColumnDefinitions>
                                                <ColumnDefinition Width=""*""/>
                                                <ColumnDefinition Width=""26""/>
                                            </Grid.ColumnDefinitions>
                                            <Path Grid.Column=""1"" Data=""M 0 0 L 4 4 L 8 0"" Stroke=""#55685F"" StrokeThickness=""1.5""
                                                  HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                                        </Grid>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""IsMouseOver"" Value=""True"">
                                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#9EB0A4""/>
                                            <Setter TargetName=""bd"" Property=""Background"" Value=""#F0F6F2""/>
                                        </Trigger>
                                        <Trigger Property=""IsChecked"" Value=""True"">
                                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#0D6B4E""/>
                                        </Trigger>
                                        <Trigger Property=""IsEnabled"" Value=""False"">
                                            <Setter TargetName=""bd"" Property=""Background"" Value=""#EFECE3""/>
                                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#DDD9CE""/>
                                            <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1""/>
                                        </Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter x:Name=""ContentSite""
                                          IsHitTestVisible=""False""
                                          Content=""{TemplateBinding SelectionBoxItem}""
                                          ContentTemplate=""{TemplateBinding SelectionBoxItemTemplate}""
                                          ContentTemplateSelector=""{TemplateBinding ItemTemplateSelector}""
                                          Margin=""10,4,28,4""
                                          VerticalAlignment=""Center""
                                          HorizontalAlignment=""Left""/>
                        <Popup x:Name=""PART_Popup""
                               Placement=""Bottom""
                               IsOpen=""{TemplateBinding IsDropDownOpen}""
                               AllowsTransparency=""True""
                               Focusable=""False""
                               PopupAnimation=""Slide"">
                            <Grid MinWidth=""{TemplateBinding ActualWidth}"" MaxHeight=""{TemplateBinding MaxDropDownHeight}"" Margin=""6,2,6,8"">
                                <Border Background=""#FDFCF8"" CornerRadius=""9"" Effect=""{StaticResource MenuShadow}""/>
                                <Border Background=""#FDFCF8"" BorderBrush=""#CBD6CE"" BorderThickness=""1"" CornerRadius=""9"" Padding=""5"">
                                    <ScrollViewer SnapsToDevicePixels=""True"">
                                        <StackPanel IsItemsHost=""True"" KeyboardNavigation.DirectionalNavigation=""Contained""/>
                                    </ScrollViewer>
                                </Border>
                            </Grid>
                        </Popup>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Slim Sage ScrollBar -->
    <Style x:Key=""SlimScrollThumb"" TargetType=""Thumb"">
        <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""Thumb"">
                    <Border x:Name=""bd"" Background=""#C1CEC5"" CornerRadius=""4"" Margin=""1""/>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#9EB0A4""/>
                        </Trigger>
                        <Trigger Property=""IsDragging"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#6F8376""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""ScrollBar"">
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""Width"" Value=""10""/>
        <Setter Property=""MinWidth"" Value=""10""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""ScrollBar"">
                    <Border Background=""{TemplateBinding Background}"">
                        <Track x:Name=""PART_Track"" IsDirectionReversed=""True"">
                            <Track.Thumb>
                                <Thumb Style=""{StaticResource SlimScrollThumb}""/>
                            </Track.Thumb>
                        </Track>
                    </Border>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
        <Style.Triggers>
            <Trigger Property=""Orientation"" Value=""Horizontal"">
                <Setter Property=""Width"" Value=""Auto""/>
                <Setter Property=""MinWidth"" Value=""0""/>
                <Setter Property=""Height"" Value=""10""/>
                <Setter Property=""MinHeight"" Value=""10""/>
                <Setter Property=""Template"">
                    <Setter.Value>
                        <ControlTemplate TargetType=""ScrollBar"">
                            <Border Background=""{TemplateBinding Background}"">
                                <Track x:Name=""PART_Track"" IsDirectionReversed=""False"">
                                    <Track.Thumb>
                                        <Thumb Style=""{StaticResource SlimScrollThumb}""/>
                                    </Track.Thumb>
                                </Track>
                            </Border>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Trigger>
        </Style.Triggers>
    </Style>

    <!-- CheckBox -->
    <Style TargetType=""CheckBox"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#2A3932""/>
        <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
    </Style>

    <!-- Emerald ProgressBar -->
    <Style TargetType=""ProgressBar"">
        <Setter Property=""Height"" Value=""8""/>
        <Setter Property=""Background"" Value=""#E2EAE4""/>
        <Setter Property=""Foreground"" Value=""#0F7A5A""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""0""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""ProgressBar"">
                    <Grid x:Name=""TemplateRoot"">
                        <Border Background=""{TemplateBinding Background}"" CornerRadius=""4""/>
                        <Border x:Name=""PART_Track"" CornerRadius=""4"" ClipToBounds=""True"">
                            <Grid>
                                <Border x:Name=""PART_Indicator"" HorizontalAlignment=""Left""
                                        Background=""{TemplateBinding Foreground}"" CornerRadius=""4""/>
                                <Border x:Name=""PART_GlowRect"" HorizontalAlignment=""Left"" Width=""80"" Visibility=""Collapsed""
                                        Background=""#4AA889"" CornerRadius=""4"" Opacity=""0.85"">
                                    <Border.RenderTransform>
                                        <TranslateTransform x:Name=""GlowTransform"" X=""-80""/>
                                    </Border.RenderTransform>
                                </Border>
                            </Grid>
                        </Border>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsIndeterminate"" Value=""True"">
                            <Setter TargetName=""PART_Indicator"" Property=""Width"" Value=""0""/>
                            <Setter TargetName=""PART_GlowRect"" Property=""Visibility"" Value=""Visible""/>
                            <Trigger.EnterActions>
                                <BeginStoryboard x:Name=""IndeterminateStoryboard"">
                                    <Storyboard RepeatBehavior=""Forever"">
                                        <DoubleAnimation Storyboard.TargetName=""GlowTransform""
                                                         Storyboard.TargetProperty=""X""
                                                         From=""-80"" To=""420"" Duration=""0:0:1.2""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </Trigger.EnterActions>
                            <Trigger.ExitActions>
                                <StopStoryboard BeginStoryboardName=""IndeterminateStoryboard""/>
                            </Trigger.ExitActions>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Dose TabControl & TabItem (FontWeight only on Header so content inherits Normal) -->
    <Style TargetType=""TabControl"">
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""0""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""TabControl"">
                    <Grid KeyboardNavigation.TabNavigation=""Local"">
                        <Grid.RowDefinitions>
                            <RowDefinition Height=""Auto""/>
                            <RowDefinition Height=""*""/>
                        </Grid.RowDefinitions>
                        <TabPanel x:Name=""HeaderPanel"" Grid.Row=""0"" IsItemsHost=""True"" Background=""Transparent"" Panel.ZIndex=""1"" Margin=""0,0,0,-1""/>
                        <Grid Grid.Row=""1"">
                            <Border x:Name=""ShadowBorder""
                                    Background=""{TemplateBinding Background}""
                                    BorderBrush=""{TemplateBinding BorderBrush}""
                                    BorderThickness=""{TemplateBinding BorderThickness}""
                                    CornerRadius=""0,12,12,12""
                                    Effect=""{StaticResource CardShadow}""/>
                            <Border x:Name=""ContentBorder""
                                    Background=""{TemplateBinding Background}""
                                    BorderBrush=""{TemplateBinding BorderBrush}""
                                    BorderThickness=""{TemplateBinding BorderThickness}""
                                    CornerRadius=""0,12,12,12""
                                    SnapsToDevicePixels=""True"">
                                <ContentPresenter x:Name=""PART_SelectedContentHost"" ContentSource=""SelectedContent"" Margin=""{TemplateBinding Padding}""/>
                            </Border>
                        </Grid>
                    </Grid>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""Tag"" Value=""SingleTab"">
                            <Setter TargetName=""HeaderPanel"" Property=""Visibility"" Value=""Collapsed""/>
                            <Setter TargetName=""ShadowBorder"" Property=""CornerRadius"" Value=""12""/>
                            <Setter TargetName=""ContentBorder"" Property=""CornerRadius"" Value=""12""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style TargetType=""TabItem"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""13""/>
        <Setter Property=""Foreground"" Value=""#55685F""/>
        <Setter Property=""Background"" Value=""#EDEBE2""/>
        <Setter Property=""Padding"" Value=""18,9""/>
        <Setter Property=""Cursor"" Value=""Hand""/>
        <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""TabItem"">
                    <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                            BorderBrush=""Transparent"" BorderThickness=""1,1,1,0""
                            CornerRadius=""10,10,0,0"" Margin=""0,2,3,0""
                            Padding=""{TemplateBinding Padding}"">
                        <Grid>
                            <Border x:Name=""accent"" Height=""2.5"" VerticalAlignment=""Top"" Margin=""-18,-9,-18,0""
                                    CornerRadius=""10,10,0,0"" Background=""Transparent""/>
                            <ContentPresenter ContentSource=""Header""
                                              TextBlock.FontWeight=""SemiBold""
                                              HorizontalAlignment=""Center""
                                              VerticalAlignment=""Center""/>
                        </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#E5E3D8""/>
                            <Setter Property=""Foreground"" Value=""#131F1A""/>
                        </Trigger>
                        <Trigger Property=""IsSelected"" Value=""True"">
                            <Setter TargetName=""bd"" Property=""Background"" Value=""#FDFCF8""/>
                            <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#CBD6CE""/>
                            <Setter TargetName=""bd"" Property=""Margin"" Value=""0,0,3,0""/>
                            <Setter TargetName=""accent"" Property=""Background"" Value=""#0F7A5A""/>
                            <Setter Property=""Foreground"" Value=""#0B5E45""/>
                            <Setter Property=""Panel.ZIndex"" Value=""2""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Soft Mint-Paper GroupBox Tray -->
    <Style TargetType=""GroupBox"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""Background"" Value=""#F0F6F2""/>
        <Setter Property=""BorderBrush"" Value=""#CBD6CE""/>
        <Setter Property=""BorderThickness"" Value=""1""/>
        <Setter Property=""Padding"" Value=""13""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""GroupBox"">
                    <Grid>
                        <Grid.RowDefinitions>
                            <RowDefinition Height=""Auto""/>
                            <RowDefinition Height=""*""/>
                        </Grid.RowDefinitions>
                        <ContentPresenter Grid.Row=""0"" ContentSource=""Header"" Margin=""2,0,0,6""
                                          TextBlock.FontWeight=""SemiBold"" TextBlock.Foreground=""#131F1A""/>
                        <Border Grid.Row=""1"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""{TemplateBinding BorderThickness}""
                                CornerRadius=""10""
                                Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter/>
                        </Border>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- Crisp Ledger DataGrid -->
    <Style TargetType=""DataGridColumnHeader"">
        <Setter Property=""FontFamily"" Value=""{StaticResource AppFont}""/>
        <Setter Property=""FontSize"" Value=""12""/>
        <Setter Property=""FontWeight"" Value=""SemiBold""/>
        <Setter Property=""Background"" Value=""#F0F6F2""/>
        <Setter Property=""Foreground"" Value=""#2A3932""/>
        <Setter Property=""BorderBrush"" Value=""#D5E0D8""/>
        <Setter Property=""BorderThickness"" Value=""0,0,1,1""/>
        <Setter Property=""Padding"" Value=""6,7""/>
        <Setter Property=""HorizontalContentAlignment"" Value=""Center""/>
        <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
        <Setter Property=""MinHeight"" Value=""34""/>
        <Style.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
                <Setter Property=""Background"" Value=""#E4F4EC""/>
                <Setter Property=""Foreground"" Value=""#131F1A""/>
            </Trigger>
        </Style.Triggers>
    </Style>

    <Style TargetType=""DataGridCell"">
        <Setter Property=""Background"" Value=""Transparent""/>
        <Setter Property=""BorderBrush"" Value=""Transparent""/>
        <Setter Property=""BorderThickness"" Value=""0""/>
        <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
        <Setter Property=""Padding"" Value=""4,0""/>
        <Setter Property=""Template"">
            <Setter.Value>
                <ControlTemplate TargetType=""DataGridCell"">
                    <Border Background=""{TemplateBinding Background}"" Padding=""{TemplateBinding Padding}"">
                        <ContentPresenter VerticalAlignment=""Center""/>
                    </Border>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
        <Style.Triggers>
            <Trigger Property=""IsSelected"" Value=""True"">
                <Setter Property=""Background"" Value=""Transparent""/>
                <Setter Property=""BorderBrush"" Value=""Transparent""/>
                <Setter Property=""Foreground"" Value=""#0B5E45""/>
            </Trigger>
        </Style.Triggers>
    </Style>

    <Style TargetType=""DataGridRow"">
        <Setter Property=""Background"" Value=""#FDFCF8""/>
        <Setter Property=""Foreground"" Value=""#131F1A""/>
        <Setter Property=""BorderThickness"" Value=""0""/>
        <Style.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
                <Setter Property=""Background"" Value=""#F3F8F5""/>
            </Trigger>
            <Trigger Property=""IsSelected"" Value=""True"">
                <Setter Property=""Background"" Value=""#DDF0E6""/>
                <Setter Property=""Foreground"" Value=""#131F1A""/>
            </Trigger>
        </Style.Triggers>
    </Style>
</ResourceDictionary>";

        public static void ApplyToApplication(Application app)
        {
            if (app == null) return;
            try
            {
                ResourceDictionary dict = (ResourceDictionary)XamlReader.Parse(ThemeXaml);
                app.Resources.MergedDictionaries.Add(dict);
            }
            catch
            {
            }
        }

        public static void ApplyWindowRendering(Window window)
        {
            if (window == null) return;
            window.Foreground = Brush(TextBodyColor);
            window.UseLayoutRounding = true;
            window.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(window, TextRenderingMode.ClearType);
            RenderOptions.SetClearTypeHint(window, ClearTypeHint.Enabled);
        }
    }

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

    public static class FolderPicker
    {
        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRCW { }

        [ComImport]
        [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
        }

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        public static string PickFolder(Window owner, string title, string initialDirectory)
        {
            IFileDialog dialog = null;
            IShellItem folderItem = null;
            IShellItem result = null;
            try
            {
                dialog = (IFileDialog)new FileOpenDialogRCW();
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x00000020 /* FOS_PICKFOLDERS */ | 0x00000040 /* FOS_FORCEFILESYSTEM */ | 0x00000008 /* FOS_NOCHANGEDIR */);
                if (!string.IsNullOrEmpty(title)) dialog.SetTitle(title);
                if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    Guid shellItemGuid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    if (SHCreateItemFromParsingName(Path.GetFullPath(initialDirectory), IntPtr.Zero, ref shellItemGuid, out folderItem) == 0 && folderItem != null)
                    {
                        dialog.SetFolder(folderItem);
                    }
                }
                IntPtr hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
                int hr = dialog.Show(hwnd);
                if (hr == 0)
                {
                    dialog.GetResult(out result);
                    string path;
                    result.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out path);
                    return path;
                }
                return null;
            }
            catch
            {
                using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = title ?? "";
                    if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
                    {
                        dlg.SelectedPath = initialDirectory;
                    }
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        return dlg.SelectedPath;
                    }
                    return null;
                }
            }
            finally
            {
                if (result != null) { try { Marshal.ReleaseComObject(result); } catch { } }
                if (folderItem != null) { try { Marshal.ReleaseComObject(folderItem); } catch { } }
                if (dialog != null) { try { Marshal.ReleaseComObject(dialog); } catch { } }
            }
        }
    }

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
