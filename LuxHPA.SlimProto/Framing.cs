// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;

namespace LuxHPA.SlimProto;

/// <summary>
/// Reassembles server frames from arbitrarily split input. A server frame is a big-endian 16-bit
/// length, a four-byte opcode and the payload; the length counts the opcode.
/// </summary>
/// <remarks>
/// The body buffer is allocated once, in the constructor, and every decoded message borrows it
/// until the next call. After an error every call throws that error again: the decoder does not
/// resynchronize within a byte stream, so a new connection takes a new decoder.
/// </remarks>
public sealed class ServerDecoder
{
    #region Fields

    /// <summary>
    /// Opcode and payload of the frame being received, sized to the receive limit
    /// </summary>
    private readonly byte[] _body;

    /// <summary>
    /// The length field as accumulated so far
    /// </summary>
    private int _header;

    /// <summary>
    /// How many of the two bytes of the length field have arrived
    /// </summary>
    private int _headerUsed;

    /// <summary>
    /// The body length announced by the header, or -1 until the header is complete
    /// </summary>
    private int _expected = -1;

    /// <summary>
    /// How many bytes of the body have arrived
    /// </summary>
    private int _bodyUsed;

    /// <summary>
    /// Whether the last call completed a frame, which the next call discards
    /// </summary>
    private bool _ready;

    /// <summary>
    /// The error that stopped decoding, reported again by every later call
    /// </summary>
    private SlimProtoErrorKind? _failure;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates a decoder that accepts frame bodies of at most <paramref name="maxFrame"/> bytes, opcode included
    /// </summary>
    /// <param name="maxFrame">Largest frame body, from 4 to <see cref="SlimProtoLimits.MaxServerFrame"/></param>
    /// <exception cref="SlimProtoError"><see cref="SlimProtoErrorKind.InvalidReceiveLimit"/> when the limit is out of range</exception>
    public ServerDecoder(int maxFrame)
    {
        if (maxFrame < 4 || maxFrame > SlimProtoLimits.MaxServerFrame)
            throw new SlimProtoError(SlimProtoErrorKind.InvalidReceiveLimit);

        this._body = new byte[maxFrame];
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Consumes input up to the end of the next complete frame. Bytes past that frame are left
    /// unconsumed for the next call.
    /// </summary>
    /// <param name="input">Bytes read from the connection</param>
    /// <param name="consumed">Bytes taken from <paramref name="input"/></param>
    /// <param name="message">The completed message, valid until the next call on this decoder</param>
    /// <returns>Whether a message was completed</returns>
    /// <exception cref="SlimProtoError">
    /// The frame is shorter than its opcode, longer than the receive limit, or rejected by
    /// <see cref="ServerMessage.Decode"/>; or an earlier error is latched
    /// </exception>
    public bool Feed(scoped ReadOnlySpan<byte> input, out int consumed, out ServerMessage message)
    {
        int count;

        message = default;
        consumed = 0;
        if (this._failure.HasValue)
            throw new SlimProtoError(this._failure.Value);

        if (this._ready)
        {
            this._header = 0;
            this._headerUsed = 0;
            this._expected = -1;
            this._bodyUsed = 0;
            this._ready = false;
        }

        while (this._headerUsed < 2 && consumed < input.Length)
        {
            this._header = (this._header << 8) | input[consumed++];
            this._headerUsed++;
        }
        if (this._headerUsed < 2)
            return false;

        if (this._expected < 0)
        {
            if (this._header < 4)
            {
                this._failure = SlimProtoErrorKind.InvalidLength;
                throw new SlimProtoError(SlimProtoErrorKind.InvalidLength);
            }

            if (this._header > this._body.Length)
            {
                this._failure = SlimProtoErrorKind.FrameTooLarge;
                throw new SlimProtoError(SlimProtoErrorKind.FrameTooLarge);
            }

            this._expected = this._header;
        }

        count = Math.Min(this._expected - this._bodyUsed, input.Length - consumed);
        input.Slice(consumed, count).CopyTo(this._body.AsSpan(this._bodyUsed));
        this._bodyUsed += count;
        consumed += count;
        if (this._bodyUsed != this._expected)
            return false;

        try
        {
            message = ServerMessage.Decode(this._body.AsSpan(0, 4), this._body.AsSpan(4, this._expected - 4));
        }
        catch (SlimProtoError error)
        {
            this._failure = error.Kind;
            throw;
        }
        this._ready = true;
        return true;
    }

    /// <summary>
    /// Consumes input from a <c>PipeReader</c> buffer up to the end of the next complete frame,
    /// slicing the consumed bytes off <paramref name="buffer"/>. The caller advances the reader to
    /// the new start of <paramref name="buffer"/> once it has handled the message.
    /// </summary>
    /// <param name="buffer">Bytes read from the connection; on return, the bytes not consumed</param>
    /// <param name="message">The completed message, valid until the next call on this decoder</param>
    /// <returns>Whether a message was completed</returns>
    /// <exception cref="SlimProtoError">As for <see cref="Feed(ReadOnlySpan{byte}, out int, out ServerMessage)"/></exception>
    public bool Feed(ref ReadOnlySequence<byte> buffer, out ServerMessage message)
    {
        long offset;

        // Empty input still reports a latched error and discards the last completed frame
        if (buffer.IsEmpty)
            return this.Feed(default, out _, out message);

        offset = 0;
        foreach (ReadOnlyMemory<byte> segment in buffer)
        {
            bool complete = this.Feed(segment.Span, out int consumed, out message);
            offset += consumed;
            if (complete)
            {
                buffer = buffer.Slice(offset);
                return true;
            }
        }

        // Every segment was taken into the partial frame
        buffer = buffer.Slice(buffer.End);
        message = default;
        return false;
    }

    /// <summary>
    /// Reports end of stream, which is valid only between frames
    /// </summary>
    /// <exception cref="SlimProtoError">
    /// <see cref="SlimProtoErrorKind.Truncated"/>, latched, when the stream ended within a frame;
    /// or an earlier error is latched
    /// </exception>
    public void Finish()
    {
        if (this._failure.HasValue)
            throw new SlimProtoError(this._failure.Value);

        if (!this._ready && this._headerUsed != 0)
        {
            this._failure = SlimProtoErrorKind.Truncated;
            throw new SlimProtoError(SlimProtoErrorKind.Truncated);
        }
    }

    #endregion
}
