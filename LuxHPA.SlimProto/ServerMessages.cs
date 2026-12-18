// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;

namespace LuxHPA.SlimProto;

// Server messages are views over the payload bytes: the decoder checks each layout once, and the
// views read their fields at fixed big-endian offsets. Values keep their wire meaning: codec and
// transition fields are the raw bytes the music server sent.

/// <summary>
/// A four-byte server word whose meaning depends on the message. Writing <see cref="Value"/> back
/// big-endian reproduces the bytes as received, so the word can be echoed unchanged, as in
/// <see cref="Stat.ServerTimestamp"/>.
/// </summary>
/// <param name="Value">The four bytes read as a big-endian unsigned integer</param>
public readonly record struct WireWord(uint Value);

/// <summary>
/// Codec selection sent in <c>strm s</c> and <c>codc</c>, as ASCII-coded bytes
/// </summary>
/// <param name="Format">Codec identifier, such as <c>'p'</c> for PCM or <c>'f'</c> for FLAC</param>
/// <param name="PcmSampleSize">PCM sample size code</param>
/// <param name="PcmSampleRate">PCM sample rate code</param>
/// <param name="PcmChannels">PCM channel count code</param>
/// <param name="PcmEndianness">PCM endianness code</param>
public readonly record struct CodecHint(byte Format, byte PcmSampleSize, byte PcmSampleRate, byte PcmChannels, byte PcmEndianness)
{
    /// <summary>
    /// Length of the codec selection on the wire
    /// </summary>
    internal const int Size = 5;

    /// <summary>
    /// Reads the five codec bytes at the start of <paramref name="bytes"/>
    /// </summary>
    /// <param name="bytes">The bytes of the codec selection</param>
    /// <returns>The codec selection</returns>
    internal static CodecHint Read(ReadOnlySpan<byte> bytes) => new CodecHint(bytes[0], bytes[1], bytes[2], bytes[3], bytes[4]);
}

/// <summary>
/// The message an opcode identifies
/// </summary>
public enum ServerMessageKind
{
    /// <summary>
    /// <c>strm</c>: stream control
    /// </summary>
    Strm,

    /// <summary>
    /// <c>cont</c>: continue a stream
    /// </summary>
    Cont,

    /// <summary>
    /// <c>codc</c>: codec parameters
    /// </summary>
    Codc,

    /// <summary>
    /// <c>aude</c>: output enables
    /// </summary>
    Aude,

    /// <summary>
    /// <c>audg</c>: output gain
    /// </summary>
    Audg,

    /// <summary>
    /// <c>setd</c>: player setting
    /// </summary>
    Setd,

    /// <summary>
    /// <c>serv</c>: music server switch
    /// </summary>
    Serv,

    /// <summary>
    /// Any other opcode
    /// </summary>
    Unknown,
}

/// <summary>
/// A decoded server message: the opcode, the payload, and a typed view for the known opcodes.
/// It borrows the bytes it was decoded from; a message returned by <see cref="ServerDecoder"/>
/// stays valid until the next call on that decoder.
/// </summary>
public readonly ref struct ServerMessage
{
    #region Constants

    /// <summary>
    /// <c>strm</c> read as a big-endian integer
    /// </summary>
    private const uint StrmOpcode = 0x7374_726D;

    /// <summary>
    /// <c>cont</c> read as a big-endian integer
    /// </summary>
    private const uint ContOpcode = 0x636F_6E74;

    /// <summary>
    /// <c>codc</c> read as a big-endian integer
    /// </summary>
    private const uint CodcOpcode = 0x636F_6463;

    /// <summary>
    /// <c>aude</c> read as a big-endian integer
    /// </summary>
    private const uint AudeOpcode = 0x6175_6465;

    /// <summary>
    /// <c>audg</c> read as a big-endian integer
    /// </summary>
    private const uint AudgOpcode = 0x6175_6467;

    /// <summary>
    /// <c>setd</c> read as a big-endian integer
    /// </summary>
    private const uint SetdOpcode = 0x7365_7464;

    /// <summary>
    /// <c>serv</c> read as a big-endian integer
    /// </summary>
    private const uint ServOpcode = 0x7365_7276;

    /// <summary>
    /// The error of a typed view asked of a message of another kind
    /// </summary>
    private const string WrongKindMessage = "the message is of a different kind";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates a message over the bytes it was decoded from
    /// </summary>
    /// <param name="kind">The message the opcode identifies</param>
    /// <param name="opcode">The four opcode bytes</param>
    /// <param name="payload">The bytes after the opcode</param>
    private ServerMessage(ServerMessageKind kind, ReadOnlySpan<byte> opcode, ReadOnlySpan<byte> payload)
    {
        this.Kind = kind;
        this.Opcode = opcode;
        this.Payload = payload;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Decodes one complete server frame body, split into opcode and payload. Unknown opcodes and
    /// <c>strm</c> commands decode to their unknown kinds.
    /// </summary>
    /// <param name="opcode">The four opcode bytes</param>
    /// <param name="payload">The bytes after the opcode</param>
    /// <returns>A message that borrows <paramref name="opcode"/> and <paramref name="payload"/></returns>
    /// <exception cref="SlimProtoError">
    /// <see cref="SlimProtoErrorKind.FrameTooLarge"/> when the frame exceeds
    /// <see cref="SlimProtoLimits.MaxServerFrame"/>, <see cref="SlimProtoErrorKind.InvalidLength"/> when the
    /// payload is shorter than its layout, <see cref="SlimProtoErrorKind.MissingTerminator"/> when a
    /// <c>setd</c> player name has no NUL
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="opcode"/> is not four bytes long</exception>
    public static ServerMessage Decode(ReadOnlySpan<byte> opcode, ReadOnlySpan<byte> payload)
    {
        ServerMessageKind kind;
        int minimum;

        if (opcode.Length != 4)
            throw new ArgumentException("an opcode is four bytes long", nameof(opcode));

        if (payload.Length > SlimProtoLimits.MaxServerFrame - 4)
            throw new SlimProtoError(SlimProtoErrorKind.FrameTooLarge);

        // Each known opcode needs the fixed part of its layout; the rest is variable or trailing
        switch (BinaryPrimitives.ReadUInt32BigEndian(opcode))
        {
            case StrmOpcode:
                kind = ServerMessageKind.Strm;
                minimum = Strm.MinimumLength(payload);
                break;
            case ContOpcode:
                kind = ServerMessageKind.Cont;
                minimum = Cont.FixedLength;
                break;
            case CodcOpcode:
                kind = ServerMessageKind.Codc;
                minimum = CodecHint.Size;
                break;
            case AudeOpcode:
                kind = ServerMessageKind.Aude;
                minimum = Aude.FixedLength;
                break;
            case AudgOpcode:
                kind = ServerMessageKind.Audg;
                minimum = Audg.FixedLength;
                break;
            case SetdOpcode:
                kind = ServerMessageKind.Setd;
                minimum = 1;
                break;
            case ServOpcode:
                kind = ServerMessageKind.Serv;
                minimum = Serv.FixedLength;
                break;
            default:
                kind = ServerMessageKind.Unknown;
                minimum = 0;
                break;
        }
        if (payload.Length < minimum)
            throw new SlimProtoError(SlimProtoErrorKind.InvalidLength);

        // A name set by the music server must end with a NUL; an empty setting 0 is a name query
        if (kind == ServerMessageKind.Setd && payload[0] == 0 && payload.Length > 1 && !payload.Slice(1).Contains((byte)0))
            throw new SlimProtoError(SlimProtoErrorKind.MissingTerminator);

        return new ServerMessage(kind, opcode, payload);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The message the opcode identifies
    /// </summary>
    public ServerMessageKind Kind { get; }

    /// <summary>
    /// The four opcode bytes
    /// </summary>
    public ReadOnlySpan<byte> Opcode { get; }

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    public ReadOnlySpan<byte> Payload { get; }

    /// <summary>
    /// The <c>strm</c> view; only for <see cref="ServerMessageKind.Strm"/>
    /// </summary>
    public Strm Strm => this.Kind == ServerMessageKind.Strm ? new Strm(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    /// <summary>
    /// The <c>cont</c> view; only for <see cref="ServerMessageKind.Cont"/>
    /// </summary>
    public Cont Cont => this.Kind == ServerMessageKind.Cont ? new Cont(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    /// <summary>
    /// The <c>codc</c> view; only for <see cref="ServerMessageKind.Codc"/>
    /// </summary>
    public Codc Codc => this.Kind == ServerMessageKind.Codc ? new Codc(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    /// <summary>
    /// The <c>aude</c> view; only for <see cref="ServerMessageKind.Aude"/>
    /// </summary>
    public Aude Aude => this.Kind == ServerMessageKind.Aude ? new Aude(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    /// <summary>
    /// The <c>audg</c> view; only for <see cref="ServerMessageKind.Audg"/>
    /// </summary>
    public Audg Audg => this.Kind == ServerMessageKind.Audg ? new Audg(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    /// <summary>
    /// The <c>setd</c> view; only for <see cref="ServerMessageKind.Setd"/>
    /// </summary>
    public Setd Setd => this.Kind == ServerMessageKind.Setd ? new Setd(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    /// <summary>
    /// The <c>serv</c> view; only for <see cref="ServerMessageKind.Serv"/>
    /// </summary>
    public Serv Serv => this.Kind == ServerMessageKind.Serv ? new Serv(this.Payload) : throw new InvalidOperationException(WrongKindMessage);

    #endregion
}

/// <summary>
/// The <c>strm</c> command a message carries
/// </summary>
public enum StrmCommand
{
    /// <summary>
    /// <c>q</c>: stop and close the stream
    /// </summary>
    Quit,

    /// <summary>
    /// <c>f</c>: flush buffered audio
    /// </summary>
    Flush,

    /// <summary>
    /// <c>t</c>: status request
    /// </summary>
    Time,

    /// <summary>
    /// <c>p</c>: pause, optionally for an interval
    /// </summary>
    Pause,

    /// <summary>
    /// <c>a</c>: skip ahead by an interval
    /// </summary>
    Skip,

    /// <summary>
    /// <c>u</c>: resume, optionally at a given time
    /// </summary>
    Resume,

    /// <summary>
    /// <c>s</c>: start a stream
    /// </summary>
    Start,

    /// <summary>
    /// Any other command byte
    /// </summary>
    Unknown,
}

/// <summary>
/// A <c>strm</c> message: a command byte and its arguments
/// </summary>
public readonly ref struct Strm
{
    #region Fields

    /// <summary>
    /// The payload, command byte included
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over a <c>strm</c> payload
    /// </summary>
    /// <param name="payload">The payload, command byte included</param>
    internal Strm(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Bytes the command and its fixed arguments need, by the command byte at the start of the payload
    /// </summary>
    /// <param name="payload">The payload, command byte included</param>
    /// <returns>The minimum payload length</returns>
    internal static int MinimumLength(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
            return 1;

        switch (payload[0])
        {
            case (byte)'t':
            case (byte)'p':
            case (byte)'a':
            case (byte)'u':
                return 1 + StrmControl.FixedLength;
            case (byte)'s':
                return 1 + StrmStart.FixedLength;
            default:
                return 1;
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The command byte as received
    /// </summary>
    public byte CommandByte => this._payload[0];

    /// <summary>
    /// The command the byte identifies
    /// </summary>
    public StrmCommand Command => this._payload[0] switch
    {
        (byte)'q' => StrmCommand.Quit,
        (byte)'f' => StrmCommand.Flush,
        (byte)'t' => StrmCommand.Time,
        (byte)'p' => StrmCommand.Pause,
        (byte)'a' => StrmCommand.Skip,
        (byte)'u' => StrmCommand.Resume,
        (byte)'s' => StrmCommand.Start,
        _ => StrmCommand.Unknown,
    };

    /// <summary>
    /// The bytes after the command byte: what <see cref="StrmCommand.Quit"/>, <see cref="StrmCommand.Flush"/>
    /// and <see cref="StrmCommand.Unknown"/> commands carry
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._payload.Slice(1);

    /// <summary>
    /// The argument of <see cref="StrmCommand.Time"/>, <see cref="StrmCommand.Pause"/>,
    /// <see cref="StrmCommand.Skip"/> and <see cref="StrmCommand.Resume"/>
    /// </summary>
    public StrmControl Control
    {
        get
        {
            StrmCommand command = this.Command;

            if (command != StrmCommand.Time && command != StrmCommand.Pause && command != StrmCommand.Skip && command != StrmCommand.Resume)
                throw new InvalidOperationException("the strm command carries no control value");

            return new StrmControl(this._payload.Slice(1));
        }
    }

    /// <summary>
    /// The stream to start; only for <see cref="StrmCommand.Start"/>
    /// </summary>
    public StrmStart Start
    {
        get
        {
            if (this.Command != StrmCommand.Start)
                throw new InvalidOperationException("the strm command is not a stream start");

            return new StrmStart(this._payload.Slice(1));
        }
    }

    #endregion
}

/// <summary>
/// The argument of the <c>strm</c> commands that carry one value in the replay gain slot
/// </summary>
public readonly ref struct StrmControl
{
    #region Constants

    /// <summary>
    /// Unused prefix and value
    /// </summary>
    internal const int FixedLength = 17;

    #endregion

    #region Fields

    /// <summary>
    /// The bytes after the command byte
    /// </summary>
    private readonly ReadOnlySpan<byte> _body;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the command byte
    /// </summary>
    /// <param name="body">The bytes after the command byte</param>
    internal StrmControl(ReadOnlySpan<byte> body)
    {
        this._body = body;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The thirteen bytes between the command and the value
    /// </summary>
    public ReadOnlySpan<byte> UnusedPrefix => this._body.Slice(0, 13);

    /// <summary>
    /// The command's argument: the timestamp to echo for <c>t</c>, the interval in milliseconds for
    /// <c>p</c> and <c>a</c>, the jiffies to start at for <c>u</c>
    /// </summary>
    public WireWord Value => new WireWord(BinaryPrimitives.ReadUInt32BigEndian(this._body.Slice(13)));

    /// <summary>
    /// Bytes after the value
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._body.Slice(FixedLength);

    #endregion
}

/// <summary>
/// The argument of <c>strm s</c>: start a new stream
/// </summary>
public readonly ref struct StrmStart
{
    #region Constants

    /// <summary>
    /// Every field before the request
    /// </summary>
    internal const int FixedLength = 23;

    #endregion

    #region Fields

    /// <summary>
    /// The bytes after the command byte
    /// </summary>
    private readonly ReadOnlySpan<byte> _body;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the command byte
    /// </summary>
    /// <param name="body">The bytes after the command byte</param>
    internal StrmStart(ReadOnlySpan<byte> body)
    {
        this._body = body;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Autostart mode, as an ASCII digit
    /// </summary>
    public byte Autostart => this._body[0];

    /// <summary>
    /// Codec of the stream
    /// </summary>
    public CodecHint Codec => CodecHint.Read(this._body.Slice(1));

    /// <summary>
    /// Stream buffer threshold, in KiB, before playback may start
    /// </summary>
    public byte Threshold => this._body[6];

    /// <summary>
    /// S/PDIF output mode
    /// </summary>
    public byte SpdifEnable => this._body[7];

    /// <summary>
    /// Transition (crossfade) duration, in seconds
    /// </summary>
    public byte TransitionPeriod => this._body[8];

    /// <summary>
    /// Transition type, as an ASCII digit
    /// </summary>
    public byte TransitionType => this._body[9];

    /// <summary>
    /// Stream flags; bits 0 and 1 together request polarity inversion
    /// </summary>
    public byte Flags => this._body[10];

    /// <summary>
    /// Output buffer threshold before playback starts; squeezelite-R2 reads it in hundredths of a second
    /// </summary>
    public byte OutputThreshold => this._body[11];

    /// <summary>
    /// Sync slaves field
    /// </summary>
    public byte Slaves => this._body[12];

    /// <summary>
    /// Replay gain in 16.16 fixed point
    /// </summary>
    public WireWord ReplayGain => new WireWord(BinaryPrimitives.ReadUInt32BigEndian(this._body.Slice(13)));

    /// <summary>
    /// Port of the stream source
    /// </summary>
    public ushort ServerPort => BinaryPrimitives.ReadUInt16BigEndian(this._body.Slice(17));

    /// <summary>
    /// The four address bytes of the stream source; all zeros means the music server of the control connection
    /// </summary>
    public ReadOnlySpan<byte> ServerIp => this._body.Slice(19, FixedLength - 19);

    /// <summary>
    /// HTTP request to send to the stream source
    /// </summary>
    public ReadOnlySpan<byte> Request => this._body.Slice(FixedLength);

    #endregion
}

/// <summary>
/// <c>cont</c>: continue a stream whose header the music server has parsed
/// </summary>
public readonly ref struct Cont
{
    #region Constants

    /// <summary>
    /// Metadata interval and loop flag
    /// </summary>
    internal const int FixedLength = 5;

    #endregion

    #region Fields

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the opcode
    /// </summary>
    /// <param name="payload">The bytes after the opcode</param>
    internal Cont(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Properties

    /// <summary>
    /// ICY metadata interval, in bytes
    /// </summary>
    public uint Metaint => BinaryPrimitives.ReadUInt32BigEndian(this._payload);

    /// <summary>
    /// Loop flag; squeezelite-R2 ignores it
    /// </summary>
    public byte LoopFlag => this._payload[4];

    /// <summary>
    /// Bytes after the loop flag
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._payload.Slice(FixedLength);

    #endregion
}

/// <summary>
/// <c>codc</c>: codec parameters for a stream whose header the music server has parsed
/// </summary>
public readonly ref struct Codc
{
    #region Fields

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the opcode
    /// </summary>
    /// <param name="payload">The bytes after the opcode</param>
    internal Codc(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Codec of the stream
    /// </summary>
    public CodecHint Codec => CodecHint.Read(this._payload);

    /// <summary>
    /// Bytes after the codec parameters
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._payload.Slice(CodecHint.Size);

    #endregion
}

/// <summary>
/// <c>aude</c>: enable or disable the audio outputs
/// </summary>
public readonly ref struct Aude
{
    #region Constants

    /// <summary>
    /// The two enable flags
    /// </summary>
    internal const int FixedLength = 2;

    #endregion

    #region Fields

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the opcode
    /// </summary>
    /// <param name="payload">The bytes after the opcode</param>
    internal Aude(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Properties

    /// <summary>
    /// S/PDIF output enable flag
    /// </summary>
    public byte EnableSpdif => this._payload[0];

    /// <summary>
    /// DAC output enable flag
    /// </summary>
    public byte EnableDac => this._payload[1];

    /// <summary>
    /// Bytes after the flags
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._payload.Slice(FixedLength);

    #endregion
}

/// <summary>
/// <c>audg</c>: set the output gain
/// </summary>
public readonly ref struct Audg
{
    #region Constants

    /// <summary>
    /// Legacy gains, adjust and preamp flags, and gains
    /// </summary>
    internal const int FixedLength = 18;

    #endregion

    #region Fields

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the opcode
    /// </summary>
    /// <param name="payload">The bytes after the opcode</param>
    internal Audg(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Legacy left gain; squeezelite-R2 ignores it
    /// </summary>
    public uint OldGainLeft => BinaryPrimitives.ReadUInt32BigEndian(this._payload);

    /// <summary>
    /// Legacy right gain; squeezelite-R2 ignores it
    /// </summary>
    public uint OldGainRight => BinaryPrimitives.ReadUInt32BigEndian(this._payload.Slice(4));

    /// <summary>
    /// When zero, the player plays at unity gain
    /// </summary>
    public byte Adjust => this._payload[8];

    /// <summary>
    /// Preamp level; squeezelite-R2 ignores it
    /// </summary>
    public byte Preamp => this._payload[9];

    /// <summary>
    /// Left gain in 16.16 fixed point
    /// </summary>
    public uint GainLeft => BinaryPrimitives.ReadUInt32BigEndian(this._payload.Slice(10));

    /// <summary>
    /// Right gain in 16.16 fixed point
    /// </summary>
    public uint GainRight => BinaryPrimitives.ReadUInt32BigEndian(this._payload.Slice(14));

    /// <summary>
    /// Bytes after the gains
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._payload.Slice(FixedLength);

    #endregion
}

/// <summary>
/// What a <c>setd</c> message asks
/// </summary>
public enum SetdKind
{
    /// <summary>
    /// Setting 0 with no data: the music server asks for the player name
    /// </summary>
    NameQuery,

    /// <summary>
    /// Setting 0 with data: the music server sets the player name
    /// </summary>
    Name,

    /// <summary>
    /// Any other setting
    /// </summary>
    Other,
}

/// <summary>
/// <c>setd</c>: query or change a player setting
/// </summary>
public readonly ref struct Setd
{
    #region Fields

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the opcode
    /// </summary>
    /// <param name="payload">The bytes after the opcode</param>
    internal Setd(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Properties

    /// <summary>
    /// What the message asks
    /// </summary>
    public SetdKind Kind
    {
        get
        {
            if (this._payload[0] != 0)
                return SetdKind.Other;

            if (this._payload.Length == 1)
                return SetdKind.NameQuery;

            return SetdKind.Name;
        }
    }

    /// <summary>
    /// Setting identifier
    /// </summary>
    public byte Id => this._payload[0];

    /// <summary>
    /// The setting data: everything after the identifier
    /// </summary>
    public ReadOnlySpan<byte> Data => this._payload.Slice(1);

    /// <summary>
    /// The player name without its NUL terminator; only for <see cref="SetdKind.Name"/>
    /// </summary>
    public ReadOnlySpan<byte> Name
    {
        get
        {
            if (this.Kind != SetdKind.Name)
                throw new InvalidOperationException("the setd message carries no player name");

            return this._payload.Slice(1, this._payload.Slice(1).IndexOf((byte)0));
        }
    }

    /// <summary>
    /// Bytes after the name terminator; only for <see cref="SetdKind.Name"/>
    /// </summary>
    public ReadOnlySpan<byte> Trailing
    {
        get
        {
            if (this.Kind != SetdKind.Name)
                throw new InvalidOperationException("the setd message carries no player name");

            return this._payload.Slice(this._payload.Slice(1).IndexOf((byte)0) + 2);
        }
    }

    #endregion
}

/// <summary>
/// <c>serv</c>: switch to another music server
/// </summary>
public readonly ref struct Serv
{
    #region Constants

    /// <summary>
    /// The music server address
    /// </summary>
    internal const int FixedLength = 4;

    /// <summary>
    /// Length of a sync group identifier
    /// </summary>
    private const int SyncGroupLength = 10;

    #endregion

    #region Fields

    /// <summary>
    /// The bytes after the opcode
    /// </summary>
    private readonly ReadOnlySpan<byte> _payload;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the view over the bytes after the opcode
    /// </summary>
    /// <param name="payload">The bytes after the opcode</param>
    internal Serv(ReadOnlySpan<byte> payload)
    {
        this._payload = payload;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The sync group identifier, present when exactly ten bytes follow the address
    /// </summary>
    /// <param name="syncGroup">The ten identifier bytes, or empty when absent</param>
    /// <returns>Whether the message carries a sync group</returns>
    public bool TryGetSyncGroup(out ReadOnlySpan<byte> syncGroup)
    {
        syncGroup = this.Trailing.Length == SyncGroupLength ? this.Trailing : default;
        return !syncGroup.IsEmpty;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The four address bytes of the new music server
    /// </summary>
    public ReadOnlySpan<byte> ServerIp => this._payload.Slice(0, FixedLength);

    /// <summary>
    /// Bytes after the address
    /// </summary>
    public ReadOnlySpan<byte> Trailing => this._payload.Slice(FixedLength);

    #endregion
}
