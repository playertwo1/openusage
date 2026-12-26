using A = System.Windows.Automation.AutomationProperties;
using C = System.Windows.Controls;
using W = System.Windows;

namespace OpenUsage.Windows;

internal static class DialogSurface
{
    public static void Host(Form form, W.FrameworkElement content, DisplayPreferences display)
    {
        var surface = new C.Border { Child = content };
        PresentationTheme.Apply(surface, display);
        surface.SetResourceReference(C.Border.BackgroundProperty, "Background");
        var scale = display.TextSize / 100d;
        surface.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        surface.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && !e.Handled)
            {
                e.Handled = true;
                form.Close();
            }
        };
        form.ClientSize = new Size((int)(form.ClientSize.Width * scale), (int)(form.ClientSize.Height * scale));
        form.Controls.Add(new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill, Child = surface });
        form.KeyPreview = true;
        form.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; form.Close(); } };
    }

    public static C.TextBlock Text(string text, double size = 13, bool muted = false)
    {
        var label = new C.TextBlock { Text = text, FontSize = size, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 0, 0, 8) };
        label.SetResourceReference(C.TextBlock.ForegroundProperty, muted ? "Muted" : "Foreground"); return label;
    }

    public static C.Button Button(string text, Action action, bool primary = false, bool isDefault = false, bool isCancel = false)
    {
        var button = new C.Button { Content = text, IsDefault = isDefault, IsCancel = isCancel, Margin = new W.Thickness(0, 0, 6, 0) };
        button.SetResourceReference(W.FrameworkElement.StyleProperty, primary ? "PrimaryButton" : "QuietButton");
        A.SetName(button, text);
        button.Click += (_, _) => action(); return button;
    }

    public static void Announce(W.UIElement element, System.Windows.Automation.AutomationLiveSetting liveSetting = System.Windows.Automation.AutomationLiveSetting.Polite)
    {
        A.SetLiveSetting(element, liveSetting);
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(element)
            ?? System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    public static SecretFieldControl SecretField(string name, string showLabel, string hideLabel, int maxLength = 32768)
        => new(name, showLabel, hideLabel, maxLength);

    internal sealed class SecretFieldControl
    {
        private readonly string name;
        private readonly string showLabel;
        private readonly string hideLabel;
        private readonly int maxLength;
        private readonly C.Grid grid = new();
        private readonly C.PasswordBox passwordBox;
        private readonly C.Button toggleButton;
        private C.TextBox? revealBox;
        private bool revealed;
        private bool syncing;

        public SecretFieldControl(string name, string showLabel, string hideLabel, int maxLength)
        {
            this.name = name;
            this.showLabel = showLabel;
            this.hideLabel = hideLabel;
            this.maxLength = maxLength;

            grid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = new W.GridLength(1, W.GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = W.GridLength.Auto });

            passwordBox = new C.PasswordBox
            {
                MaxLength = maxLength,
                BorderThickness = new W.Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Padding = new W.Thickness(10, 9, 4, 9),
                VerticalContentAlignment = W.VerticalAlignment.Center
            };
            A.SetName(passwordBox, name);
            passwordBox.PasswordChanged += (_, _) =>
            {
                if (syncing || revealBox is null) return;
                syncing = true;
                try { revealBox.Text = passwordBox.Password; }
                finally { syncing = false; }
            };
            grid.Children.Add(passwordBox);

            toggleButton = new C.Button
            {
                Content = PresentationTheme.Icon("eye", 16),
                Margin = new W.Thickness(2, 0, 4, 0),
                VerticalAlignment = W.VerticalAlignment.Center
            };
            toggleButton.SetResourceReference(W.FrameworkElement.StyleProperty, "IconButton");
            A.SetName(toggleButton, showLabel);
            toggleButton.Click += (_, _) => Toggle();
            C.Grid.SetColumn(toggleButton, 1);
            grid.Children.Add(toggleButton);

            Root = new C.Border
            {
                CornerRadius = new W.CornerRadius(8),
                BorderThickness = new W.Thickness(1),
                Child = grid
            };
            Root.SetResourceReference(C.Border.BackgroundProperty, "Raised");
            Root.SetResourceReference(C.Border.BorderBrushProperty, "Border");
            Root.IsKeyboardFocusWithinChanged += (_, _) =>
                Root.SetResourceReference(C.Border.BorderBrushProperty, Root.IsKeyboardFocusWithin ? "Accent" : "Border");
        }

        public C.Border Root { get; }
        public C.PasswordBox PasswordBox => passwordBox;
        public C.Button ToggleButton => toggleButton;
        public bool IsRevealed => revealed;

        public string Value
        {
            get => revealed && revealBox is not null ? revealBox.Text : passwordBox.Password;
            set
            {
                syncing = true;
                try
                {
                    passwordBox.Password = value;
                    if (revealBox is not null) revealBox.Text = value;
                }
                finally { syncing = false; }
            }
        }

        public bool IsEnabled
        {
            get => Root.IsEnabled;
            set
            {
                Root.IsEnabled = value;
                passwordBox.IsEnabled = value;
                toggleButton.IsEnabled = value;
                if (revealBox is not null) revealBox.IsEnabled = value;
            }
        }

        public void Toggle()
        {
            if (!IsEnabled) return;
            if (!revealed)
            {
                revealed = true;
                revealBox ??= CreateRevealBox();
                syncing = true;
                try { revealBox.Text = passwordBox.Password; }
                finally { syncing = false; }
                revealBox.IsEnabled = IsEnabled;
                passwordBox.Visibility = W.Visibility.Collapsed;
                if (!grid.Children.Contains(revealBox)) grid.Children.Insert(0, revealBox);
                toggleButton.Content = PresentationTheme.Icon("eye-off", 16);
                A.SetName(toggleButton, hideLabel);
                revealBox.Focus();
                revealBox.CaretIndex = revealBox.Text.Length;
            }
            else
            {
                revealed = false;
                if (revealBox is not null)
                {
                    syncing = true;
                    try { passwordBox.Password = revealBox.Text; }
                    finally { syncing = false; }
                    grid.Children.Remove(revealBox);
                }
                passwordBox.Visibility = W.Visibility.Visible;
                toggleButton.Content = PresentationTheme.Icon("eye", 16);
                A.SetName(toggleButton, showLabel);
                passwordBox.Focus();
            }
        }

        private C.TextBox CreateRevealBox()
        {
            var box = new C.TextBox
            {
                MaxLength = maxLength,
                BorderThickness = new W.Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Padding = new W.Thickness(10, 9, 4, 9),
                VerticalContentAlignment = W.VerticalAlignment.Center
            };
            A.SetName(box, name);
            box.TextChanged += (_, _) =>
            {
                if (syncing) return;
                syncing = true;
                try { passwordBox.Password = box.Text; }
                finally { syncing = false; }
            };
            return box;
        }
    }
}
