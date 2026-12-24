using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace DiskHashWatch;

// Only for symbols whose meaning is already present in adjacent text.
internal sealed class DecorativeGlyph : TextBlock
{
    protected override AutomationPeer? OnCreateAutomationPeer() => null;
}
