// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.
using Microsoft.UI.Xaml.Controls;
using Snap.Hutao.Remastered.Service.Navigation.Message;
using Snap.Hutao.Remastered.UI.Content;

namespace Snap.Hutao.Remastered.UI.Xaml.Behavior;

public sealed class ServiceRecipientTitleBarBehavior : global::Microsoft.Xaml.Interactivity.LoadedDependentBehavior<TitleBar>
{
    protected override void OnAssociatedObjectLoaded()
    {
        AssociatedObject.BackRequested += OnBackRequested;
        AssociatedObject.PaneToggleRequested += OnPaneToggleRequested;
    }

    protected override void OnAssociatedObjectUnloaded()
    {
        AssociatedObject.BackRequested -= OnBackRequested;
        AssociatedObject.PaneToggleRequested -= OnPaneToggleRequested;
        base.OnAssociatedObjectUnloaded();
    }

    private static void OnBackRequested(TitleBar sender, object args)
    {
        sender.XamlRoot.XamlContext()?.ServiceProvider.GetRequiredService<IMessenger>().Send(new NavigationGoBackMessage());
    }

    private static void OnPaneToggleRequested(TitleBar sender, object args)
    {
        sender.XamlRoot.XamlContext()?.ServiceProvider.GetRequiredService<IMessenger>().Send(new NavigationPaneToggleMessage());
    }
}