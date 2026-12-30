using Microsoft.Win32;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Binding = System.Windows.Data.Binding;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using Control = System.Windows.Controls.Control;
using FontFamily = System.Windows.Media.FontFamily;
using SystemColors = System.Windows.SystemColors;

namespace OpenUsage.Windows;

public static partial class PresentationTheme
{
    internal enum ThemeMode
    {
        Light,
        Dark,
        HighContrast
    }

    private static readonly object CacheLock = new();
    private static readonly Dictionary<ThemeMode, ResourceDictionary> ThemeCache = [];
    private static readonly FontFamily DefaultFont = new("Segoe UI Variable, Segoe UI");
    private static readonly (string Key, string Hex)[] DarkColors =
    [
        ("Background", "#0B0C10"), ("Surface", "#101116"), ("Raised", "#181A22"),
        ("Foreground", "#F4F5F8"), ("Muted", "#9FA4B2"), ("Border", "#2A2D38"),
        ("MiniDivider", "#232630"), ("MiniRingTrack", "#2B2E3A"),
        ("Accent", "#9A78FF"), ("OnAccent", "#1B0A26"), ("AccentSoft", "#2A1E3B"), ("Warning", "#FF985A"),
        ("Danger", "#FF453A"), ("Success", "#30D158"), ("Track", "#262934"),
        ("S5h", "#9A78FF"), ("Swk", "#36D98B"), ("PaceTick", "#F4F5F8"),
        ("CalmRingClaude", "#E5A98F"), ("CalmRingCodex", "#82B8F8"),
        ("CalmRingAntigravity", "#B39DF3"), ("CalmRingGrok", "#6ED6C9"),
        ("CalmRingNeutral", "#CBD5E1"), ("CalmStatus", "#93C5FD")
    ];
    private static readonly (string Key, string Hex)[] LightColors =
    [
        ("Background", "#FCFCFD"), ("Surface", "#F2F2F5"), ("Raised", "#FFFFFF"),
        ("Foreground", "#202127"), ("Muted", "#64656D"), ("Border", "#E0E1E6"),
        ("MiniDivider", "#E2E4EC"), ("MiniRingTrack", "#D8DCE6"),
        ("Accent", "#9B30D0"), ("OnAccent", "#FFFFFF"), ("AccentSoft", "#F3E8FB"), ("Warning", "#945700"),
        ("Danger", "#C73A33"), ("Success", "#1C7842"), ("Track", "#DDE0E5"),
        ("S5h", "#9B30D0"), ("Swk", "#087F48"), ("PaceTick", "#202127"),
        ("CalmRingClaude", "#C76B45"), ("CalmRingCodex", "#2E74C9"),
        ("CalmRingAntigravity", "#6F4AD8"), ("CalmRingGrok", "#158F82"),
        ("CalmRingNeutral", "#526072"), ("CalmStatus", "#2563EB")
    ];
    private static bool? cachedSystemDark;

    internal static Func<bool> SystemDarkReader { get; set; } = ReadSystemDarkFromRegistry;
    internal static Func<bool> ClientAreaAnimationReader { get; set; } = () => SystemParameters.ClientAreaAnimation;
    internal static int RegistryReadCount { get; private set; }
    internal static int XamlParseCount { get; private set; }
    internal static int SystemThemeVersion { get; private set; }

    internal static event Action? SystemThemeChanged;

    static PresentationTheme()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    internal static bool IsThemePreferenceCategory(UserPreferenceCategory category)
        => category is UserPreferenceCategory.General
            or UserPreferenceCategory.Color
            or UserPreferenceCategory.Accessibility
            or UserPreferenceCategory.VisualStyle;

    internal static void HandleUserPreferenceChanged(UserPreferenceCategory category)
    {
        if (!IsThemePreferenceCategory(category)) return;
        InvalidateSystemThemeCache();
        SystemThemeChanged?.Invoke();
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
        => HandleUserPreferenceChanged(e.Category);

    internal static void InvalidateSystemThemeCache()
    {
        lock (CacheLock)
        {
            cachedSystemDark = null;
            ThemeCache.Remove(ThemeMode.HighContrast);
            SystemThemeVersion++;
        }
    }

    private static bool ReadSystemDarkFromRegistry()
    {
        using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return settings?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }

    private static bool IsSystemDark()
    {
        lock (CacheLock)
        {
            if (cachedSystemDark is bool cached) return cached;
            RegistryReadCount++;
            var dark = SystemDarkReader();
            cachedSystemDark = dark;
            return dark;
        }
    }

    public static bool IsDark(DisplayPreferences display)
    {
        if (SystemParameters.HighContrast) return SystemColors.WindowColor.R < 128;
        if (display.Theme != ColorTheme.System) return display.Theme == ColorTheme.Dark;
        return IsSystemDark();
    }

    internal static ThemeMode ResolveMode(DisplayPreferences display)
    {
        if (SystemParameters.HighContrast) return ThemeMode.HighContrast;
        return IsDark(display) ? ThemeMode.Dark : ThemeMode.Light;
    }

    private static ResourceDictionary GetResources(ThemeMode mode)
    {
        lock (CacheLock)
        {
            if (ThemeCache.TryGetValue(mode, out var cached)) return cached;
            var resources = BuildResources(mode);
            ThemeCache[mode] = resources;
            return resources;
        }
    }

    private static ResourceDictionary BuildResources(ThemeMode mode)
    {
        var resources = (ResourceDictionary)XamlReader.Parse(Styles);
        XamlParseCount++;
        if (mode == ThemeMode.HighContrast)
        {
            foreach (var key in new[] { "Background", "Surface", "Raised", "AccentSoft" }) resources[key] = SystemColors.WindowBrush;
            foreach (var key in new[] { "Foreground", "Muted", "Border", "MiniDivider", "MiniRingTrack", "Track", "PaceTick" }) resources[key] = SystemColors.WindowTextBrush;
            foreach (var key in new[] { "Accent", "Success", "Warning", "Danger", "S5h", "Swk", "CalmRingClaude", "CalmRingCodex", "CalmRingAntigravity", "CalmRingGrok", "CalmRingNeutral", "CalmStatus" }) resources[key] = SystemColors.HighlightBrush;
            resources["OnAccent"] = SystemColors.HighlightTextBrush;
        }
        else
        {
            var colors = mode == ThemeMode.Dark ? DarkColors : LightColors;
            foreach (var (key, value) in colors)
            {
                var brush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(value));
                brush.Freeze();
                resources[key] = brush;
            }
        }
        if (resources["Switch"] is Style switchStyle)
        {
            switchStyle.Setters.Add(new EventSetter(ToggleButton.CheckedEvent, new RoutedEventHandler(OnSwitchToggled)));
            switchStyle.Setters.Add(new EventSetter(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnSwitchToggled)));
        }
        foreach (var value in resources.Values)
            if (value is Style style) style.Seal();
        return resources;
    }

    private static void OnSwitchToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox toggle || !toggle.IsLoaded) return;
        if (toggle.Template?.FindName("thumbShift", toggle) is not TranslateTransform thumbShift) return;
        if (!ClientAreaAnimationReader())
        {
            if (thumbShift.HasAnimatedProperties)
                thumbShift.BeginAnimation(TranslateTransform.XProperty, null);
            return;
        }
        var isChecked = toggle.IsChecked == true;
        var from = thumbShift.HasAnimatedProperties ? thumbShift.X : isChecked ? 0d : 12d;
        var to = isChecked ? 12d : 0d;
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        thumbShift.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    public static void Apply(FrameworkElement root, DisplayPreferences display)
    {
        var resources = GetResources(ResolveMode(display));
        if (root.Resources.MergedDictionaries.Count != 1 || !ReferenceEquals(root.Resources.MergedDictionaries[0], resources))
        {
            var wrapper = new ResourceDictionary();
            wrapper.MergedDictionaries.Add(resources);
            root.Resources = wrapper;
        }
        root.SetValue(TextElement.FontFamilyProperty, DefaultFont);
        root.SetValue(TextElement.FontSizeProperty, 13d);
        root.SetResourceReference(TextElement.ForegroundProperty, "Foreground");
        root.UseLayoutRounding = true;
        root.SnapsToDevicePixels = true;
    }

    public static Brush Brush(FrameworkElement root, string key) => root.TryFindResource(key) as Brush ?? Brushes.Black;

    private const string Styles = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:local="clr-namespace:OpenUsage.Windows;assembly=OpenUsage">
          <local:SwitchThumbOffsetConverter x:Key="SwitchThumbOffset" />
          <Style TargetType="TextBlock">
            <Setter Property="TextOptions.TextFormattingMode" Value="Display" />
          </Style>
          <Style x:Key="FocusRing" TargetType="Control">
            <Setter Property="Template"><Setter.Value><ControlTemplate>
              <Rectangle Margin="-3" RadiusX="8" RadiusY="8" Stroke="{DynamicResource Accent}" StrokeThickness="2" />
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="QuietButton" TargetType="Button">
            <Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="Background" Value="Transparent" />
            <Setter Property="BorderBrush" Value="Transparent" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="11,7" />
            <Setter Property="MinHeight" Value="32" />
            <Setter Property="Cursor" Value="Hand" />
            <Setter Property="HorizontalContentAlignment" Value="Center" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusRing}" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
              <Border x:Name="chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                      BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}" RecognizesAccessKey="True" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="chrome" Property="Background" Value="{DynamicResource Surface}" /></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="chrome" Property="Background" Value="{DynamicResource Border}" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="PrimaryButton" TargetType="Button" BasedOn="{StaticResource QuietButton}">
            <Setter Property="Background" Value="{DynamicResource Accent}" />
            <Setter Property="Foreground" Value="{DynamicResource OnAccent}" />
            <Setter Property="FontWeight" Value="SemiBold" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
              <Border x:Name="chrome" Background="{TemplateBinding Background}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="chrome" Property="Opacity" Value="0.88" /></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="chrome" Property="Opacity" Value="0.72" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="IconButton" TargetType="Button" BasedOn="{StaticResource QuietButton}">
            <Setter Property="Width" Value="32" /><Setter Property="Height" Value="32" /><Setter Property="Padding" Value="6" />
          </Style>
          <Style x:Key="SegmentButton" TargetType="Button" BasedOn="{StaticResource QuietButton}">
            <Setter Property="Padding" Value="10,3" /><Setter Property="MinHeight" Value="24" />
            <Style.Triggers><Trigger Property="Tag" Value="selected">
              <Setter Property="Background" Value="{DynamicResource Raised}" /><Setter Property="FontWeight" Value="SemiBold" />
            </Trigger></Style.Triggers>
          </Style>
          <Style x:Key="HeaderButton" TargetType="Button" BasedOn="{StaticResource QuietButton}">
            <Setter Property="Padding" Value="0" />
            <Setter Property="BorderThickness" Value="0" />
            <Setter Property="MinHeight" Value="0" />
            <Setter Property="HorizontalContentAlignment" Value="Stretch" />
            <Setter Property="VerticalContentAlignment" Value="Stretch" />
          </Style>
          <Style x:Key="PillButton" TargetType="Button">
            <Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="Background" Value="{DynamicResource Surface}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Border}" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="0" />
            <Setter Property="MinHeight" Value="0" />
            <Setter Property="Cursor" Value="Hand" />
            <Setter Property="HorizontalContentAlignment" Value="Center" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusRing}" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
              <Border x:Name="chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                      BorderThickness="{TemplateBinding BorderThickness}"
                      CornerRadius="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}, TargetNullValue=16, FallbackValue=16}"
                      Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="chrome" Property="BorderBrush" Value="{DynamicResource Muted}" /></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="chrome" Property="Opacity" Value="0.86" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="Choice" TargetType="ComboBox">
            <Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="Background" Value="{DynamicResource Raised}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Border}" />
            <Setter Property="Padding" Value="9,2" /><Setter Property="MinHeight" Value="22" />
            <Setter Property="MinWidth" Value="76" /><Setter Property="FontSize" Value="12" />
            <Setter Property="HorizontalContentAlignment" Value="Left" />
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusRing}" />
            <Setter Property="ItemContainerStyle"><Setter.Value><Style TargetType="ComboBoxItem">
              <Setter Property="Foreground" Value="{DynamicResource Foreground}" />
              <Setter Property="Background" Value="{DynamicResource Raised}" />
              <Setter Property="Padding" Value="8,4" />
              <Style.Triggers>
                <Trigger Property="IsHighlighted" Value="True"><Setter Property="Background" Value="{DynamicResource AccentSoft}" /></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter Property="Background" Value="{DynamicResource AccentSoft}" /></Trigger>
              </Style.Triggers>
            </Style></Setter.Value></Setter>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
              <Grid>
                <ToggleButton x:Name="toggle" Focusable="False" ClickMode="Press"
                              IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                  <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                    <Border x:Name="choiceChrome" Background="{DynamicResource Raised}" BorderBrush="{DynamicResource Border}" BorderThickness="1" CornerRadius="6">
                      <StackPanel HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,7,0">
                        <Path Data="M0,3 L3,0 L6,3" Stroke="{DynamicResource Muted}" StrokeThickness="1.2" HorizontalAlignment="Center" Margin="0,0,0,2" />
                        <Path Data="M0,0 L3,3 L6,0" Stroke="{DynamicResource Muted}" StrokeThickness="1.2" HorizontalAlignment="Center" />
                      </StackPanel>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="choiceChrome" Property="BorderBrush" Value="{DynamicResource Muted}" /></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate></ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter Margin="9,2,22,2" VerticalAlignment="Center" HorizontalAlignment="Left" IsHitTestVisible="False"
                                  Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" />
                <Popup x:Name="PART_Popup" Placement="Bottom" IsOpen="{TemplateBinding IsDropDownOpen}" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
                  <Border Background="{DynamicResource Raised}" BorderBrush="{DynamicResource Border}" BorderThickness="1" CornerRadius="8" Padding="3" MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}">
                    <ScrollViewer MaxHeight="320" CanContentScroll="True"><ItemsPresenter /></ScrollViewer>
                  </Border>
                </Popup>
              </Grid>
              <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger></ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="Switch" TargetType="CheckBox">
            <Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="MinHeight" Value="16" /><Setter Property="Cursor" Value="Hand" />
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusRing}" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
              <Grid Background="Transparent">
                <Grid.ColumnDefinitions><ColumnDefinition Width="*" /><ColumnDefinition Width="Auto" /></Grid.ColumnDefinitions>
                <ContentPresenter x:Name="content" VerticalAlignment="Center" Margin="0,0,14,0" RecognizesAccessKey="True" />
                <Border x:Name="track" Grid.Column="1" Width="28" Height="16" CornerRadius="8" Background="{DynamicResource Track}" VerticalAlignment="Center">
                  <Ellipse x:Name="thumb" Width="12" Height="12" Fill="White" HorizontalAlignment="Left" Margin="2,0,0,0">
                    <Ellipse.RenderTransform>
                      <TranslateTransform x:Name="thumbShift" X="{Binding IsChecked, RelativeSource={RelativeSource TemplatedParent}, Converter={StaticResource SwitchThumbOffset}}" />
                    </Ellipse.RenderTransform>
                  </Ellipse>
                </Border>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="HasContent" Value="False"><Setter TargetName="content" Property="Visibility" Value="Collapsed" /></Trigger>
                <Trigger Property="IsChecked" Value="True">
                  <Setter TargetName="track" Property="Background" Value="{DynamicResource Accent}" />
                </Trigger>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="track" Property="Opacity" Value="0.86" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="ScrollViewer"><Setter Property="VerticalScrollBarVisibility" Value="Auto" /><Setter Property="HorizontalScrollBarVisibility" Value="Disabled" /></Style>
          <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="8" /><Setter Property="Background" Value="Transparent" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
              <Grid Background="Transparent">
                <Track x:Name="PART_Track" IsDirectionReversed="True" Orientation="{TemplateBinding Orientation}"
                       Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" ViewportSize="{TemplateBinding ViewportSize}"
                       Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
                  <Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Opacity="0" Focusable="False" /></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb MinHeight="24" Margin="2,0" Background="{DynamicResource Muted}">
                    <Thumb.Template><ControlTemplate TargetType="Thumb">
                      <Border x:Name="thumbBar" Background="{TemplateBinding Background}" CornerRadius="3" Opacity="0.36" />
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="thumbBar" Property="Opacity" Value="0.72" /></Trigger>
                        <Trigger Property="IsDragging" Value="True"><Setter TargetName="thumbBar" Property="Opacity" Value="0.85" /></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate></Thumb.Template>
                  </Thumb></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Opacity="0" Focusable="False" /></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="TextBox">
            <Setter Property="Background" Value="{DynamicResource Raised}" /><Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="CaretBrush" Value="{DynamicResource Accent}" /><Setter Property="SelectionBrush" Value="{DynamicResource AccentSoft}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Border}" /><Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="10,9" /><Setter Property="FontSize" Value="13" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
              <Border x:Name="field" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                <ScrollViewer x:Name="PART_ContentHost" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="field" Property="BorderBrush" Value="{DynamicResource Accent}" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="PasswordBox">
            <Setter Property="Background" Value="{DynamicResource Raised}" /><Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="CaretBrush" Value="{DynamicResource Accent}" /><Setter Property="SelectionBrush" Value="{DynamicResource AccentSoft}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Border}" /><Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="10,9" /><Setter Property="FontSize" Value="13" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="PasswordBox">
              <Border x:Name="field" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                <ScrollViewer x:Name="PART_ContentHost" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="field" Property="BorderBrush" Value="{DynamicResource Accent}" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="RadioButton">
            <Setter Property="Foreground" Value="{DynamicResource Foreground}" />
            <Setter Property="Background" Value="{DynamicResource Raised}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Border}" />
            <Setter Property="Cursor" Value="Hand" />
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusRing}" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RadioButton">
              <StackPanel Orientation="Horizontal" Background="Transparent" VerticalAlignment="Center">
                <Grid Width="16" Height="16" Margin="0,0,8,0" VerticalAlignment="Center">
                  <Ellipse x:Name="ring" Fill="{TemplateBinding Background}" Stroke="{TemplateBinding BorderBrush}" StrokeThickness="1.5" />
                  <Ellipse x:Name="dot" Width="8" Height="8" Fill="{DynamicResource Accent}" Visibility="Collapsed" />
                </Grid>
                <ContentPresenter VerticalAlignment="Center" RecognizesAccessKey="True" />
              </StackPanel>
              <ControlTemplate.Triggers>
                <Trigger Property="IsChecked" Value="True">
                  <Setter TargetName="ring" Property="Stroke" Value="{DynamicResource Accent}" />
                  <Setter TargetName="dot" Property="Visibility" Value="Visible" />
                </Trigger>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="ring" Property="Stroke" Value="{DynamicResource Accent}" />
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                  <Setter Property="Opacity" Value="0.45" />
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
        </ResourceDictionary>
        """;
}

public sealed class SwitchThumbOffsetConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? 12d : 0d;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
