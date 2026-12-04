// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>
/// View glue only. Closing the window asks the editor to close (which saves the draft); the window
/// actually closes when the editor reports it is closed.
/// </summary>
public sealed partial class ComposeWindow : Window
{
    private bool _editorClosed;

    public ComposeWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ComposeWindowViewModel host)
            {
                // The native web view paints over in-window dialogs: hide it while one is shown.
                host.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(ComposeWindowViewModel.HasOverlay) or nameof(ComposeWindowViewModel.HasDialog))
                    {
                        // The message's editor hides under any dialog (Send later, Templates); an editor inside the
                        // dialog (a template being written) hides only under a confirmation shown above it.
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

    /// <summary>Closes the window once the editor is closed (sent, queued, saved or discarded).</summary>
    internal void CloseFromEditor()
    {
        _editorClosed = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!_editorClosed && DataContext is ComposeWindowViewModel host)
        {
            e.Cancel = true;
            if (host.Compose.CloseCommand.CanExecute(null) && !host.Compose.CloseCommand.IsRunning)
            {
                UiTasks.Observe(host.Compose.CloseCommand.ExecuteAsync(null));
            }
        }

        base.OnClosing(e);
    }
}
