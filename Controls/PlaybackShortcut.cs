using System.Runtime.CompilerServices;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Godbert.Controls;

// Limit space to the players attached to this window. Hidden tabs and cached pages cannot consume it.
static class PlaybackShortcut
{
    static readonly ConditionalWeakTable<Window, WindowPlayers> windows = new();

    public static void Select(Button toggle)
    {
        if (TopLevel.GetTopLevel(toggle) is Window window && windows.TryGetValue(window, out var players))
            players.Select(toggle);
    }

    public static void Register(Button toggle)
    {
        WindowPlayers? players = null;
        toggle.AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(toggle) is Window window)
            {
                players = windows.GetValue(window, owner => new WindowPlayers(owner));
                players.Add(toggle);
            }
        };
        toggle.DetachedFromVisualTree += (_, _) =>
        {
            players?.Remove(toggle);
            players = null;
        };
        toggle.Click += (_, _) => players?.Select(toggle);
    }

    sealed class WindowPlayers
    {
        readonly List<Button> buttons = [];
        Button? current;
        bool pressed;

        public WindowPlayers(Window window)
        {
            window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            window.AddHandler(
                InputElement.KeyUpEvent,
                (_, args) =>
                {
                    if (args.Key == Key.Space && pressed)
                    {
                        pressed = false;
                        args.Handled = true;
                    }
                },
                RoutingStrategies.Tunnel,
                true
            );
            window.Deactivated += (_, _) => pressed = false;
        }

        public void Add(Button button) => buttons.Add(button);

        public void Remove(Button button)
        {
            buttons.Remove(button);
            if (current == button)
                current = null;
        }

        public void Select(Button button) => current = button;

        static bool Available(Button button) => button.IsEffectivelyVisible && button.IsEffectivelyEnabled;

        void OnKeyDown(object? sender, KeyEventArgs args)
        {
            if (args.Key != Key.Space || args.KeyModifiers != KeyModifiers.None)
                return;
            if (pressed)
            {
                args.Handled = true;
                return;
            }
            if (buttons.Count == 0 || args.Source is not Visual source)
                return;
            if (
                source
                    .GetSelfAndVisualAncestors()
                    .Any(control =>
                        control
                            is TextBox { IsReadOnly: false }
                                or ComboBox { IsDropDownOpen: true }
                                or MenuItem
                        || control is Control input && input.Classes.Contains("flight-input")
                    )
            )
                return;
            var target =
                current != null && Available(current) ? current
                : source is Button focused && buttons.Contains(focused) && Available(focused) ? focused
                : buttons.FirstOrDefault(Available);
            if (target == null)
                return;
            pressed = true;
            args.Handled = true;
            target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }
}
