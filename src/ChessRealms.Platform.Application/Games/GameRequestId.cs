using System.Buffers.Binary;

namespace ChessRealms.Platform.Application.Games;

public static class GameRequestId
{
    private const long LifetimeMilliseconds = 120_000;
    private const long ClockSkewMilliseconds = 30_000;

    public static bool IsFresh(Guid requestId, DateTimeOffset now)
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
        return issuedAt > current - LifetimeMilliseconds && issuedAt <= current + ClockSkewMilliseconds;
    }
}
