using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace MdModManager.Views;

internal sealed class DialogScrim : IDisposable
{
    // One shade per owner, even if two prompts overlap during a transition.
    private static readonly Dictionary<Window, DialogScrim> Active = new();
    private readonly Window _owner;
    private readonly Border _shade;
    private readonly AdornerLayer? _layer;
    private int _depth;

    public static void Register()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
        {
            if (!dialog.IsDialog) return;
            // Avalonia raises WindowOpenedEvent before assigning the dialog owner.
            DialogScrim? shade = null;
            dialog.Opened += OnOpened;
            dialog.Closed += OnClosed;
            void OnOpened(object? sender, EventArgs args)
            {
                dialog.Opened -= OnOpened;
                shade = Dim(dialog.Owner as Window);
            }
            void OnClosed(object? sender, EventArgs args)
            {
                dialog.Opened -= OnOpened;
                dialog.Closed -= OnClosed;
                shade?.Dispose();
            }
        });
    }

    public static DialogScrim? Dim(Window? owner)
    {
        if (owner?.Content is not Control content) return null;
        if (!Active.TryGetValue(owner, out var shade))
        {
            shade = new DialogScrim(owner, content);
            Active.Add(owner, shade);
        }
        shade._depth++;
        return shade;
    }

    private DialogScrim(Window owner, Control content)
    {
        _owner = owner;
        if (owner is MainWindow main)
        {
            _shade = main.ModalShade;
            _shade.IsVisible = true;
            return;
        }
        _layer = AdornerLayer.GetAdornerLayer(content);
        _shade = new Border
        {
            IsHitTestVisible = false,
            Background = (IBrush)Application.Current!.Resources["DialogScrimBrush"]!,
            CornerRadius = content is Border border ? border.CornerRadius : default
        };
        AdornerLayer.SetAdornedElement(_shade, content);
        _layer?.Children.Add(_shade);
    }

    public void Dispose()
    {
        if (--_depth != 0) return;
        Active.Remove(_owner);
        _shade.IsVisible = false;
        _layer?.Children.Remove(_shade);
    }
}
