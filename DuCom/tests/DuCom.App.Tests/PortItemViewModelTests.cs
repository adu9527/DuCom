using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class PortItemViewModelTests
{
    [Fact]
    public void RememberedPortRendersAsConnectingWhileQueuedForRestore()
    {
        PortItemViewModel item = new("COM7", _ => Task.CompletedTask, _ => { });

        item.Update(session: null, restoring: true);
        Assert.True(item.IsConnecting);

        item.Update(session: null);
        Assert.False(item.IsConnecting);
    }
}
