// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxHPA.SlimProto;

/// <summary>
/// Size limits of the SlimProto wire format, as squeezelite-R2 applies them
/// </summary>
public static class SlimProtoLimits
{
    /// <summary>
    /// Largest server frame body accepted, including the four-byte opcode
    /// </summary>
    public const int MaxServerFrame = 4096;

    /// <summary>
    /// Size of the buffer squeezelite-R2 uses for HTTP headers and metadata, which bounds
    /// <c>RESP</c> and <c>META</c> payloads. The <c>strm</c> request string is bounded by
    /// <see cref="MaxServerFrame"/>, which leaves it shorter than this buffer.
    /// </summary>
    public const int MaxHeader = 4096;
}

/// <summary>
/// Why a SlimProto frame could not be decoded or encoded
/// </summary>
public enum SlimProtoErrorKind
{
    /// <summary>
    /// The receive limit given to <see cref="ServerDecoder"/> is outside 4 to <see cref="SlimProtoLimits.MaxServerFrame"/>
    /// </summary>
    InvalidReceiveLimit,

    /// <summary>
    /// A length field, or the bytes present, do not match the message layout
    /// </summary>
    InvalidLength,

    /// <summary>
    /// A message exceeds the configured limit or a protocol limit
    /// </summary>
    FrameTooLarge,

    /// <summary>
    /// The stream ended in the middle of a frame
    /// </summary>
    Truncated,

    /// <summary>
    /// A player name has no NUL terminator
    /// </summary>
    MissingTerminator,

    /// <summary>
    /// A name to be NUL-terminated by the encoder already contains a NUL byte
    /// </summary>
    EmbeddedNul,

    /// <summary>
    /// The output buffer cannot hold the encoded frame
    /// </summary>
    BufferTooSmall,

    /// <summary>
    /// An encoded length does not fit its integer representation
    /// </summary>
    LengthOverflow,
}

/// <summary>
/// A failure of the SlimProto decoders and encoders
/// </summary>
public sealed class SlimProtoError : Exception
{
    #region Constructor

    /// <summary>
    /// Creates the error of any kind but <see cref="SlimProtoErrorKind.BufferTooSmall"/>, which carries its sizes
    /// </summary>
    /// <param name="kind">Why the frame was rejected</param>
    internal SlimProtoError(SlimProtoErrorKind kind)
        : base(kind switch
        {
            SlimProtoErrorKind.InvalidReceiveLimit => $"receive limit must be between 4 and {SlimProtoLimits.MaxServerFrame}",
            SlimProtoErrorKind.InvalidLength => "message has an invalid length",
            SlimProtoErrorKind.FrameTooLarge => "message exceeds its configured or wire limit",
            SlimProtoErrorKind.Truncated => "connection ended within a frame",
            SlimProtoErrorKind.MissingTerminator => "player name has no NUL terminator",
            SlimProtoErrorKind.EmbeddedNul => "unterminated name input contains a NUL byte",
            SlimProtoErrorKind.LengthOverflow => "encoded length exceeds its representation",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        })
    {
        this.Kind = kind;
    }

    /// <summary>
    /// Creates the error of an output buffer shorter than the frame
    /// </summary>
    /// <param name="required">Bytes the frame needs</param>
    /// <param name="available">Bytes the output buffer has</param>
    internal SlimProtoError(int required, int available)
        : base($"output needs {required} bytes, but has {available}")
    {
        this.Kind = SlimProtoErrorKind.BufferTooSmall;
        this.Required = required;
        this.Available = available;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Why the frame was rejected
    /// </summary>
    public SlimProtoErrorKind Kind { get; }

    /// <summary>
    /// Bytes the frame needs; set for <see cref="SlimProtoErrorKind.BufferTooSmall"/>
    /// </summary>
    public int Required { get; }

    /// <summary>
    /// Bytes the output buffer has; set for <see cref="SlimProtoErrorKind.BufferTooSmall"/>
    /// </summary>
    public int Available { get; }

    #endregion
}
