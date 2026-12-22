// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Mobile.Controls;

/// <summary>
/// A drawn row, for a screen reader: its sentence (made only when it is read), and the two parts that can be pressed.
/// </summary>
internal sealed class PhoneMessageRowPeer(PhoneMessageRow owner) : ListItemAutomationPeer(owner)
{
    private readonly PhoneMessageRow _row = owner;

    protected override string? GetNameCore() => _row.Item?.AccessibleName;

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
        [new Part(_row, PhoneMessageRow.RowPart.Avatar, "list.row.select"), new Part(_row, PhoneMessageRow.RowPart.Star, "action.toggleStar")];

    private sealed class Part(PhoneMessageRow row, PhoneMessageRow.RowPart part, string nameKey) : UnrealizedElementAutomationPeer, IInvokeProvider
    {
        private AutomationPeer? _parent;

        public void Invoke() => row.Invoke(part);

        protected override string? GetNameCore() => row.Item?.Localizer[nameKey];

        protected override Rect GetBoundingRectangleCore()
        {
            var area = row.AreaOf(part);
            var bounds = _parent?.GetBoundingRectangle() ?? default;
            return new Rect(bounds.X + area.X, bounds.Y + area.Y, area.Width, area.Height);
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

        protected override string GetClassNameCore() => "Button";

        protected override string? GetAcceleratorKeyCore() => null;

        protected override string? GetAccessKeyCore() => null;

        protected override string? GetAutomationIdCore() => part.ToString();

        protected override AutomationPeer? GetLabeledByCore() => null;

        protected override AutomationPeer? GetParentCore() => _parent;

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;

        protected override bool TrySetParent(AutomationPeer? parent)
        {
            _parent = parent;
            return true;
        }
    }
}
