using System.Text.Json;
using DuCom.Automation;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class LogPageCommandTests
{
    [Fact]
    public async Task DisabledHostDoesNotDiscoverOrExecuteLogCommands()
    {
        var source = new LogPageTestSource { Enabled = false };
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "alpha"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply list = await LogPageTestSupport.SendAsync(registry, "commands.list");

        Assert.True(list.Success);
        JsonElement[] items = [.. LogPageTestSupport.Data(list).EnumerateArray()];
        Assert.Single(items);
        Assert.Equal("commands.list", items[0].GetProperty("id").GetString());

        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1"),
            "UNKNOWN_COMMAND");
        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(registry, "log.next", "handle", "cursor", "1"),
            "UNKNOWN_COMMAND");
        Assert.Equal(0, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);
    }

    [Fact]
    public async Task EnabledHostExposesExactlyTwoReadOnlySynchronousCommands()
    {
        var source = new LogPageTestSource();
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply list = await LogPageTestSupport.SendAsync(registry, "commands.list");
        Assert.True(list.Success);
        JsonElement[] items = [.. LogPageTestSupport.Data(list).EnumerateArray()];
        Assert.Equal(["commands.list", "log.next", "log.tail"],
            items.Select(item => item.GetProperty("id").GetString()!).ToArray());

        Dictionary<string, string> usages = items.ToDictionary(
            item => item.GetProperty("id").GetString()!,
            item => item.GetProperty("usage").GetString()!,
            StringComparer.Ordinal);
        Assert.Equal("log tail <handle> <limit>", usages["log.tail"]);
        Assert.Equal("log next <handle> <cursor> <limit>", usages["log.next"]);

        Reply details = await LogPageTestSupport.SendAsync(registry, "commands.list", "--details");
        Assert.True(details.Success);
        foreach (JsonElement item in LogPageTestSupport.Data(details).EnumerateArray())
        {
            Assert.Equal(4, item.EnumerateObject().Count());
            Assert.Equal("ReadOnly", item.GetProperty("access").GetString());
            Assert.False(item.GetProperty("isAsync").GetBoolean());
        }

        foreach (string unsupported in new[]
                 {
                     "log.write", "log.clear", "log.open", "log.follow", "log.select", "log.export",
                 })
        {
            LogPageTestSupport.AssertError(
                await LogPageTestSupport.SendAsync(registry, unsupported),
                "UNKNOWN_COMMAND");
        }

        Assert.Equal(0, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);
    }

    [Fact]
    public async Task EmptySnapshotReturnsEmptyPageWithoutCursor()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 10));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");

        Assert.True(reply.Success);
        JsonElement data = LogPageTestSupport.Data(reply);
        Assert.Equal(["lines", "count", "truncated", "nextCursor"], LogPageTestSupport.PropertyNames(data));
        Assert.Empty(LogPageTestSupport.Lines(reply));
        Assert.Equal(0, data.GetProperty("count").GetInt32());
        Assert.False(data.GetProperty("truncated").GetBoolean());
        Assert.Null(LogPageTestSupport.NextCursor(reply));
        LogPageTestSupport.AssertWithinBudget(reply);
        Assert.Equal(1, source.GrantChecks);
        Assert.Equal(1, source.SnapshotReads);
    }

    [Fact]
    public async Task SingleSegmentTailReturnsNewestAndEmptyNextDoesNotAdvance()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "alpha"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.True(tail.Success);
        Assert.Equal(["alpha"], LogPageTestSupport.Lines(tail));
        Assert.Equal(1, LogPageTestSupport.Data(tail).GetProperty("count").GetInt32());
        Assert.False(LogPageTestSupport.Data(tail).GetProperty("truncated").GetBoolean());
        string cursor = LogPageTestSupport.NextCursor(tail)!;
        Assert.InRange(cursor.Length, 1, 64);
        Assert.All(cursor, character =>
            Assert.True(char.IsAsciiLetterOrDigit(character) || character is '_' or '-'));

        Reply empty = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");
        Assert.True(empty.Success);
        Assert.Empty(LogPageTestSupport.Lines(empty));
        Assert.Equal(0, LogPageTestSupport.Data(empty).GetProperty("count").GetInt32());
        Assert.False(LogPageTestSupport.Data(empty).GetProperty("truncated").GetBoolean());
        Assert.Equal(cursor, LogPageTestSupport.NextCursor(empty));

        Reply emptyAgain = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");
        Assert.True(emptyAgain.Success);
        Assert.Empty(LogPageTestSupport.Lines(emptyAgain));
        Assert.Equal(cursor, LogPageTestSupport.NextCursor(emptyAgain));
        Assert.Equal(3, source.SnapshotReads);
    }

    [Fact]
    public async Task TailReturnsLatestSuffixAndMarksDiscardedEarlierSegments()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(7, 100, "s0", "s1", "s2", "s3", "s4"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "2");

        Assert.True(tail.Success);
        Assert.Equal(["s3", "s4"], LogPageTestSupport.Lines(tail));
        Assert.Equal(2, LogPageTestSupport.Data(tail).GetProperty("count").GetInt32());
        Assert.True(LogPageTestSupport.Data(tail).GetProperty("truncated").GetBoolean());
        LogPageTestSupport.AssertWithinBudget(tail);

        Reply next = await LogPageTestSupport.SendAsync(
            registry,
            "log.next",
            "handle",
            LogPageTestSupport.NextCursor(tail)!,
            "2");
        Assert.True(next.Success);
        Assert.Empty(LogPageTestSupport.Lines(next));
        Assert.False(LogPageTestSupport.Data(next).GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task NextReturnsEarliestPrefixAfterCursorWithoutDuplicatesOrGaps()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(7, 1, "s0", "s1", "s2", "s3", "s4"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "2");
        string cursor = LogPageTestSupport.NextCursor(tail)!;

        source.Update("handle", LogPageTestSupport.PublicSnapshot(
            7, 1, "s0", "s1", "s2", "s3", "s4", "s5", "s6", "s7"));

        Reply page1 = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "2");
        Assert.True(page1.Success);
        Assert.Equal(["s5", "s6"], LogPageTestSupport.Lines(page1));
        Assert.True(LogPageTestSupport.Data(page1).GetProperty("truncated").GetBoolean());
        string cursor1 = LogPageTestSupport.NextCursor(page1)!;

        Reply page2 = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor1, "2");
        Assert.True(page2.Success);
        Assert.Equal(["s7"], LogPageTestSupport.Lines(page2));
        Assert.False(LogPageTestSupport.Data(page2).GetProperty("truncated").GetBoolean());
        string cursor2 = LogPageTestSupport.NextCursor(page2)!;

        Reply page3 = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor2, "2");
        Assert.True(page3.Success);
        Assert.Empty(LogPageTestSupport.Lines(page3));
        Assert.False(LogPageTestSupport.Data(page3).GetProperty("truncated").GetBoolean());
        Assert.Equal(cursor2, LogPageTestSupport.NextCursor(page3));

        string[] all = [.. LogPageTestSupport.Lines(tail), .. LogPageTestSupport.Lines(page1),
            .. LogPageTestSupport.Lines(page2)];
        Assert.Equal(["s3", "s4", "s5", "s6", "s7"], all);
        Assert.Equal(all.Length, all.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task NextPaginationUnderByteBudgetHasNoDuplicatesOrGaps()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;

        string[] body =
        [
            .. Enumerable.Range(0, 100)
                .Select(index => $"line-{index:D3}-" + new string('x', 500)),
        ];
        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, ["seed", .. body]));

        List<string> collected = [];
        int pages = 0;
        while (collected.Count < body.Length && pages++ < 20)
        {
            Reply page = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "100");
            Assert.True(page.Success);
            LogPageTestSupport.AssertWithinBudget(page);
            string[] lines = LogPageTestSupport.Lines(page);
            collected.AddRange(lines);
            cursor = LogPageTestSupport.NextCursor(page)!;
            if (!LogPageTestSupport.Data(page).GetProperty("truncated").GetBoolean())
            {
                break;
            }
        }

        Assert.Equal(body, collected);
        Assert.Equal(body.Length, collected.Distinct(StringComparer.Ordinal).Count());

        Reply empty = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "100");
        Assert.True(empty.Success);
        Assert.Empty(LogPageTestSupport.Lines(empty));
        Assert.False(LogPageTestSupport.Data(empty).GetProperty("truncated").GetBoolean());
        Assert.Equal(cursor, LogPageTestSupport.NextCursor(empty));
    }

    [Fact]
    public async Task TailBudgetTruncationKeepsNewestSegmentAndMarksTruncated()
    {
        var source = new LogPageTestSource();
        string[] body =
        [
            .. Enumerable.Range(0, 10)
                .Select(index => $"tail-{index}-" + new string('y', 4_000)),
        ];
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, body));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "10");

        Assert.True(tail.Success);
        string[] lines = LogPageTestSupport.Lines(tail);
        Assert.InRange(lines.Length, 1, 9);
        Assert.True(LogPageTestSupport.Data(tail).GetProperty("truncated").GetBoolean());
        Assert.Equal(body[^1], lines[^1]);
        Assert.Equal(body[^lines.Length..], lines);
        LogPageTestSupport.AssertWithinBudget(tail);

        Reply next = await LogPageTestSupport.SendAsync(
            registry,
            "log.next",
            "handle",
            LogPageTestSupport.NextCursor(tail)!,
            "10");
        Assert.True(next.Success);
        Assert.Empty(LogPageTestSupport.Lines(next));
    }

    [Fact]
    public async Task CrossHandleCursorIsRejectedWithoutReadingTheOtherHandle()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle-a", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        source.Authorize("handle-b", LogPageTestSupport.PublicSnapshot(1, 1, "b"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tailA = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle-a", "1");
        Reply tailB = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle-b", "1");
        int readsBefore = source.SnapshotReads;

        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(
                registry,
                "log.next",
                "handle-b",
                LogPageTestSupport.NextCursor(tailA)!,
                "1"),
            "CURSOR_EXPIRED");
        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(
                registry,
                "log.next",
                "handle-a",
                LogPageTestSupport.NextCursor(tailB)!,
                "1"),
            "CURSOR_EXPIRED");

        Assert.Equal(readsBefore, source.SnapshotReads);
    }

    [Fact]
    public async Task CursorFromAnotherHostRegistryIsRejectedWithoutReadingContent()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry firstHost = LogPageTestSupport.Registry(source);
        CommandRegistry secondHost = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(firstHost, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;
        int readsBefore = source.SnapshotReads;

        Reply crossHost = await LogPageTestSupport.SendAsync(
            secondHost,
            "log.next",
            "handle",
            cursor,
            "1");

        LogPageTestSupport.AssertError(crossHost, "CURSOR_EXPIRED");
        Assert.Equal(readsBefore, source.SnapshotReads);
    }

    [Fact]
    public async Task GenerationChangeInvalidatesCursor()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        source.Update("handle", LogPageTestSupport.PublicSnapshot(2, 1, "a"));

        Reply next = await LogPageTestSupport.SendAsync(
            registry,
            "log.next",
            "handle",
            LogPageTestSupport.NextCursor(tail)!,
            "1");

        LogPageTestSupport.AssertError(next, "CURSOR_EXPIRED");
        Assert.Equal(2, source.SnapshotReads);
    }

    [Fact]
    public async Task EvictedCursorIsRejectedAndDoesNotReadTail()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a", "b", "c", "d", "e"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 7, "g", "h", "i"));
        Reply evicted = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");
        LogPageTestSupport.AssertError(evicted, "CURSOR_EXPIRED");

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 6, "f", "g", "h", "i"));
        Reply stillValid = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");
        Assert.True(stillValid.Success);
        Assert.Equal(["f"], LogPageTestSupport.Lines(stillValid));
    }

    [Fact]
    public async Task UnknownAndMalformedCursorsAreDistinguished()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(registry, "log.next", "handle", "unknown-cursor", "1"),
            "CURSOR_EXPIRED");
        Assert.Equal(1, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);

        foreach (string malformed in new[] { "bad cursor", "bad/cursor", "bad.cursor", new string('c', 65) })
        {
            LogPageTestSupport.AssertError(
                await LogPageTestSupport.SendAsync(registry, "log.next", "handle", malformed, "1"),
                "INVALID_ARGUMENT");
        }

        Assert.Equal(1, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);
    }

    [Fact]
    public async Task CursorLengthBoundariesAreFormatValidated()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        foreach (string cursor in new[] { "c", new string('c', 64) })
        {
            LogPageTestSupport.AssertError(
                await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1"),
                "CURSOR_EXPIRED");
        }

        Assert.Equal(2, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);
    }

    [Fact]
    public async Task PermissionDeniedAndRevokedNeverReadContent()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(registry, "log.tail", "missing", "1"),
            "PERMISSION_DENIED");
        Assert.Equal(1, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;
        Assert.Equal(1, source.SnapshotReads);

        source.Revoke("handle");
        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1"),
            "PERMISSION_DENIED");
        LogPageTestSupport.AssertError(
            await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1"),
            "PERMISSION_DENIED");
        Assert.Equal(1, source.SnapshotReads);
    }

    public static IEnumerable<object[]> InvalidRequests()
    {
        yield return ["log.tail", Array.Empty<string>()];
        yield return ["log.tail", new[] { "handle" }];
        yield return ["log.tail", new[] { "handle", "1", "extra" }];
        yield return ["log.tail", new[] { "", "1" }];
        yield return ["log.tail", new[] { "bad handle", "1" }];
        yield return ["log.tail", new[] { "bad/handle", "1" }];
        yield return ["log.tail", new[] { "bad.handle", "1" }];
        yield return ["log.tail", new[] { "handle\u4E2D", "1" }];
        yield return ["log.tail", new[] { "handle", null! }];
        yield return ["log.tail", new[] { "handle", "" }];
        yield return ["log.tail", new[] { "handle", "0" }];
        yield return ["log.tail", new[] { "handle", "00" }];
        yield return ["log.tail", new[] { "handle", "01" }];
        yield return ["log.tail", new[] { "handle", "101" }];
        yield return ["log.tail", new[] { "handle", "-1" }];
        yield return ["log.tail", new[] { "handle", "+1" }];
        yield return ["log.tail", new[] { "handle", " 1" }];
        yield return ["log.tail", new[] { "handle", "1 " }];
        yield return ["log.tail", new[] { "handle", "1.0" }];
        yield return ["log.tail", new[] { "handle", "1a" }];
        yield return ["log.tail", new[] { "handle", "١" }];
        yield return ["log.tail", new[] { "handle", "１" }];
        yield return ["log.tail", new[] { new string('h', 65), "1" }];
        yield return ["log.next", Array.Empty<string>()];
        yield return ["log.next", new[] { "handle" }];
        yield return ["log.next", new[] { "handle", "cursor" }];
        yield return ["log.next", new[] { "handle", "cursor", "1", "extra" }];
        yield return ["log.next", new[] { "handle", "bad cursor", "1" }];
        yield return ["log.next", new[] { "handle", "cursor", "0" }];
        yield return ["log.next", new[] { "handle", "cursor", "101" }];
        yield return ["log.next", new[] { "handle", "cursor", "01" }];
        yield return ["log.next", new[] { "bad handle", "cursor", "1" }];
        yield return ["log.next", new[] { "handle", "cursor", "１" }];
        yield return ["log.next", new[] { "handle", "cursor", null! }];
        yield return ["log.next", new[] { "handle", new string('c', 65), "1" }];
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task InvalidArgumentsAreRejectedBeforeAnySourceCall(string command, string[] arguments)
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await registry.DispatchRemoteAsync(
            Request.Create(command, arguments),
            CancellationToken.None);

        LogPageTestSupport.AssertError(reply, "INVALID_ARGUMENT");
        Assert.Equal(0, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);
    }

    [Fact]
    public async Task HandleAndLimitBoundariesAreAccepted()
    {
        var source = new LogPageTestSource();
        string shortHandle = "a";
        string longHandle = new('h', 64);
        string punctuatedHandle = "a_b-c";
        source.Authorize(shortHandle, LogPageTestSupport.PublicSnapshot(1, 1, "short"));
        source.Authorize(longHandle, LogPageTestSupport.PublicSnapshot(1, 1, "long"));
        source.Authorize(punctuatedHandle, LogPageTestSupport.PublicSnapshot(1, 1, "punct"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        foreach ((string handle, string limit, string expected) in new[]
                 {
                     (shortHandle, "1", "short"),
                     (longHandle, "100", "long"),
                     (punctuatedHandle, "1", "punct"),
                 })
        {
            Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", handle, limit);
            Assert.True(reply.Success);
            Assert.Equal([expected], LogPageTestSupport.Lines(reply));
        }
    }

    [Fact]
    public async Task ProviderFailuresReturnCommandFailedWithoutLeakingDetails()
    {
        const string secret = @"C:\Users\Alice\customer\secret-device-id.log";
        var source = new LogPageTestSource
        {
            GrantFailure = new InvalidOperationException(secret),
        };
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply denied = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        LogPageTestSupport.AssertError(denied, "COMMAND_FAILED");
        Assert.Equal(0, source.SnapshotReads);
        AssertNoSecret(denied, secret);

        source.GrantFailure = null;
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        source.ReadFailure = new InvalidOperationException(secret);
        Reply readFailure = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        LogPageTestSupport.AssertError(readFailure, "COMMAND_FAILED");
        Assert.Equal(1, source.SnapshotReads);
        AssertNoSecret(readFailure, secret);
    }

    [Fact]
    public async Task NextProviderFailureReturnsCommandFailedWithoutDetails()
    {
        const string secret = @"C:\Users\Alice\customer\next-secret.log";
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;

        source.ReadFailure = new InvalidOperationException(secret);
        Reply next = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "1");

        LogPageTestSupport.AssertError(next, "COMMAND_FAILED");
        Assert.Equal(2, source.SnapshotReads);
        AssertNoSecret(next, secret);
    }

    [Fact]
    public async Task NullSnapshotReturnsCommandFailedWithoutDetails()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", null!);
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");

        LogPageTestSupport.AssertError(reply, "COMMAND_FAILED");
        Assert.Equal(1, source.SnapshotReads);
    }

    [Fact]
    public async Task NullSegmentListReturnsCommandFailedWithoutDetails()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", new LogPageSnapshot(1, 1, null!));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");

        LogPageTestSupport.AssertError(reply, "COMMAND_FAILED");
        Assert.Equal(1, source.SnapshotReads);
    }

    [Fact]
    public async Task PreCancelledRequestDoesNotTouchTheSource()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        using CancellationTokenSource stop = new();
        stop.Cancel();

        Reply reply = await registry.DispatchRemoteAsync(
            Request.Create("log.tail", "handle", "1"),
            stop.Token);

        LogPageTestSupport.AssertError(reply, "CANCELLED");
        Assert.Equal(0, source.GrantChecks);
        Assert.Equal(0, source.SnapshotReads);
    }

    [Fact]
    public async Task NonPublicSegmentRejectsTheWholePageWithoutPartialContent()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", new LogPageSnapshot(1, 1,
        [
            new("public-before", true),
            new("secret-customer-record", false),
            new("public-after", true),
        ]));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "100");
        LogPageTestSupport.AssertError(tail, "PERMISSION_DENIED");
        string raw = JsonSerializer.Serialize(tail, JsonSerializerOptions.Web);
        Assert.DoesNotContain("public-before", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("public-after", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-customer-record", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonPublicSegmentInNextPageRejectsTheWholePage()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "seed"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);
        Reply tail = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        string cursor = LogPageTestSupport.NextCursor(tail)!;

        source.Update("handle", new LogPageSnapshot(1, 1,
        [
            new("seed", true),
            new("public-before", true),
            new("secret-customer-record", false),
            new("public-after", true),
        ]));

        Reply next = await LogPageTestSupport.SendAsync(registry, "log.next", "handle", cursor, "100");
        LogPageTestSupport.AssertError(next, "PERMISSION_DENIED");
        string raw = JsonSerializer.Serialize(next, JsonSerializerOptions.Web);
        Assert.DoesNotContain("public-before", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("public-after", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-customer-record", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidUnicodeRejectsTheWholeSnapshot()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", new LogPageSnapshot(1, 1,
        [
            new("ok-before", true),
            new("bad\uD800", true),
            new("ok-after", true),
        ]));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "100");

        LogPageTestSupport.AssertError(reply, "INVALID_CONTENT");
        string raw = JsonSerializer.Serialize(reply, JsonSerializerOptions.Web);
        Assert.DoesNotContain("ok-before", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("ok-after", raw, StringComparison.Ordinal);
        Assert.Equal(1, source.SnapshotReads);
    }

    [Fact]
    public async Task ChineseQuotesBackslashesControlsAndNonBmpRoundTrip()
    {
        string[] values =
        [
            "中文",
            "quote\" and backslash\\",
            "control\u0001\n\t",
            "😀",
        ];
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, values));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "100");

        Assert.True(reply.Success);
        Assert.Equal(values, LogPageTestSupport.Lines(reply));
        LogPageTestSupport.AssertWithinBudget(reply);
        using JsonDocument document = JsonDocument.Parse(
            JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
        Assert.Equal("OK", document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SameLogicalLineSegmentsStaySeparateAndInOrder()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "part-1", "part-2"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "10");

        Assert.True(reply.Success);
        Assert.Equal(["part-1", "part-2"], LogPageTestSupport.Lines(reply));
        Assert.Equal(2, LogPageTestSupport.Data(reply).GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task ResponsesExposeOnlyWhitelistedFieldsAndNoInternalMetadata()
    {
        const string handle = "opaque-handle-1";
        var source = new LogPageTestSource();
        source.Authorize(handle, LogPageTestSupport.PublicSnapshot(42, 900, "alpha"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply reply = await LogPageTestSupport.SendAsync(registry, "log.tail", handle, "1");
        Assert.True(reply.Success);
        JsonElement data = LogPageTestSupport.Data(reply);
        Assert.Equal(["lines", "count", "truncated", "nextCursor"], LogPageTestSupport.PropertyNames(data));

        string raw = JsonSerializer.Serialize(reply, JsonSerializerOptions.Web);
        using JsonDocument document = JsonDocument.Parse(raw);
        Assert.Equal(["schemaVersion", "requestId", "command", "code", "data", "success"],
            LogPageTestSupport.PropertyNames(document.RootElement));
        Assert.DoesNotContain(handle, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("generation", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("firstSequence", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("logicalId", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("runtimeId", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("device", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("path", raw, StringComparison.OrdinalIgnoreCase);

        Reply error = await LogPageTestSupport.SendAsync(registry, "log.tail", "missing", "1");
        LogPageTestSupport.AssertError(error, "PERMISSION_DENIED");
        string errorRaw = JsonSerializer.Serialize(error, JsonSerializerOptions.Web);
        Assert.DoesNotContain("missing", errorRaw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RepeatedCallsReadTheLatestSnapshotOncePerRequest()
    {
        var source = new LogPageTestSource();
        source.Authorize("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a"));
        CommandRegistry registry = LogPageTestSupport.Registry(source);

        Reply first = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.Equal(["a"], LogPageTestSupport.Lines(first));
        Assert.Equal(1, source.SnapshotReads);

        source.Update("handle", LogPageTestSupport.PublicSnapshot(1, 1, "a", "b"));
        Reply second = await LogPageTestSupport.SendAsync(registry, "log.tail", "handle", "1");
        Assert.Equal(["b"], LogPageTestSupport.Lines(second));
        Assert.Equal(2, source.SnapshotReads);
    }

    private static void AssertNoSecret(Reply reply, string secret)
    {
        string raw = JsonSerializer.Serialize(reply, JsonSerializerOptions.Web);
        Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Alice", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", raw, StringComparison.Ordinal);
    }
}

internal sealed class LogPageTestSource : ILogPageSource
{
    private readonly Dictionary<string, Grant> _grants = new(StringComparer.Ordinal);

    public bool Enabled { get; set; } = true;

    public int GrantChecks { get; private set; }

    public int SnapshotReads { get; private set; }

    public Exception? GrantFailure { get; set; }

    public Exception? ReadFailure { get; set; }

    bool ILogPageSource.IsEnabled => Enabled;

    public void Authorize(string handle, LogPageSnapshot snapshot) =>
        _grants[handle] = new Grant(snapshot);

    public void Revoke(string handle)
    {
        if (_grants.TryGetValue(handle, out Grant? grant))
        {
            _grants[handle] = grant with { Revoked = true };
        }
    }

    public void Update(string handle, LogPageSnapshot snapshot)
    {
        _grants[handle] = _grants[handle] with { Snapshot = snapshot };
    }

    public LogPageGrantState CheckGrant(string handle)
    {
        GrantChecks++;
        if (GrantFailure is not null)
        {
            throw GrantFailure;
        }

        if (!_grants.TryGetValue(handle, out Grant? grant))
        {
            return LogPageGrantState.Missing;
        }

        return grant.Revoked ? LogPageGrantState.Revoked : LogPageGrantState.Active;
    }

    public LogPageSnapshot ReadSnapshot(string handle)
    {
        SnapshotReads++;
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }

        return _grants[handle].Snapshot;
    }

    private sealed record Grant(LogPageSnapshot Snapshot, bool Revoked = false);
}

internal static class LogPageTestSupport
{
    internal static CommandRegistry Registry(LogPageTestSource source) =>
        new(LogPageCommands.Create(source, new LogPageCursorTable()));

    internal static async Task<Reply> SendAsync(
        CommandRegistry registry,
        string command,
        params string[] arguments) =>
        await registry.DispatchRemoteAsync(Request.Create(command, arguments), CancellationToken.None);

    internal static JsonElement Data(Reply reply) => reply.Data!.Value;

    internal static string[] PropertyNames(JsonElement element) =>
        [.. element.EnumerateObject().Select(property => property.Name)];

    internal static string[] Lines(Reply reply) =>
        [.. Data(reply).GetProperty("lines").EnumerateArray().Select(item => item.GetString()!)];

    internal static string? NextCursor(Reply reply) =>
        Data(reply).GetProperty("nextCursor").GetString();

    internal static void AssertError(Reply reply, string code)
    {
        Assert.Equal(code, reply.Code);
        Assert.False(reply.Success);
        Assert.Null(reply.Data);
    }

    internal static void AssertWithinBudget(Reply reply) =>
        Assert.InRange(
            JsonSerializer.SerializeToUtf8Bytes(reply, JsonSerializerOptions.Web).Length,
            1,
            32_768);

    internal static LogPageSnapshot PublicSnapshot(
        long generation,
        long firstSequence,
        params string[] texts) =>
        new(generation, firstSequence,
            [.. texts.Select(text => new LogPageSegment(text, true))]);
}
