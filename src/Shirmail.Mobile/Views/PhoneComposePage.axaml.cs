// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Mobile.Views;

/// <summary>View glue only, as in the compose window: the native editor hides under the dialogs shown over it.</summary>
public sealed partial class PhoneComposePage : UserControl
{
    public PhoneComposePage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ComposeWindowViewModel host)
            {
                host.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(ComposeWindowViewModel.HasOverlay) or nameof(ComposeWindowViewModel.HasDialog))
                    {
                        Editor.FormattedEditor.IsSuspended = host.HasOverlay || host.HasDialog;
                        foreach (var inner in ComposeDialog.GetVisualDescendants().OfType<HtmlEditorView>())
                        {
                            inner.IsSuspended = host.HasOverlay;
                        }
                    }
                };
            }
        };
    }

    /// <summary>The system's Back: closes a dialog first, then the editor (which saves the draft).</summary>
    public bool GoBack()
    {
        if (DataContext is not ComposeWindowViewModel host)
        {
            return false;
        }

        if (host.Overlay is { } question)
        {
            question.Complete(false);
            return true;
        }

        if (host.Dialog is IOverlayPage page)
        {
            page.RequestClose();
            return true;
        }

        if (host.Compose.CloseCommand.CanExecute(null) && !host.Compose.CloseCommand.IsRunning)
        {
            UiTasks.Observe(host.Compose.CloseCommand.ExecuteAsync(null));
        }

        return true;
    }
}
