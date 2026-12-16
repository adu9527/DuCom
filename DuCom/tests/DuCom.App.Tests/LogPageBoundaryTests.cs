using System.Text.Json;
using DuCom.Automation;
using DuCom.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace DuCom.App.Tests;

public sealed class LogPageBoundaryTests(ITestOutputHelper output)
{
    [Fact]
    public async Task LimitBoundariesAcceptOneAndOneHundred()
    {
        var source = new LogPageTestSource();
        string[] body = [.. Enumerable.Range(0, 100).Select(index => $"s{index:D3}")];
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, body));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply one = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.True(one.Success);
        Assert.Equal(["s099"], LogPageTestSupport.Lines(one));
        Assert.True(LogPageTestSupport.Data(one).GetProperty("truncated").GetBoolean());

        Reply hundred = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "100");
        Assert.True(hundred.Success);
        Assert.Equal(body, LogPageTestSupport.Lines(hundred));
        Assert.Equal(100, LogPageTestSupport.Data(hundred).GetProperty("count").GetInt32());
        Assert.False(LogPageTestSupport.Data(hundred).GetProperty("truncated").GetBoolean());
        LogPageTestSupport.AssertWithinBudget(hundred);

        string[] overLimit = [.. body, "s100"];
        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, overLimit));
        Reply stillHundred = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "100");
        Assert.True(stillHundred.Success);
        Assert.Equal(overLimit[^100..], LogPageTestSupport.Lines(stillHundred));
        Assert.Equal(100, LogPageTestSupport.Data(stillHundred).GetProperty("count").GetInt32());
        Assert.True(LogPageTestSupport.Data(stillHundred).GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task SnapshotSegmentCountBoundaryIsTwoHundredFiftySix()
    {
        var source = new LogPageTestSource();
        string[] accepted = [.. Enumerable.Range(0, 256).Select(index => $"s{index}")];
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, accepted));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply ok = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.True(ok.Success);
        Assert.Equal(["s255"], LogPageTestSupport.Lines(ok));

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, [.. accepted, "s256"]));
        Reply tooLarge = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        LogPageTestSupport.AssertError(tooLarge, "SNAPSHOT_TOO_LARGE");
        Assert.Equal(2, source.SnapshotReads);
    }

    [Fact]
    public async Task SegmentCharacterBoundaryIsSixteenThousandThreeHundredEightyFour()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, new string('a', 16_384)));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply ok = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.True(ok.Success);
        Assert.Equal(16_384, LogPageTestSupport.Lines(ok)[0].Length);
        LogPageTestSupport.AssertWithinBudget(ok);

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, new string('a', 16_385)));
        Reply tooLarge = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        LogPageTestSupport.AssertError(tooLarge, "SNAPSHOT_TOO_LARGE");
    }

    [Fact]
    public async Task TotalSnapshotCharacterBoundaryIsTwoHundredFiftySixThousandOneHundredFortyFour()
    {
        var source = new LogPageTestSource();
        string[] accepted =
        [
            .. Enumerable.Range(0, 256).Select(_ => new string('a', 1_024)),
        ];
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, accepted));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply ok = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.True(ok.Success);
        Assert.Equal(1_024, LogPageTestSupport.Lines(ok)[0].Length);

        string[] rejected =
        [
            new string('a', 1_025),
            .. Enumerable.Range(0, 255).Select(_ => new string('a', 1_024)),
        ];
        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, rejected));
        Reply tooLarge = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        LogPageTestSupport.AssertError(tooLarge, "SNAPSHOT_TOO_LARGE");
    }

    [Fact]
    public async Task FirstRequiredTailSegmentTooLargeReturnsLineTooLargeWithoutSkipping()
    {
        var source = new LogPageTestSource();
        string huge = new('\u0001', 6_000);
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "small", huge));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "10");

        LogPageTestSupport.AssertError(reply, "LINE_TOO_LARGE");
        Assert.Equal(1, source.SnapshotReads);
    }

    [Fact]
    public async Task FirstRequiredNextSegmentTooLargeReturnsLineTooLargeWithoutSkipping()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        Reply seed = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(seed)!;

        string huge = new('\u0001', 6_000);
        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed", huge, "small"));
        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "10");

        LogPageTestSupport.AssertError(reply, "LINE_TOO_LARGE");
    }

    [Fact]
    public async Task SnapshotTooLargeTakesPrecedenceOverLineTooLarge()
    {
        var source = new LogPageTestSource();
        string huge = new('\u0001', 6_000);
        string[] segments = [.. Enumerable.Range(0, 256).Select(index => $"s{index}"), huge];
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, segments));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");

        LogPageTestSupport.AssertError(reply, "SNAPSHOT_TOO_LARGE");
        Assert.Equal(1, source.SnapshotReads);
    }

    [Fact]
    public async Task SnapshotSizeLimitIsCheckedBeforeGenerationMismatch()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        Reply seed = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(seed)!;

        source.Update("handle", LogPageTestSupport.PublicSnapshot(
            2, 1, [.. Enumerable.Range(0, 257).Select(index => $"s{index}")]));
        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");

        LogPageTestSupport.AssertError(reply, "SNAPSHOT_TOO_LARGE");
    }

    [Fact]
    public async Task ExactThirtyTwoKilobytePageIsAcceptedAndOneMoreByteIsRejected()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        Reply seed = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string seedCursor = LogPageTestSupport.NextCursor(seed)!;
        int cursorLength = seedCursor.Length;

        Request probe = Request.Create("log.next", "handle", seedCursor, "1");
        int envelope = JsonSerializer.SerializeToUtf8Bytes(
            Reply.Ok(probe, new
            {
                lines = Array.Empty<string>(),
                count = 1,
                truncated = true,
                nextCursor = new string('x', cursorLength),
            }),
            JsonSerializerOptions.Web).Length;
        int targetSegmentBytes = 32_768 - envelope;
        int controlCount = (targetSegmentBytes - 2) / 6;
        int asciiCount = (targetSegmentBytes - 2) % 6;
        string boundary = new string('\u0001', controlCount) + new string('a', asciiCount);

        Assert.InRange(boundary.Length, 1, 16_384);
        Assert.Equal(targetSegmentBytes,
            JsonSerializer.SerializeToUtf8Bytes(boundary, JsonSerializerOptions.Web).Length);

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed", boundary, "trailing"));
        Reply page = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", seedCursor, "1");

        Assert.True(page.Success);
        Assert.Equal([boundary], LogPageTestSupport.Lines(page));
        Assert.True(LogPageTestSupport.Data(page).GetProperty("truncated").GetBoolean());
        int actual = JsonSerializer.SerializeToUtf8Bytes(page, JsonSerializerOptions.Web).Length;
        output.WriteLine(
            $"exact boundary: envelope={envelope}; segment={targetSegmentBytes}; actual={actual}; limit=32768");
        Assert.Equal(32_768, actual);

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed", boundary));
        LogPageTestSupport.AssertError(await LogPageTestSupport.SendAsync(registry, "log.next", "handle", seedCursor, "1"), "LINE_TOO_LARGE");
        string over = boundary + "a";
        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed", over, "trailing"));
        Reply rejected = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", seedCursor, "1");
        LogPageTestSupport.AssertError(rejected, "LINE_TOO_LARGE");
    }

    [Fact]
    public async Task ExactThirtyTwoKilobyteTwoLinePageAccountsForCommaAndCount()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        Reply seed = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string seedCursor = LogPageTestSupport.NextCursor(seed)!;

        Request probe = Request.Create("log.next", "handle", seedCursor, "2");
        int envelope = JsonSerializer.SerializeToUtf8Bytes(
            Reply.Ok(probe, new
            {
                lines = Array.Empty<string>(),
                count = 2,
                truncated = true,
                nextCursor = new string('x', seedCursor.Length),
            }),
            JsonSerializerOptions.Web).Length;
        int secondLiteral = JsonSerializer.SerializeToUtf8Bytes("z", JsonSerializerOptions.Web).Length;
        int targetFirstLiteral = 32_768 - envelope - 1 - secondLiteral;
        int controlCount = (targetFirstLiteral - 2) / 6;
        int asciiCount = (targetFirstLiteral - 2) % 6;
        string first = new string('\u0001', controlCount) + new string('a', asciiCount);

        Assert.InRange(first.Length, 1, 16_384);
        Assert.Equal(targetFirstLiteral,
            JsonSerializer.SerializeToUtf8Bytes(first, JsonSerializerOptions.Web).Length);

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed", first, "z", "trailing"));
        Reply page = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", seedCursor, "2");

        Assert.True(page.Success);
        Assert.Equal([first, "z"], LogPageTestSupport.Lines(page));
        Assert.True(LogPageTestSupport.Data(page).GetProperty("truncated").GetBoolean());
        int actual = JsonSerializer.SerializeToUtf8Bytes(page, JsonSerializerOptions.Web).Length;
        output.WriteLine(
            $"exact two-line boundary: envelope={envelope}; first={targetFirstLiteral}; actual={actual}; limit=32768");
        Assert.Equal(32_768, actual);
    }

    [Fact]
    public async Task WorstCaseMixedUnicodePageStaysWithinBudgetAndTruncates()
    {
        var source = new LogPageTestSource();
        string[] body =
        [
            .. Enumerable.Range(0, 100)
                .Select(index => $"中文-{index:D3}-" + new string('\u0001', 400)),
        ];
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, body));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "100");

        Assert.True(tail.Success);
        string[] lines = LogPageTestSupport.Lines(tail);
        Assert.InRange(lines.Length, 1, 99);
        Assert.True(LogPageTestSupport.Data(tail).GetProperty("truncated").GetBoolean());
        Assert.Equal(body[^1], lines[^1]);
        Assert.Equal(body[^lines.Length..], lines);
        int bytes = JsonSerializer.SerializeToUtf8Bytes(tail, JsonSerializerOptions.Web).Length;
        output.WriteLine($"mixed unicode page: lines={lines.Length}; utf8={bytes}; limit=32768");
        Assert.InRange(bytes, 1, 32_768);
    }

    [Fact]
    public async Task SurrogatePairIsNeverSplitAndOverBudgetPairFailsWholePage()
    {
        var source = new LogPageTestSource();
        string emoji = string.Concat(Enumerable.Repeat("😀", 2_000));
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, emoji));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply ok = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.True(ok.Success);
        Assert.Equal([emoji], LogPageTestSupport.Lines(ok));
        LogPageTestSupport.AssertWithinBudget(ok);

        source.Update("handle", LogPageTestSupport.PublicSnapshot(
            1, 1, string.Concat(Enumerable.Repeat("😀", 3_000))));
        Reply tooLarge = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        LogPageTestSupport.AssertError(tooLarge, "LINE_TOO_LARGE");
    }

    [Fact]
    public async Task LowSurrogateAloneIsRejectedAsInvalidContent()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "bad\uDC00"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");

        LogPageTestSupport.AssertError(reply, "INVALID_CONTENT");
    }

    [Fact]
    public async Task CursorTableIsBoundedAndEvictsOldestCursor()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply first = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string firstCursor = LogPageTestSupport.NextCursor(first)!;
        for (int index = 0; index < 1_024; index++)
        {
            Reply next = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
            Assert.True(next.Success);
        }

        int readsBefore = source.SnapshotReads;
        Reply expired = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", firstCursor, "1");

        LogPageTestSupport.AssertError(expired, "CURSOR_EXPIRED");
        Assert.Equal(readsBefore, source.SnapshotReads);
    }

    [Fact]
    public async Task EmptyPageDoesNotAdvanceAndTruncatedPageDoesAdvance()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a", "b", "c"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;

        Reply empty = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");
        Assert.True(empty.Success);
        Assert.Empty(LogPageTestSupport.Lines(empty));
        Assert.Equal(cursor, LogPageTestSupport.NextCursor(empty));

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a", "b", "c", "d", "e"));
        Reply advanced = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");
        Assert.True(advanced.Success);
        Assert.Equal(["d"], LogPageTestSupport.Lines(advanced));
        Assert.True(LogPageTestSupport.Data(advanced).GetProperty("truncated").GetBoolean());
        Assert.NotEqual(cursor, LogPageTestSupport.NextCursor(advanced));
    }
}
