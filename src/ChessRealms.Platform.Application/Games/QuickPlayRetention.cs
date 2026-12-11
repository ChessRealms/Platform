using System.Buffers.Binary;

namespace ChessRealms.Platform.Application.Games;

public static class QuickPlayRetention
{
    private static readonly TimeSpan RecoveryWindow = TimeSpan.FromMinutes(10);
    private const long JoinLifetimeMilliseconds = 120_000;
    private const long JoinClockSkewMilliseconds = 30_000;

    public static DateTimeOffset Cutoff(DateTimeOffset now) => now - RecoveryWindow;

    public static bool IsFreshJoin(Guid requestId, DateTimeOffset now)
    {
        Span<byte> bytes = stackalloc byte[16];
        requestId.TryWriteBytes(bytes, bigEndian: true, out _);
        if (requestId.Version != 7 || (bytes[8] & 0xc0) != 0x80)
        {
            return false;
        }

        long issuedAt = ((long)BinaryPrimitives.ReadUInt16BigEndian(bytes) << 32)
            | BinaryPrimitives.ReadUInt32BigEndian(bytes[2..]);
        long current = now.ToUnixTimeMilliseconds();
        return issuedAt > current - JoinLifetimeMilliseconds && issuedAt <= current + JoinClockSkewMilliseconds;
    }
}
