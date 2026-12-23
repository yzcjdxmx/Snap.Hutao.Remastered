// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml.Controls;

namespace Snap.Hutao.Remastered.UI.Xaml.Behavior;

public sealed class SelectedItemInViewBehavior : global::Microsoft.Xaml.Interactivity.LoadedDependentBehavior<ListViewBase>
{
    protected override void OnAssociatedObjectLoaded()
    {
        if (AssociatedObject.SelectedItem is { } item)
        {
            AssociatedObject.SmoothScrollIntoViewWithItemAsync(item, ScrollItemPlacement.Center).SafeForget();
        }
    }
}