using DuCom.Core.Sessions;
using DuCom.Core.Sending;
using Xunit;

namespace DuCom.App.Tests;

public sealed class EarVersionQueryTests
{
    [Theory]
    [InlineData("55AA1106900200010011B7", "left")]
    [InlineData("0055AA2206900200010022D2", "right")]
    public void ParsesVersionAndSide(string hex, string side) =>
        Assert.Equal(new EarVersionReply(1, 0, side), EarVersionQuery.Parse(Convert.FromHexString(hex)));

    [Theory]
    [InlineData("55AA2206900200010022D3")]
    [InlineData("55AA2206900200010022")]
    [InlineData("55AA000390010002")]
    [InlineData("55AA1106900200010022D2")]
    public void DoesNotAcceptUnverifiedFrames(string hex) => Assert.Null(EarVersionQuery.Parse(Convert.FromHexString(hex)));

    [Fact]
    public void QueryHasNoActionOrNewline() => Assert.Equal(Convert.FromHexString("55AA000390010002"),
        SendPayloadEncoder.EncodeHex(EarVersionQuery.RequestHex, NewlinePolicy.None));
}
