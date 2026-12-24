// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Snap.Hutao.Remastered.UI.Xaml.Behavior;

public sealed class PreventPerformActionsBehavior : global::Microsoft.Xaml.Interactivity.Behavior<UIElement>
{
    protected override void OnAttached()
    {
        AssociatedObject.PointerPressed += OnPointerEvent;
        AssociatedObject.PointerReleased += OnPointerEvent;
        AssociatedObject.RightTapped += OnRightTapped;
        base.OnAttached();
    }

    protected override void OnDetaching()
    {
        AssociatedObject.PointerPressed -= OnPointerEvent;
        AssociatedObject.PointerReleased -= OnPointerEvent;
        AssociatedObject.RightTapped -= OnRightTapped;
        base.OnDetaching();
    }

    private static void OnPointerEvent(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private static void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
    }
}