namespace DuCom.Core.Sessions;

// One explicit protocol-version query. No arbitrary payloads, no retries or device actions.
public sealed record EarVersionReply(byte Major, byte Minor, string Side);

public sealed class EarVersionQuery
{
    public const string RequestHex = "55 AA 00 03 90 01 00 02";
    private int _used;

    public static EarVersionReply? Parse(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i + 11 <= bytes.Length; i++)
        {
            var f = bytes.Slice(i, 11);
            if (f[0] != 0x55 || f[1] != 0xAA || f[2] is not (0x11 or 0x22) || f[3] != 6 ||
                f[4] != 0x90 || f[5] != 2 || f[6] != 0 || f[9] != f[2]) continue;
            int crc = 0;
            foreach (byte b in f[..10])
            {
                crc ^= b;
                for (int j = 0; j < 8; j++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0x8C);
            }
            if (crc == f[10]) return new(f[7], f[8], f[2] == 0x11 ? "left" : "right");
        }
        return null;
    }

    public async Task<EarVersionReply?> RunAsync(SerialSession session, Guid generation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Interlocked.Exchange(ref _used, 1) != 0) throw new InvalidOperationException("Already used.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        using var tap = session.RawTaps.Subscribe(new RawTrafficSubscriptionOptions { Id = $"version-{Guid.NewGuid():N}", MaximumBlocks = 64, MaximumBytes = 4096 });
        byte[] buffer = new byte[4096];
        int used = 0;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        await session.SendQueryAsync(generation, limit.Token).ConfigureAwait(false);
        while (!limit.IsCancellationRequested && session.RuntimeGeneration == generation)
        {
            var batch = await tap.ReadAsync(limit.Token).ConfigureAwait(false);
            if (batch.IsDisposed || batch.Gap != null || batch.Fault != null || batch.TotalDroppedBytes != 0) return null;
            foreach (var record in batch.Records)
            {
                if (record.Direction != RawTrafficDirection.Rx || record.MonotonicTimestamp < start) continue;
                if (record.Cursor.Generation != generation || record.Bytes.Length > buffer.Length - used) return null;
                record.Bytes.CopyTo(buffer.AsMemory(used));
                used += record.Bytes.Length;
                if (Parse(buffer.AsSpan(0, used)) is { } reply && session.RuntimeGeneration == generation) return reply;
            }
        }
        return null;
    }
}
