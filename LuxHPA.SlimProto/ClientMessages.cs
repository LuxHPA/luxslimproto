// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Buffers.Binary;

namespace LuxHPA.SlimProto;

/// <summary>
/// <c>HELO</c>: the player's introduction, sent on connect. Every field is written as given.
/// </summary>
public readonly ref struct Helo
{
    /// <summary>
    /// Device type identifier
    /// </summary>
    public required byte DeviceId { get; init; }

    /// <summary>
    /// Firmware revision
    /// </summary>
    public required byte Revision { get; init; }

    /// <summary>
    /// Player MAC address, six bytes
    /// </summary>
    public required ReadOnlySpan<byte> Mac { get; init; }

    /// <summary>
    /// Player UUID, sixteen bytes
    /// </summary>
    public required ReadOnlySpan<byte> Uuid { get; init; }

    /// <summary>
    /// WLAN channel list; in squeezelite-R2, bit 14 marks a reconnect
    /// </summary>
    public required ushort WlanChannelList { get; init; }

    /// <summary>
    /// Stream bytes received so far
    /// </summary>
    public required ulong BytesReceived { get; init; }

    /// <summary>
    /// Language code, two bytes
    /// </summary>
    public required ReadOnlySpan<byte> Language { get; init; }

    /// <summary>
    /// Comma-separated capability string
    /// </summary>
    public required ReadOnlySpan<byte> Capabilities { get; init; }
}

/// <summary>
/// <c>STAT</c>: a player status report. Every field is written as given.
/// </summary>
public readonly ref struct Stat
{
    /// <summary>
    /// Event code, four bytes, such as <c>STMt</c> or <c>STMs</c>
    /// </summary>
    public required ReadOnlySpan<byte> Event { get; init; }

    /// <summary>
    /// CRLF count; squeezelite-R2 sends zero
    /// </summary>
    public required byte NumCrlf { get; init; }

    /// <summary>
    /// MAS initialization flag; squeezelite-R2 sends zero, LuxDSP one
    /// </summary>
    public required byte MasInitialized { get; init; }

    /// <summary>
    /// MAS mode; squeezelite-R2 sends zero
    /// </summary>
    public required byte MasMode { get; init; }

    /// <summary>
    /// Stream buffer size, in bytes
    /// </summary>
    public required uint StreamBufferSize { get; init; }

    /// <summary>
    /// Bytes in the stream buffer
    /// </summary>
    public required uint StreamBufferFullness { get; init; }

    /// <summary>
    /// Stream bytes received so far
    /// </summary>
    public required ulong BytesReceived { get; init; }

    /// <summary>
    /// Wireless signal strength
    /// </summary>
    public required ushort SignalStrength { get; init; }

    /// <summary>
    /// Player clock, in milliseconds
    /// </summary>
    public required uint Jiffies { get; init; }

    /// <summary>
    /// Output buffer size
    /// </summary>
    public required uint OutputBufferSize { get; init; }

    /// <summary>
    /// Output buffer fill level
    /// </summary>
    public required uint OutputBufferFullness { get; init; }

    /// <summary>
    /// Playback position, in seconds
    /// </summary>
    public required uint ElapsedSeconds { get; init; }

    /// <summary>
    /// Supply voltage
    /// </summary>
    public required ushort Voltage { get; init; }

    /// <summary>
    /// Playback position, in milliseconds
    /// </summary>
    public required uint ElapsedMilliseconds { get; init; }

    /// <summary>
    /// Value echoed from the music server's <c>strm t</c>
    /// </summary>
    public required WireWord ServerTimestamp { get; init; }

    /// <summary>
    /// Error code
    /// </summary>
    public required ushort ErrorCode { get; init; }
}

/// <summary>
/// <c>IR</c>: an infrared remote code
/// </summary>
/// <param name="Jiffies">Player clock when the code was received, in milliseconds</param>
/// <param name="Format">Code format; the music server ignores it</param>
/// <param name="Bits">Code length in bits; the music server ignores it</param>
/// <param name="Code">The IR code</param>
public readonly record struct Ir(uint Jiffies, byte Format, byte Bits, uint Code);

/// <summary>
/// A client message to encode. A client frame is a four-byte opcode, a big-endian 32-bit payload
/// length and the payload.
/// </summary>
public readonly ref struct ClientMessage
{
    #region Constants

    /// <summary>
    /// Opcode and payload length that precede every payload
    /// </summary>
    private const int HeaderLength = 8;

    #endregion

    #region Fields

    /// <summary>
    /// Which message this is; only the fields that message uses are set
    /// </summary>
    private readonly Opcode _opcode;

    /// <summary>
    /// The HELO introduction
    /// </summary>
    private readonly Helo _helo;

    /// <summary>
    /// The STAT report
    /// </summary>
    private readonly Stat _stat;

    /// <summary>
    /// The IR code
    /// </summary>
    private readonly Ir _ir;

    /// <summary>
    /// The DSCO reason
    /// </summary>
    private readonly byte _code;

    /// <summary>
    /// The RESP or META data, or the SETD player name
    /// </summary>
    private readonly ReadOnlySpan<byte> _data;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates a message that sets only the fields its opcode uses
    /// </summary>
    /// <param name="opcode">Which message this is</param>
    /// <param name="helo">The HELO introduction</param>
    /// <param name="stat">The STAT report</param>
    /// <param name="ir">The IR code</param>
    /// <param name="code">The DSCO reason</param>
    /// <param name="data">The RESP or META data, or the SETD player name</param>
    private ClientMessage(Opcode opcode, Helo helo = default, Stat stat = default, Ir ir = default, byte code = 0, ReadOnlySpan<byte> data = default)
    {
        this._opcode = opcode;
        this._helo = helo;
        this._stat = stat;
        this._ir = ir;
        this._code = code;
        this._data = data;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// <c>HELO</c>: introduction
    /// </summary>
    /// <param name="helo">The introduction</param>
    /// <returns>The message</returns>
    public static ClientMessage Helo(Helo helo) => new ClientMessage(Opcode.Helo, helo: helo);

    /// <summary>
    /// <c>STAT</c>: status report
    /// </summary>
    /// <param name="stat">The report</param>
    /// <returns>The message</returns>
    public static ClientMessage Stat(Stat stat) => new ClientMessage(Opcode.Stat, stat: stat);

    /// <summary>
    /// <c>DSCO</c>: the stream connection closed
    /// </summary>
    /// <param name="reason">Disconnect reason code</param>
    /// <returns>The message</returns>
    public static ClientMessage Dsco(byte reason) => new ClientMessage(Opcode.Dsco, code: reason);

    /// <summary>
    /// <c>RESP</c>: the HTTP response header of the stream
    /// </summary>
    /// <param name="header">The header bytes, shorter than <see cref="SlimProtoLimits.MaxHeader"/></param>
    /// <returns>The message</returns>
    public static ClientMessage Resp(ReadOnlySpan<byte> header) => new ClientMessage(Opcode.Resp, data: header);

    /// <summary>
    /// <c>META</c>: ICY metadata from the stream
    /// </summary>
    /// <param name="metadata">The metadata bytes, shorter than <see cref="SlimProtoLimits.MaxHeader"/></param>
    /// <returns>The message</returns>
    public static ClientMessage Meta(ReadOnlySpan<byte> metadata) => new ClientMessage(Opcode.Meta, data: metadata);

    /// <summary>
    /// <c>IR</c>: infrared remote code
    /// </summary>
    /// <param name="ir">The code</param>
    /// <returns>The message</returns>
    public static ClientMessage Ir(Ir ir) => new ClientMessage(Opcode.Ir, ir: ir);

    /// <summary>
    /// <c>SETD</c> setting 0: the player name, without a terminator. The encoder appends one NUL.
    /// </summary>
    /// <param name="name">The player name</param>
    /// <returns>The message</returns>
    public static ClientMessage SetdName(ReadOnlySpan<byte> name) => new ClientMessage(Opcode.SetdName, data: name);

    /// <summary>
    /// Size of the encoded frame, opcode and length field included. Validates the message as
    /// <see cref="Write"/> does.
    /// </summary>
    /// <param name="maxPayload">Largest payload accepted</param>
    /// <returns>The frame size in bytes</returns>
    /// <exception cref="SlimProtoError">The message is invalid or too large</exception>
    public int EncodedLength(uint maxPayload) => HeaderLength + (int)this.PayloadLength(maxPayload);

    /// <summary>
    /// Encodes the frame into <paramref name="writer"/>. The payload may be at most
    /// <paramref name="maxPayload"/> bytes, and <c>RESP</c>/<c>META</c> payloads shorter than
    /// <see cref="SlimProtoLimits.MaxHeader"/>. On error nothing is written or advanced.
    /// </summary>
    /// <param name="writer">Destination of the frame</param>
    /// <param name="maxPayload">Largest payload accepted</param>
    /// <returns>The frame size in bytes</returns>
    /// <exception cref="SlimProtoError">
    /// The message is invalid or too large, or the writer returns a span shorter than the frame
    /// (<see cref="SlimProtoErrorKind.BufferTooSmall"/>)
    /// </exception>
    /// <exception cref="ArgumentException">A fixed-size field has the wrong length</exception>
    public int Write(IBufferWriter<byte> writer, uint maxPayload)
    {
        uint length = this.PayloadLength(maxPayload);
        int total = HeaderLength + (int)length;
        Span<byte> frame = writer.GetSpan(total);
        Span<byte> payload;

        if (frame.Length < total)
            throw new SlimProtoError(total, frame.Length);

        ReadOnlySpan<byte> opcode = this._opcode switch
        {
            Opcode.Helo => "HELO"u8,
            Opcode.Stat => "STAT"u8,
            Opcode.Dsco => "DSCO"u8,
            Opcode.Resp => "RESP"u8,
            Opcode.Meta => "META"u8,
            Opcode.Ir => "IR  "u8,
            _ => "SETD"u8,
        };
        opcode.CopyTo(frame);
        BinaryPrimitives.WriteUInt32BigEndian(frame.Slice(4), length);
        payload = frame.Slice(HeaderLength, (int)length);
        switch (this._opcode)
        {
            case Opcode.Helo:
                payload[0] = this._helo.DeviceId;
                payload[1] = this._helo.Revision;
                this._helo.Mac.CopyTo(payload.Slice(2));
                this._helo.Uuid.CopyTo(payload.Slice(8));
                BinaryPrimitives.WriteUInt16BigEndian(payload.Slice(24), this._helo.WlanChannelList);
                BinaryPrimitives.WriteUInt64BigEndian(payload.Slice(26), this._helo.BytesReceived);
                this._helo.Language.CopyTo(payload.Slice(34));
                this._helo.Capabilities.CopyTo(payload.Slice(36));
                break;
            case Opcode.Stat:
                this._stat.Event.CopyTo(payload);
                payload[4] = this._stat.NumCrlf;
                payload[5] = this._stat.MasInitialized;
                payload[6] = this._stat.MasMode;
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(7), this._stat.StreamBufferSize);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(11), this._stat.StreamBufferFullness);
                BinaryPrimitives.WriteUInt64BigEndian(payload.Slice(15), this._stat.BytesReceived);
                BinaryPrimitives.WriteUInt16BigEndian(payload.Slice(23), this._stat.SignalStrength);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(25), this._stat.Jiffies);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(29), this._stat.OutputBufferSize);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(33), this._stat.OutputBufferFullness);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(37), this._stat.ElapsedSeconds);
                BinaryPrimitives.WriteUInt16BigEndian(payload.Slice(41), this._stat.Voltage);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(43), this._stat.ElapsedMilliseconds);
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(47), this._stat.ServerTimestamp.Value);
                BinaryPrimitives.WriteUInt16BigEndian(payload.Slice(51), this._stat.ErrorCode);
                break;
            case Opcode.Dsco:
                payload[0] = this._code;
                break;
            case Opcode.Resp:
            case Opcode.Meta:
                this._data.CopyTo(payload);
                break;
            case Opcode.Ir:
                BinaryPrimitives.WriteUInt32BigEndian(payload, this._ir.Jiffies);
                payload[4] = this._ir.Format;
                payload[5] = this._ir.Bits;
                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(6), this._ir.Code);
                break;
            case Opcode.SetdName:
                // Setting 0, the name, and its terminator
                payload[0] = 0;
                this._data.CopyTo(payload.Slice(1));
                payload[payload.Length - 1] = 0;
                break;
        }
        writer.Advance(total);
        return total;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Validates the message and returns its payload length. Fixed-size fields are checked here,
    /// before anything is written, so a wrong length never produces a partial frame.
    /// </summary>
    /// <param name="maxPayload">Largest payload accepted</param>
    /// <returns>The payload length in bytes</returns>
    private uint PayloadLength(uint maxPayload)
    {
        long length;

        switch (this._opcode)
        {
            case Opcode.Helo:
                if (this._helo.Mac.Length != 6 || this._helo.Uuid.Length != 16 || this._helo.Language.Length != 2)
                    throw new ArgumentException("HELO needs a six-byte MAC, a sixteen-byte UUID and a two-byte language");

                length = 36L + this._helo.Capabilities.Length;
                break;
            case Opcode.Stat:
                if (this._stat.Event.Length != 4)
                    throw new ArgumentException("a STAT event code is four bytes long");

                length = 53;
                break;
            case Opcode.Dsco:
                length = 1;
                break;
            case Opcode.Resp:
            case Opcode.Meta:
                // squeezelite-R2 keeps a NUL after the data in its header buffer
                if (this._data.Length > SlimProtoLimits.MaxHeader - 1)
                    throw new SlimProtoError(SlimProtoErrorKind.FrameTooLarge);

                length = this._data.Length;
                break;
            case Opcode.Ir:
                length = 10;
                break;
            default:
                if (this._data.Contains((byte)0))
                    throw new SlimProtoError(SlimProtoErrorKind.EmbeddedNul);

                length = 2L + this._data.Length;
                break;
        }
        if (length > maxPayload)
            throw new SlimProtoError(SlimProtoErrorKind.FrameTooLarge);

        // The whole frame must be addressable as one span
        if (length > int.MaxValue - HeaderLength)
            throw new SlimProtoError(SlimProtoErrorKind.LengthOverflow);

        return (uint)length;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The client messages; SETD carries only the player name
    /// </summary>
    private enum Opcode
    {
        /// <summary>
        /// HELO
        /// </summary>
        Helo,

        /// <summary>
        /// STAT
        /// </summary>
        Stat,

        /// <summary>
        /// DSCO
        /// </summary>
        Dsco,

        /// <summary>
        /// RESP
        /// </summary>
        Resp,

        /// <summary>
        /// META
        /// </summary>
        Meta,

        /// <summary>
        /// IR
        /// </summary>
        Ir,

        /// <summary>
        /// SETD setting 0, the player name
        /// </summary>
        SetdName,
    }

    #endregion
}
