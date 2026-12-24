using Avalonia;
using Avalonia.Controls;

namespace MdModManager.Views.Controls;

/// <summary>Return to the first row on page or filter changes, not on row edits or navigation back from details.</summary>
public sealed class ListPosition : AvaloniaObject
{
    public static readonly AttachedProperty<object?> ResetOnProperty =
        AvaloniaProperty.RegisterAttached<ListPosition, ScrollViewer, object?>("ResetOn");

    static ListPosition() =>
        ResetOnProperty.Changed.AddClassHandler<ScrollViewer>((scroll, _) => scroll.ScrollToHome());

    public static object? GetResetOn(ScrollViewer scroll) => scroll.GetValue(ResetOnProperty);
    public static void SetResetOn(ScrollViewer scroll, object? value) => scroll.SetValue(ResetOnProperty, value);
}
