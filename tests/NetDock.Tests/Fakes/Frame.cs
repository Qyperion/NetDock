using System.Buffers.Binary;
using System.Text;

namespace NetDock.Tests.Fakes;

/// <summary>Frames as the engine sends them for a process without a terminal.</summary>
internal static class Frame
{
    public static byte[] Output(string text) => Of(1, Encoding.UTF8.GetBytes(text));

    public static byte[] Error(string text) => Of(2, Encoding.UTF8.GetBytes(text));

    public static byte[] Of(byte stream, params byte[] payload)
    {
        byte[] header = [stream, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), payload.Length);
        return [.. header, .. payload];
    }
}
