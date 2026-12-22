using Microsoft.UI.Xaml.Automation.Peers;

namespace SimpleVideoEditor.Views;

/// <summary>For a part of the window that has the keyboard while none of its buttons has it: Narrator says its name then.</summary>
public sealed partial class AreaPeer(FrameworkElement area) : FrameworkElementAutomationPeer(area)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
}
