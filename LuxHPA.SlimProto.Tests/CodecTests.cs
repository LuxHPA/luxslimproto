// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Buffers.Binary;

namespace LuxHPA.SlimProto.Tests;

/// <summary>
/// The SlimProto codec: fragmented receive, golden server messages and client frames, and errors
/// </summary>
public sealed class CodecTests
{
    #region Public methods

    /// <summary>
    /// The decoder takes fragmented and coalesced frames, enforces its receive limit, reports truncation at end of
    /// stream and latches its errors
    /// </summary>
    [Fact]
    public void ReceiveFragmentsCoalescingBoundsEofAndLatchedErrors()
    {
        // Receive limits outside 4 to 4096 are refused
        Assert.Equal(SlimProtoErrorKind.InvalidReceiveLimit, Assert.Throws<SlimProtoError>(() => new ServerDecoder(3)).Kind);
        Assert.Equal(SlimProtoErrorKind.InvalidReceiveLimit, Assert.Throws<SlimProtoError>(() => new ServerDecoder(4097)).Kind);

        // Two coalesced frames, split inside the length field: one message per call, the rest left unconsumed
        byte[] first = ServerFrame("cont"u8, new byte[] { 0, 0, 0, 7, 1 });
        byte[] second = ServerFrame("aude"u8, new byte[] { 1, 0 });
        byte[] wire = Bytes(first, second);
        ServerDecoder decoder = new ServerDecoder(4096);
        decoder.Feed(wire.AsSpan(0, 1), out int consumed, out _);
        Assert.Equal(1, consumed);
        Assert.False(decoder.Feed(wire.AsSpan(1, 2), out _, out _));
        Assert.True(decoder.Feed(wire.AsSpan(3), out consumed, out ServerMessage message));
        Assert.Equal(first.Length - 3, consumed);
        Assert.Equal(ServerMessageKind.Cont, message.Kind);
        Assert.Equal(7u, message.Cont.Metaint);
        Assert.Equal(1, message.Cont.LoopFlag);
        Assert.True(message.Cont.Trailing.IsEmpty);
        Assert.True(decoder.Feed(wire.AsSpan(3 + consumed), out consumed, out message));
        Assert.Equal(second.Length, consumed);
        Assert.Equal(ServerMessageKind.Aude, message.Kind);
        Assert.Equal(1, message.Aude.EnableSpdif);
        Assert.Equal(0, message.Aude.EnableDac);
        Assert.True(message.Aude.Trailing.IsEmpty);
        decoder.Finish();

        // A frame exactly at the receive limit decodes as an unknown opcode
        byte[] full = ServerFrame("????"u8, Enumerable.Repeat((byte)0xA5, 4092).ToArray());
        decoder = new ServerDecoder(4096);
        Assert.True(decoder.Feed(full, out consumed, out message));
        Assert.Equal(full.Length, consumed);
        Assert.Equal(ServerMessageKind.Unknown, message.Kind);
        Assert.True(message.Opcode.SequenceEqual("????"u8));
        Assert.Equal(4092, message.Payload.Length);

        // A frame past the limit latches its error until the decoder is reset
        byte[] tooLarge = ServerFrame("????"u8, new byte[4093]);
        decoder = new ServerDecoder(4096);
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Assert.Throws<SlimProtoError>(() => decoder.Feed(tooLarge, out _, out _)).Kind);
        Assert.Equal(
            SlimProtoErrorKind.FrameTooLarge,
            Assert.Throws<SlimProtoError>(() => decoder.Feed(new byte[] { 0, 4, (byte)'x', (byte)'x', (byte)'x', (byte)'x' }, out _, out _)).Kind);
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Assert.Throws<SlimProtoError>(decoder.Finish).Kind);
        decoder = new ServerDecoder(4096);
        Assert.True(decoder.Feed(ServerFrame("????"u8, Array.Empty<byte>()), out _, out _));

        // A smaller receive limit is enforced too
        ServerDecoder small = new ServerDecoder(8);
        byte[] overSmall = ServerFrame("????"u8, new byte[] { 1, 2, 3, 4, 5 });
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Assert.Throws<SlimProtoError>(() => small.Feed(overSmall, out _, out _)).Kind);

        // End of stream within a frame is truncation, and stays so
        byte[] truncated = ServerFrame("????"u8, new byte[] { 1, 2, 3 });
        decoder = new ServerDecoder(64);
        Assert.False(decoder.Feed(truncated.AsSpan(0, truncated.Length - 1), out _, out _));
        Assert.Equal(SlimProtoErrorKind.Truncated, Assert.Throws<SlimProtoError>(decoder.Finish).Kind);
        Assert.Equal(SlimProtoErrorKind.Truncated, Assert.Throws<SlimProtoError>(decoder.Finish).Kind);

        // A decode error latches as well
        byte[] malformed = ServerFrame("setd"u8, new byte[] { 0, (byte)'n', (byte)'o' });
        decoder = new ServerDecoder(64);
        Assert.Equal(SlimProtoErrorKind.MissingTerminator, Assert.Throws<SlimProtoError>(() => decoder.Feed(malformed, out _, out _)).Kind);
        byte[] empty = ServerFrame("????"u8, Array.Empty<byte>());
        Assert.Equal(SlimProtoErrorKind.MissingTerminator, Assert.Throws<SlimProtoError>(() => decoder.Feed(empty, out _, out _)).Kind);
        decoder = new ServerDecoder(64);
        Assert.True(decoder.Feed(empty, out _, out _));
    }

    /// <summary>
    /// The server messages decode their fields as sent and keep the bytes they do not interpret
    /// </summary>
    [Fact]
    public void ServerGoldenMessagesPreserveWireValuesAndOpaqueBytes()
    {
        // strm s keeps codec, transition and request bytes as sent
        byte[] start = new byte[]
        {
            (byte)'s', (byte)'2', (byte)'?', 16, 48, 2, 1, 3, 4, 5, 6, 7, 8, 9,
            0xAA, 0xBB, 0xCC, 0xDD,
            0x12, 0x34, 1, 2, 3, 4,
            0xFF, 0, 0x80,
        };
        ServerMessage message = ServerMessage.Decode("strm"u8, start);
        Assert.Equal(ServerMessageKind.Strm, message.Kind);
        Assert.Equal(StrmCommand.Start, message.Strm.Command);
        StrmStart value = message.Strm.Start;
        Assert.Equal((byte)'2', value.Autostart);
        Assert.Equal(new CodecHint((byte)'?', 16, 48, 2, 1), value.Codec);
        Assert.Equal(3, value.Threshold);
        Assert.Equal(8, value.OutputThreshold);
        Assert.Equal(new WireWord(0xAABBCCDD), value.ReplayGain);
        Assert.Equal(0x1234, value.ServerPort);
        Assert.True(value.ServerIp.SequenceEqual(new byte[] { 1, 2, 3, 4 }));
        Assert.True(value.Request.SequenceEqual(new byte[] { 0xFF, 0, 0x80 }));

        // The control commands, quit, flush and unknown commands and opcodes keep their opaque bytes
        byte[] control = Bytes(new byte[] { (byte)'t' }, Enumerable.Repeat((byte)0xA5, 13).ToArray(), new byte[] { 1, 2, 3, 4, 0xEE });
        message = ServerMessage.Decode("strm"u8, control);
        Assert.Equal(StrmCommand.Time, message.Strm.Command);
        Assert.True(message.Strm.Control.UnusedPrefix.SequenceEqual(Enumerable.Repeat((byte)0xA5, 13).ToArray()));
        Assert.Equal(new WireWord(0x01020304), message.Strm.Control.Value);
        Assert.True(message.Strm.Control.Trailing.SequenceEqual(new byte[] { 0xEE }));

        message = ServerMessage.Decode("strm"u8, new byte[] { (byte)'q', 9 });
        Assert.Equal(StrmCommand.Quit, message.Strm.Command);
        Assert.True(message.Strm.Trailing.SequenceEqual(new byte[] { 9 }));
        message = ServerMessage.Decode("strm"u8, "f"u8);
        Assert.Equal(StrmCommand.Flush, message.Strm.Command);
        Assert.True(message.Strm.Trailing.IsEmpty);
        foreach (byte command in "pau"u8)
        {
            byte[] payload = Bytes(new byte[] { command }, new byte[13], new byte[] { 9, 8, 7, 6 });
            ServerMessage.Decode("strm"u8, payload);
        }
        message = ServerMessage.Decode("strm"u8, new byte[] { (byte)'z', 0xFF });
        Assert.Equal(StrmCommand.Unknown, message.Strm.Command);
        Assert.Equal((byte)'z', message.Strm.CommandByte);
        Assert.True(message.Strm.Trailing.SequenceEqual(new byte[] { 0xFF }));
        message = ServerMessage.Decode(new byte[] { 0x80, (byte)'?', 0, 1 }, new byte[] { 0, 0xFF });
        Assert.Equal(ServerMessageKind.Unknown, message.Kind);
        Assert.True(message.Opcode.SequenceEqual(new byte[] { 0x80, (byte)'?', 0, 1 }));
        Assert.True(message.Payload.SequenceEqual(new byte[] { 0, 0xFF }));

        // Fixed layouts of codc, audg, setd and serv
        message = ServerMessage.Decode("codc"u8, new byte[] { (byte)'m', 24, 96, 2, 0, 0xFE });
        Assert.Equal(new CodecHint((byte)'m', 24, 96, 2, 0), message.Codc.Codec);
        Assert.True(message.Codc.Trailing.SequenceEqual(new byte[] { 0xFE }));
        message = ServerMessage.Decode("audg"u8, new byte[] { 0, 0, 0, 1, 0, 0, 0, 2, 3, 4, 0, 0, 0, 5, 0, 0, 0, 6 });
        Audg gain = message.Audg;
        Assert.Equal(1u, gain.OldGainLeft);
        Assert.Equal(2u, gain.OldGainRight);
        Assert.Equal(3, gain.Adjust);
        Assert.Equal(4, gain.Preamp);
        Assert.Equal(5u, gain.GainLeft);
        Assert.Equal(6u, gain.GainRight);
        Assert.True(gain.Trailing.IsEmpty);
        message = ServerMessage.Decode("setd"u8, new byte[] { 0, (byte)'n', 0xFF, 0, 7 });
        Assert.Equal(SetdKind.Name, message.Setd.Kind);
        Assert.True(message.Setd.Name.SequenceEqual(new byte[] { (byte)'n', 0xFF }));
        Assert.True(message.Setd.Trailing.SequenceEqual(new byte[] { 7 }));
        message = ServerMessage.Decode("setd"u8, new byte[] { 9, 0, 0xFF });
        Assert.Equal(SetdKind.Other, message.Setd.Kind);
        Assert.Equal(9, message.Setd.Id);
        Assert.True(message.Setd.Data.SequenceEqual(new byte[] { 0, 0xFF }));
        byte[] serv = Bytes(new byte[] { 1, 2, 3, 4 }, Enumerable.Repeat((byte)0x10, 10).ToArray());
        message = ServerMessage.Decode("serv"u8, serv);
        Assert.True(message.Serv.ServerIp.SequenceEqual(new byte[] { 1, 2, 3, 4 }));
        Assert.True(message.Serv.Trailing.SequenceEqual(Enumerable.Repeat((byte)0x10, 10).ToArray()));
        message = ServerMessage.Decode("serv"u8, new byte[] { 1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        Assert.False(message.Serv.TryGetSyncGroup(out _));
    }

    /// <summary>
    /// The client messages encode to their golden frames, and a rejected message leaves the destination untouched
    /// </summary>
    [Fact]
    public void ClientGoldenFramesAndErrors()
    {
        // Golden client frames
        ClientMessage helo = ClientMessage.Helo(new Helo
        {
            DeviceId = 12,
            Revision = 2,
            Mac = new byte[] { 1, 2, 3, 4, 5, 6 },
            Uuid = Enumerable.Repeat((byte)0x10, 16).ToArray(),
            WlanChannelList = 0x1234,
            BytesReceived = 0x0102_0304_0506_0708,
            Language = "en"u8,
            Capabilities = ",x"u8,
        });
        byte[] expectedHelo = Bytes(
            "HELO"u8.ToArray(), new byte[] { 0, 0, 0, 38 },
            new byte[] { 12, 2, 1, 2, 3, 4, 5, 6 },
            Enumerable.Repeat((byte)0x10, 16).ToArray(),
            new byte[] { 0x12, 0x34, 1, 2, 3, 4, 5, 6, 7, 8 },
            "en,x"u8.ToArray());
        AssertEncoded(helo, expectedHelo);

        Stat stat = new Stat
        {
            Event = "STMs"u8,
            NumCrlf = 1,
            MasInitialized = 2,
            MasMode = 3,
            StreamBufferSize = 0x0102_0304,
            StreamBufferFullness = 0x1112_1314,
            BytesReceived = 0x0102_0304_0506_0708,
            SignalStrength = 0x2233,
            Jiffies = 0x2526_2728,
            OutputBufferSize = 0x3132_3334,
            OutputBufferFullness = 0x4142_4344,
            ElapsedSeconds = 0x5152_5354,
            Voltage = 0x6162,
            ElapsedMilliseconds = 0x7172_7374,
            ServerTimestamp = new WireWord(0x8000_FE7F),
            ErrorCode = 0x898A,
        };
        byte[] expectedStat = Bytes(
            "STAT"u8.ToArray(), new byte[] { 0, 0, 0, 53 },
            "STMs\x01\x02\x03"u8.ToArray(),
            new byte[]
            {
                1, 2, 3, 4, 0x11, 0x12, 0x13, 0x14,
                1, 2, 3, 4, 5, 6, 7, 8,
                0x22, 0x33, 0x25, 0x26, 0x27, 0x28,
                0x31, 0x32, 0x33, 0x34, 0x41, 0x42, 0x43, 0x44,
                0x51, 0x52, 0x53, 0x54, 0x61, 0x62,
                0x71, 0x72, 0x73, 0x74, 0x80, 0, 0xFE, 0x7F, 0x89, 0x8A,
            });
        AssertEncoded(ClientMessage.Stat(stat), expectedStat);

        AssertEncoded(ClientMessage.Dsco(7), "DSCO\0\0\0\x01\x07"u8.ToArray());
        AssertEncoded(ClientMessage.Resp("abc"u8), "RESP\0\0\0\u0003abc"u8.ToArray());
        AssertEncoded(ClientMessage.Meta("xy"u8), "META\0\0\0\x02xy"u8.ToArray());
        AssertEncoded(
            ClientMessage.Ir(new Ir(0x0102_0304, 5, 6, 0xA0B0_C0D0)),
            Bytes("IR  \0\0\0\x0A\x01\x02\x03\x04\x05\x06"u8.ToArray(), new byte[] { 0xA0, 0xB0, 0xC0, 0xD0 }));
        AssertEncoded(ClientMessage.SetdName("Box"u8), "SETD\0\0\0\x05\0Box\0"u8.ToArray());

        // Rejected messages leave the destination untouched
        SlimProtoError error = Unchanged<SlimProtoError>(ClientMessage.Dsco(1), 4097, 8);
        Assert.Equal(SlimProtoErrorKind.BufferTooSmall, error.Kind);
        Assert.Equal(9, error.Required);
        Assert.Equal(8, error.Available);
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Unchanged<SlimProtoError>(ClientMessage.Resp("12345"u8), 4, 16).Kind);
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Unchanged<SlimProtoError>(ClientMessage.Stat(stat), 52, 64).Kind);
        Assert.Equal(SlimProtoErrorKind.EmbeddedNul, Unchanged<SlimProtoError>(ClientMessage.SetdName("a\0b"u8), 4097, 32).Kind);

        // RESP stops one byte short of the header buffer
        byte[] large = Enumerable.Repeat((byte)0xAB, 4095).ToArray();
        Assert.Equal(4103, ClientMessage.Resp(large).EncodedLength(4096));
        Assert.Equal(
            SlimProtoErrorKind.FrameTooLarge,
            Unchanged<SlimProtoError>(ClientMessage.Resp(Enumerable.Repeat((byte)0xAB, 4096).ToArray()), 4105, 32).Kind);
    }

    /// <summary>
    /// Each known opcode needs the fixed part of its layout, the opcode is four bytes and the payload fits a frame
    /// </summary>
    [Fact]
    public void ServerLayoutMinimumLengths()
    {
        AssertMinimum("strm"u8.ToArray(), Array.Empty<byte>(), 1);
        AssertMinimum("strm"u8.ToArray(), "q"u8.ToArray(), 1);
        AssertMinimum("strm"u8.ToArray(), new byte[] { 0xFF }, 1);
        foreach (byte command in "tpau"u8)
            AssertMinimum("strm"u8.ToArray(), new byte[] { command }, 18);
        AssertMinimum("strm"u8.ToArray(), "s"u8.ToArray(), 24);
        AssertMinimum("cont"u8.ToArray(), Array.Empty<byte>(), 5);
        AssertMinimum("codc"u8.ToArray(), Array.Empty<byte>(), 5);
        AssertMinimum("aude"u8.ToArray(), Array.Empty<byte>(), 2);
        AssertMinimum("audg"u8.ToArray(), Array.Empty<byte>(), 18);
        AssertMinimum("setd"u8.ToArray(), Array.Empty<byte>(), 1);
        AssertMinimum("serv"u8.ToArray(), Array.Empty<byte>(), 4);
        Assert.Equal(ServerMessageKind.Unknown, ServerMessage.Decode("vers"u8, ReadOnlySpan<byte>.Empty).Kind);

        // The opcode is four bytes and the payload at most the frame limit less the opcode
        Assert.Throws<ArgumentException>(() => ServerMessage.Decode("abc"u8, ReadOnlySpan<byte>.Empty).Kind);
        Assert.Throws<ArgumentException>(() => ServerMessage.Decode("abcde"u8, ReadOnlySpan<byte>.Empty).Kind);
        Assert.Equal(ServerMessageKind.Unknown, ServerMessage.Decode("????"u8, new byte[4092]).Kind);
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Assert.Throws<SlimProtoError>(() => ServerMessage.Decode("????"u8, new byte[4093]).Kind).Kind);

        // A setd name query needs no terminator, a name does
        Assert.Equal(SetdKind.NameQuery, ServerMessage.Decode("setd"u8, new byte[] { 0 }).Setd.Kind);
        Assert.Equal(SetdKind.Name, ServerMessage.Decode("setd"u8, new byte[] { 0, 0 }).Setd.Kind);
        Assert.Equal(SlimProtoErrorKind.MissingTerminator, Assert.Throws<SlimProtoError>(() => ServerMessage.Decode("setd"u8, new byte[] { 0, 1 }).Kind).Kind);
        Assert.Equal(SetdKind.Other, ServerMessage.Decode("setd"u8, new byte[] { 1, 1 }).Setd.Kind);

        // A header shorter than the opcode latches its error
        ServerDecoder decoder = new ServerDecoder(64);
        Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(() => decoder.Feed(new byte[] { 0, 3, 1, 2, 3 }, out _, out _)).Kind);
        Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(decoder.Finish).Kind);

        // A frame shorter than its layout latches its error
        decoder = new ServerDecoder(64);
        Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(() => decoder.Feed(ServerFrame("aude"u8, new byte[] { 1 }), out _, out _)).Kind);
        Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(() => decoder.Feed(ReadOnlySpan<byte>.Empty, out _, out _)).Kind);
    }

    /// <summary>
    /// The typed views answer only for their own kind and command, and the setd and serv views read their variable parts
    /// </summary>
    [Fact]
    public void ServerViewsOfTheirOwnKind()
    {
        byte[] cont = new byte[] { 0, 0, 0, 1, 0 };
        byte[] syncGroup = Enumerable.Range(1, 10).Select(value => (byte)value).ToArray();
        ServerMessage message;

        // Every view of another kind is refused
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("cont"u8, cont).Strm.CommandByte);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("aude"u8, cont).Cont.LoopFlag);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("cont"u8, cont).Codc.Codec);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("cont"u8, cont).Aude.EnableDac);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("cont"u8, cont).Audg.Adjust);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("cont"u8, cont).Setd.Id);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("cont"u8, cont).Serv.ServerIp.Length);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("????"u8, cont).Cont.Metaint);

        // The strm arguments belong to their commands
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("strm"u8, "q"u8).Strm.Control.Value);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("strm"u8, "q"u8).Strm.Start.Autostart);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("strm"u8, Bytes("s"u8.ToArray(), new byte[23])).Strm.Control.Value);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("strm"u8, Bytes("t"u8.ToArray(), new byte[17])).Strm.Start.Autostart);
        foreach (byte command in "pau"u8)
        {
            byte[] payload = Bytes(new byte[] { command }, new byte[13], new byte[] { 9, 8, 7, 6 });
            Assert.Equal(new WireWord(0x09080706), ServerMessage.Decode("strm"u8, payload).Strm.Control.Value);
        }

        // A name query and another setting carry no name
        message = ServerMessage.Decode("setd"u8, new byte[] { 0 });
        Assert.Equal(0, message.Setd.Id);
        Assert.True(message.Setd.Data.IsEmpty);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("setd"u8, new byte[] { 0 }).Setd.Name.Length);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("setd"u8, new byte[] { 0 }).Setd.Trailing.Length);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("setd"u8, new byte[] { 4, 0 }).Setd.Name.Length);
        Assert.Throws<InvalidOperationException>(() => ServerMessage.Decode("setd"u8, new byte[] { 4, 0 }).Setd.Trailing.Length);
        message = ServerMessage.Decode("setd"u8, new byte[] { 0, 0 });
        Assert.True(message.Setd.Name.IsEmpty);
        Assert.True(message.Setd.Trailing.IsEmpty);

        // A serv sync group is exactly ten bytes after the address
        message = ServerMessage.Decode("serv"u8, Bytes(new byte[] { 1, 2, 3, 4 }, syncGroup));
        Assert.True(message.Serv.TryGetSyncGroup(out ReadOnlySpan<byte> group));
        Assert.True(group.SequenceEqual(syncGroup));
        message = ServerMessage.Decode("serv"u8, new byte[] { 1, 2, 3, 4 });
        Assert.False(message.Serv.TryGetSyncGroup(out group));
        Assert.True(group.IsEmpty);
        message = ServerMessage.Decode("serv"u8, Bytes(new byte[] { 1, 2, 3, 4 }, syncGroup, new byte[] { 11 }));
        Assert.False(message.Serv.TryGetSyncGroup(out _));
    }

    /// <summary>
    /// The sequence overload takes frames across segments, slices off what it consumed and latches its errors
    /// </summary>
    [Fact]
    public void ReceiveFromSequence()
    {
        byte[] first = ServerFrame("cont"u8, new byte[] { 0, 0, 0, 7, 1 });
        byte[] second = ServerFrame("aude"u8, new byte[] { 1, 0 });
        byte[] wire = Bytes(first, second);
        ServerDecoder decoder = new ServerDecoder(64);
        ReadOnlySequence<byte> buffer;

        // Two frames across three segments, split inside the first body and inside the second header
        buffer = Sequence(wire.AsSpan(0, 4).ToArray(), wire.AsSpan(4, first.Length - 4 + 1).ToArray(), wire.AsSpan(first.Length + 1).ToArray());
        Assert.True(decoder.Feed(ref buffer, out ServerMessage cont));
        Assert.Equal(ServerMessageKind.Cont, cont.Kind);
        Assert.Equal(7u, cont.Cont.Metaint);
        Assert.Equal(second.Length, buffer.Length);
        Assert.True(decoder.Feed(ref buffer, out ServerMessage aude));
        Assert.Equal(ServerMessageKind.Aude, aude.Kind);
        Assert.Equal(1, aude.Aude.EnableSpdif);
        Assert.True(buffer.IsEmpty);

        // An empty buffer completes nothing
        Assert.False(decoder.Feed(ref buffer, out ServerMessage none));
        Assert.Equal(default(ServerMessageKind), none.Kind);
        Assert.True(none.Payload.IsEmpty);
        decoder.Finish();

        // A partial frame is taken whole, and completes on the next buffer
        buffer = Sequence(first.AsSpan(0, 3).ToArray(), first.AsSpan(3, 2).ToArray());
        Assert.False(decoder.Feed(ref buffer, out _));
        Assert.True(buffer.IsEmpty);
        buffer = new ReadOnlySequence<byte>(first.AsSpan(5).ToArray());
        Assert.True(decoder.Feed(ref buffer, out ServerMessage completed));
        Assert.Equal(ServerMessageKind.Cont, completed.Kind);
        Assert.True(buffer.IsEmpty);

        // An error latches, and an empty buffer reports it
        ServerDecoder failing = new ServerDecoder(64);
        Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(() => FeedSequence(failing, new ReadOnlySequence<byte>(ServerFrame("aude"u8, new byte[] { 1 })))).Kind);
        Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(() => FeedSequence(failing, ReadOnlySequence<byte>.Empty)).Kind);
    }

    /// <summary>
    /// A wrong fixed-size client field is refused before anything is written, and the encoded length counts the header
    /// </summary>
    [Fact]
    public void ClientFixedFieldsAndEncodedLength()
    {
        Helo helo = new Helo
        {
            DeviceId = 12,
            Revision = 2,
            Mac = new byte[] { 1, 2, 3, 4, 5 },
            Uuid = new byte[16],
            WlanChannelList = 0,
            BytesReceived = 0,
            Language = "en"u8,
            Capabilities = ""u8,
        };
        Stat stat = new Stat
        {
            Event = "STM"u8,
            NumCrlf = 0,
            MasInitialized = 0,
            MasMode = 0,
            StreamBufferSize = 0,
            StreamBufferFullness = 0,
            BytesReceived = 0,
            SignalStrength = 0,
            Jiffies = 0,
            OutputBufferSize = 0,
            OutputBufferFullness = 0,
            ElapsedSeconds = 0,
            Voltage = 0,
            ElapsedMilliseconds = 0,
            ServerTimestamp = default,
            ErrorCode = 0,
        };

        Unchanged<ArgumentException>(ClientMessage.Helo(helo), 4097, 64);
        Unchanged<ArgumentException>(ClientMessage.Helo(helo with { Mac = new byte[6], Uuid = new byte[15] }), 4097, 64);
        Unchanged<ArgumentException>(ClientMessage.Helo(helo with { Mac = new byte[6], Language = "e"u8 }), 4097, 64);
        Unchanged<ArgumentException>(ClientMessage.Stat(stat), 4097, 64);
        Assert.Throws<ArgumentException>(() => ClientMessage.Stat(new Stat
        {
            Event = "STMs!"u8,
            NumCrlf = 0,
            MasInitialized = 0,
            MasMode = 0,
            StreamBufferSize = 0,
            StreamBufferFullness = 0,
            BytesReceived = 0,
            SignalStrength = 0,
            Jiffies = 0,
            OutputBufferSize = 0,
            OutputBufferFullness = 0,
            ElapsedSeconds = 0,
            Voltage = 0,
            ElapsedMilliseconds = 0,
            ServerTimestamp = default,
            ErrorCode = 0,
        }).EncodedLength(4097));

        // Frame sizes: the eight-byte header and the payload
        Assert.Equal(46, ClientMessage.Helo(helo with { Mac = new byte[6], Capabilities = ",x"u8 }).EncodedLength(4097));
        Assert.Equal(61, ClientMessage.Stat(stat with { Event = "STMt"u8 }).EncodedLength(4097));
        Assert.Equal(9, ClientMessage.Dsco(0).EncodedLength(1));
        Assert.Equal(8, ClientMessage.Resp(ReadOnlySpan<byte>.Empty).EncodedLength(0));
        Assert.Equal(11, ClientMessage.Meta("abc"u8).EncodedLength(3));
        Assert.Equal(18, ClientMessage.Ir(new Ir(1, 2, 3, 4)).EncodedLength(10));
        Assert.Equal(10, ClientMessage.SetdName(ReadOnlySpan<byte>.Empty).EncodedLength(2));
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Assert.Throws<SlimProtoError>(() => ClientMessage.Ir(new Ir(1, 2, 3, 4)).EncodedLength(9)).Kind);
        Assert.Equal(SlimProtoErrorKind.FrameTooLarge, Assert.Throws<SlimProtoError>(() => ClientMessage.SetdName("ab"u8).EncodedLength(3)).Kind);
        Assert.Equal(SlimProtoErrorKind.EmbeddedNul, Assert.Throws<SlimProtoError>(() => ClientMessage.SetdName("\0"u8).EncodedLength(4097)).Kind);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A server frame: big-endian length counting the opcode, the opcode, the payload
    /// </summary>
    /// <param name="opcode">The four bytes of the opcode</param>
    /// <param name="payload">The payload</param>
    /// <returns>The frame</returns>
    private static byte[] ServerFrame(ReadOnlySpan<byte> opcode, ReadOnlySpan<byte> payload)
    {
        byte[] frame = new byte[2 + 4 + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)(4 + payload.Length));
        opcode.CopyTo(frame.AsSpan(2));
        payload.CopyTo(frame.AsSpan(6));
        return frame;
    }

    /// <summary>
    /// Encodes <paramref name="message"/> into a buffer three bytes larger than the frame and checks the frame and that
    /// the tail stays untouched
    /// </summary>
    /// <param name="message">The message</param>
    /// <param name="expected">The frame expected</param>
    private static void AssertEncoded(ClientMessage message, byte[] expected)
    {
        FixedBufferWriter writer = new FixedBufferWriter(expected.Length + 3, 0xCC);
        Assert.Equal(expected.Length, message.Write(writer, 4097));
        Assert.Equal(expected.Length, writer.WrittenCount);
        Assert.Equal(expected, writer.Buffer.AsSpan(0, expected.Length).ToArray());
        Assert.Equal(new byte[] { 0xCC, 0xCC, 0xCC }, writer.Buffer.AsSpan(expected.Length).ToArray());
    }

    /// <summary>
    /// Checks that encoding <paramref name="message"/> fails and leaves the destination as it was
    /// </summary>
    /// <typeparam name="TException">The exception the encoding throws</typeparam>
    /// <param name="message">The message</param>
    /// <param name="maxPayload">The largest payload the encoder accepts</param>
    /// <param name="size">The size of the destination</param>
    /// <returns>The error of the encoding</returns>
    private static TException Unchanged<TException>(ClientMessage message, uint maxPayload, int size) where TException : Exception
    {
        FixedBufferWriter writer = new FixedBufferWriter(size, 0x5A);
        TException? error = null;
        try
        {
            message.Write(writer, maxPayload);
        }
        catch (TException caught)
        {
            error = caught;
        }
        Assert.NotNull(error);
        Assert.Equal(0, writer.WrittenCount);
        Assert.All(writer.Buffer, value => Assert.Equal(0x5A, value));
        return error;
    }

    /// <summary>
    /// Checks that a payload one byte shorter than <paramref name="minimum"/> is refused and one of that length decodes
    /// </summary>
    /// <param name="opcode">The four bytes of the opcode</param>
    /// <param name="prefix">The first bytes of the payload, such as a strm command</param>
    /// <param name="minimum">The shortest payload the opcode accepts</param>
    private static void AssertMinimum(byte[] opcode, byte[] prefix, int minimum)
    {
        byte[] payload = new byte[minimum];

        prefix.CopyTo(payload, 0);
        if (minimum > prefix.Length)
        {
            byte[] shorter = payload.AsSpan(0, minimum - 1).ToArray();
            Assert.Equal(SlimProtoErrorKind.InvalidLength, Assert.Throws<SlimProtoError>(() => ServerMessage.Decode(opcode, shorter).Kind).Kind);
        }
        ServerMessage.Decode(opcode, payload);
    }

    /// <summary>
    /// Feeds <paramref name="buffer"/> to <paramref name="decoder"/> through the sequence overload
    /// </summary>
    /// <param name="decoder">The decoder</param>
    /// <param name="buffer">The bytes received</param>
    /// <returns>Whether a message was completed</returns>
    private static bool FeedSequence(ServerDecoder decoder, ReadOnlySequence<byte> buffer)
    {
        return decoder.Feed(ref buffer, out _);
    }

    /// <summary>
    /// A sequence of one segment per part, in order
    /// </summary>
    /// <param name="parts">The bytes of each segment</param>
    /// <returns>The sequence</returns>
    private static ReadOnlySequence<byte> Sequence(params byte[][] parts)
    {
        BufferSegment first = new BufferSegment(parts[0], 0);
        BufferSegment last = first;

        for (int i = 1; i < parts.Length; i++)
            last = last.Append(parts[i]);
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    /// <summary>
    /// The concatenation of <paramref name="parts"/>
    /// </summary>
    /// <param name="parts">The byte arrays, in order</param>
    /// <returns>A new array with the bytes of every part</returns>
    private static byte[] Bytes(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

    #endregion

    #region Nested classes

    /// <summary>
    /// A writer over a fixed buffer that hands out whatever space is left, like a caller-owned frame buffer
    /// </summary>
    private sealed class FixedBufferWriter : IBufferWriter<byte>
    {
        /// <summary>
        /// Creates the buffer filled with <paramref name="fill"/>
        /// </summary>
        /// <param name="size">The size of the buffer</param>
        /// <param name="fill">The byte the buffer starts filled with</param>
        public FixedBufferWriter(int size, byte fill)
        {
            this.Buffer = Enumerable.Repeat(fill, size).ToArray();
        }

        /// <summary>
        /// Records <paramref name="count"/> more bytes written
        /// </summary>
        /// <param name="count">The bytes written</param>
        public void Advance(int count) => this.WrittenCount += count;

        /// <summary>
        /// The space left, whatever <paramref name="sizeHint"/> asks
        /// </summary>
        /// <param name="sizeHint">Ignored: the buffer does not grow</param>
        /// <returns>The space after the bytes written</returns>
        public Memory<byte> GetMemory(int sizeHint = 0) => this.Buffer.AsMemory(this.WrittenCount);

        /// <summary>
        /// The space left, whatever <paramref name="sizeHint"/> asks
        /// </summary>
        /// <param name="sizeHint">Ignored: the buffer does not grow</param>
        /// <returns>The space after the bytes written</returns>
        public Span<byte> GetSpan(int sizeHint = 0) => this.Buffer.AsSpan(this.WrittenCount);

        /// <summary>
        /// The buffer
        /// </summary>
        public byte[] Buffer { get; }

        /// <summary>
        /// The bytes written from the start of the buffer
        /// </summary>
        public int WrittenCount { get; private set; }
    }

    /// <summary>
    /// A segment of a sequence built in tests
    /// </summary>
    private sealed class BufferSegment : ReadOnlySequenceSegment<byte>
    {
        /// <summary>
        /// Creates the segment over <paramref name="bytes"/>
        /// </summary>
        /// <param name="bytes">The bytes of the segment</param>
        /// <param name="runningIndex">Bytes of the sequence before this segment</param>
        public BufferSegment(byte[] bytes, long runningIndex)
        {
            this.Memory = bytes;
            this.RunningIndex = runningIndex;
        }

        /// <summary>
        /// Links a new segment over <paramref name="bytes"/> after this one
        /// </summary>
        /// <param name="bytes">The bytes of the new segment</param>
        /// <returns>The new segment</returns>
        public BufferSegment Append(byte[] bytes)
        {
            BufferSegment next = new BufferSegment(bytes, this.RunningIndex + this.Memory.Length);

            this.Next = next;
            return next;
        }
    }

    #endregion
}
