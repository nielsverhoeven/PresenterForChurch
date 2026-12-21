// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using Google.Protobuf;

namespace Pfc.Engine.Client;

/// <summary>Length-prefixed protobuf frames of engine/v1: u32 little-endian length, then the message.</summary>
public static class Frames
{
    /// <summary>Largest frame either side accepts (16 MiB).</summary>
    public const int MaxFrameBytes = 16 * 1024 * 1024;

    /// <summary>Writes one frame and flushes.</summary>
    public static void Write(Stream stream, IMessage message)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);
        int size = message.CalculateSize();
        if (size > MaxFrameBytes)
        {
            throw new InvalidOperationException($"Message of {size} bytes exceeds the {MaxFrameBytes} byte frame limit.");
        }

        var buffer = new byte[4 + size];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)size);
        message.WriteTo(buffer.AsSpan(4));
        stream.Write(buffer, 0, buffer.Length);
        stream.Flush();
    }

    /// <summary>Reads one frame; null at a clean end of the stream. Throws <see cref="InvalidDataException"/> for a broken stream.</summary>
    public static T? Read<T>(Stream stream, MessageParser<T> parser)
        where T : class, IMessage<T>
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(parser);
        var header = new byte[4];
        int got = ReadFully(stream, header);
        if (got == 0)
        {
            return null;
        }

        if (got < 4)
        {
            throw new InvalidDataException("Stream ended inside a frame header.");
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (size > MaxFrameBytes)
        {
            throw new InvalidDataException($"Frame of {size} bytes exceeds the limit.");
        }

        var body = new byte[size];
        if (ReadFully(stream, body) < body.Length)
        {
            throw new InvalidDataException("Stream ended inside a frame.");
        }

        return parser.ParseFrom(body);
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }
}
