// Copyright (c) 2026 DGP Studio. All rights reserved.
// Licensed under the MIT license.
// Adapted from Snap.Nicole.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Snap.Hutao.Remastered.Core.AI;

namespace Snap.Hutao.Remastered.UI.Xaml.Behavior.AI;

[DependencyProperty<string>("Password", PropertyChangedCallbackName = nameof(OnPasswordChanged))]
internal sealed partial class PasswordBoxBindingBehavior : global::Microsoft.Xaml.Interactivity.LoadedDependentBehavior<PasswordBox>
{
    private bool isUpdatingPasswordBox;
    private bool isUpdatingPassword;

    protected override void OnAssociatedObjectLoaded()
    {
        AssociatedObject.PasswordChanged += OnPasswordBoxPasswordChanged;
        UpdatePasswordBox();
    }

    protected override void OnAssociatedObjectUnloaded()
    {
        AssociatedObject.PasswordChanged -= OnPasswordBoxPasswordChanged;
        base.OnAssociatedObjectUnloaded();
    }

    private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBoxBindingBehavior behavior)
        {
            return;
        }

        behavior.UpdatePasswordBox();
    }

    private void OnPasswordBoxPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (isUpdatingPasswordBox)
        {
            return;
        }

        using (BooleanTrueScope.Create(ref isUpdatingPassword))
        {
            Password = AssociatedObject.Password;
        }
    }

    private void UpdatePasswordBox()
    {
        if (AssociatedObject is null)
        {
            return;
        }

        if (isUpdatingPassword)
        {
            return;
        }

        using (BooleanTrueScope.Create(ref isUpdatingPasswordBox))
        {
            string newPassword = Password ?? string.Empty;
            if (!string.Equals(AssociatedObject.Password, newPassword))
            {
                AssociatedObject.Password = newPassword;
            }
        }
    }
}
