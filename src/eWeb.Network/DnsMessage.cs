using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace eWeb.Network;

/// <summary>The few parts of the DNS wire format that a test of a DNS-over-HTTPS server needs.</summary>
internal static class DnsMessage
{
    public const ushort AddressV4 = 1, AddressV6 = 28;

    public static byte[] CreateQuery(string host, ushort type)
    {
        // Number 0, because answers may be cached by the server. One question, and the server shall do the work.
        var message = new List<byte> { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in host.Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63) throw new ArgumentException("This is not the name of a site.", nameof(host));
            message.Add((byte)bytes.Length);
            message.AddRange(bytes);
        }
        message.AddRange([0, (byte)(type >> 8), (byte)type, 0, 1]);
        return [.. message];
    }

    /// <exception cref="FormatException">This is not a DNS answer.</exception>
    public static IReadOnlyList<IPAddress> ReadAddresses(ReadOnlySpan<byte> message)
    {
        try
        {
            if ((message[2] & 0x80) == 0) throw new FormatException("This is a question, not an answer.");
            var (questions, answers) = (BinaryPrimitives.ReadUInt16BigEndian(message[4..]), BinaryPrimitives.ReadUInt16BigEndian(message[6..]));
            var position = 12;
            for (var i = 0; i < questions; i++) position = SkipName(message, position) + 4;
            var found = new List<IPAddress>();
            for (var i = 0; i < answers; i++)
            {
                position = SkipName(message, position);
                var type = BinaryPrimitives.ReadUInt16BigEndian(message[position..]);
                var length = BinaryPrimitives.ReadUInt16BigEndian(message[(position + 8)..]);
                var data = message.Slice(position + 10, length);
                if ((type, length) is (AddressV4, 4) or (AddressV6, 16)) found.Add(new IPAddress(data));
                position += 10 + length;
            }
            return found;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException) { throw new FormatException("The answer is cut off.", ex); }
    }

    private static int SkipName(ReadOnlySpan<byte> message, int position)
    {
        while (true)
        {
            var length = message[position];
            if (length == 0) return position + 1;
            // The rest of the name is somewhere earlier in the message.
            if (length >= 0xC0) return position + 2;
            position += length + 1;
        }
    }
}