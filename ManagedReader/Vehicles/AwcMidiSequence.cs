using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class AwcMidiSequence( ushort format, ushort division, AwcMidiSequence.Event[][] tracks )
{
	internal readonly record struct Event( long Tick, byte Status, byte MetaType, ReadOnlyMemory<byte> Data );
	internal readonly record struct ScheduledEvent( long Frame, Event Message );
	internal ushort Format { get; } = format;
	internal Event[][] Tracks { get; } = tracks;

	internal static AwcMidiSequence Read( ReadOnlyMemory<byte> bytes )
	{
		var input = bytes;
		var id = Take( ref input, 4 );
		if ( !id.Span.SequenceEqual( "MThd"u8 ) ) throw InvalidMidi();
		var header = Take( ref input, ReadLength( ref input ) ).Span;
		if ( header.Length < 6 ) throw InvalidMidi();
		ushort format = BinaryPrimitives.ReadUInt16BigEndian( header );
		ushort count = BinaryPrimitives.ReadUInt16BigEndian( header[2..] );
		ushort division = BinaryPrimitives.ReadUInt16BigEndian( header[4..] );
		if ( format > 2 || count == 0 || (format == 0 && count != 1) || division == 0 || count > input.Length / 8 ) throw InvalidMidi();
		var tracks = new Event[count][];
		int track = 0;
		while ( !input.IsEmpty )
		{
			id = Take( ref input, 4 );
			var data = Take( ref input, ReadLength( ref input ) );
			if ( !id.Span.SequenceEqual( "MTrk"u8 ) ) continue;
			if ( track == tracks.Length ) throw InvalidMidi();
			tracks[track++] = ReadTrack( data );
		}
		if ( track != tracks.Length ) throw InvalidMidi();
		return new( format, division, tracks );
	}

	static Event[] ReadTrack( ReadOnlyMemory<byte> input )
	{
		byte running = 0;
		long tick = 0;
		var events = new List<Event>();
		while ( !input.IsEmpty )
		{
			tick += ReadVariable( ref input );
			if ( input.IsEmpty ) throw InvalidMidi();
			byte status = input.Span[0];
			if ( status < 0x80 )
				status = running != 0 ? running : throw InvalidMidi();
			else
				input = input[1..];
			if ( status < 0xf0 )
			{
				running = status;
				var data = Take( ref input, (status & 0xe0) == 0xc0 ? 1 : 2 );
				foreach ( byte value in data.Span )
					if ( value >= 0x80 ) throw InvalidMidi();
				events.Add( new( tick, status, 0, data ) );
				continue;
			}

			running = 0;
			if ( status is not (0xff or 0xf0 or 0xf7) ) throw InvalidMidi();
			byte meta = status == 0xff ? Take( ref input, 1 ).Span[0] : (byte)0;
			var payload = Take( ref input, ReadVariable( ref input ) );
			events.Add( new( tick, status, meta, payload ) );
			if ( status == 0xff && meta == 0x2f )
			{
				if ( !payload.IsEmpty || !input.IsEmpty ) throw InvalidMidi();
				return events.ToArray();
			}
		}
		throw InvalidMidi();
	}

	internal ScheduledEvent[] Schedule( int sampleRate, int sequence = 0, float playbackRate = 1f )
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( sampleRate );
		if ( !float.IsFinite( playbackRate ) || playbackRate <= 0f )
			throw new ArgumentOutOfRangeException( nameof(playbackRate) );
		IEnumerable<Event> messages = Format == 2 ? Tracks[sequence] : Tracks.SelectMany( track => track ).OrderBy( message => message.Tick );
		bool smpte = (division & 0x8000) != 0;
		int fps = -(sbyte)(division >> 8);
		int ticksPerFrame = division & 255;
		if ( smpte && (fps is not (24 or 25 or 29 or 30) || ticksPerFrame == 0) ) throw InvalidMidi();
		long denominator = smpte ? (fps == 29 ? 30_000L : fps) * ticksPerFrame : division * 1_000_000L;
		int step = smpte ? fps == 29 ? 1001 : 1 : 500_000;
		long tick = 0;
		Int128 numerator = 0;
		var result = new List<ScheduledEvent>();
		foreach ( var message in messages )
		{
			numerator += (Int128)(message.Tick - tick) * step * sampleRate;
			tick = message.Tick;
			long frame = playbackRate == 1f
				? checked((long)(numerator / denominator))
				: checked((long)((double)numerator / (denominator * (double)playbackRate)));
			result.Add( new( frame, message ) );
			if ( !smpte && message is { Status: 0xff, MetaType: 0x51 } )
			{
				var data = message.Data.Span;
				if ( data.Length != 3 ) throw InvalidMidi();
				step = (data[0] << 16) | (data[1] << 8) | data[2];
				if ( step == 0 ) throw InvalidMidi();
			}
		}
		return result.ToArray();
	}

	static int ReadLength( ref ReadOnlyMemory<byte> input )
	{
		uint length = BinaryPrimitives.ReadUInt32BigEndian( Take( ref input, 4 ).Span );
		return length <= int.MaxValue ? (int)length : throw InvalidMidi();
	}

	static int ReadVariable( ref ReadOnlyMemory<byte> input )
	{
		int result = 0;
		for ( int i = 0; i < 4; i++ )
		{
			byte value = Take( ref input, 1 ).Span[0];
			result = (result << 7) | (value & 0x7f);
			if ( value < 0x80 ) return result;
		}
		throw InvalidMidi();
	}

	static ReadOnlyMemory<byte> Take( ref ReadOnlyMemory<byte> input, int length )
	{
		if ( length > input.Length ) throw InvalidMidi();
		var prefix = input[..length];
		input = input[length..];
		return prefix;
	}

	static InvalidDataException InvalidMidi() => new( "Invalid Standard MIDI file in AWC." );
}
