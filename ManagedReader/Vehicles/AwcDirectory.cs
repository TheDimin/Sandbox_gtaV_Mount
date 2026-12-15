using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcDirectory
{
	internal readonly record struct Chunk( byte Type, int Offset, int Length );
	internal readonly record struct Track( uint Id, Chunk[] Chunks );
	internal readonly record struct WaveFormat( uint Samples, int LoopPoint, ushort SampleRate, short Headroom,
		ushort LoopBegin, ushort LoopEnd, ushort PlayEnd, byte PlayBegin, byte Codec, uint? Peak );
	internal readonly record struct Marker( uint Name, uint Value, uint SampleOffset, uint Flags );
	internal readonly record struct Channel( uint Id, uint Samples, short Headroom, ushort SampleRate, byte Codec, byte Configuration, short LoopField );
	internal sealed record BlockLayout( uint BlockCount, uint BlockSize, Chunk Data, Channel[] Channels );

	internal uint Flags { get; }
	internal bool BigEndian { get; }
	internal Track[] Tracks { get; }

	internal WaveFormat? ReadWaveFormat( Stream bank, Track track )
	{
		var chunk = Array.Find( track.Chunks, entry => entry.Type == 0xfa );
		if ( chunk.Length < 20 ) return null;
		Span<byte> row = stackalloc byte[24];
		bank.Position = chunk.Offset;
		int count = Math.Min( row.Length, chunk.Length );
		bank.ReadExactly( row[..count] );
		return new( ReadWord( row, BigEndian ), unchecked((int)ReadWord( row[4..], BigEndian )), ReadHalfWord( row[8..] ),
			unchecked((short)ReadHalfWord( row[10..] )), ReadHalfWord( row[12..] ), ReadHalfWord( row[14..] ),
			ReadHalfWord( row[16..] ), row[18], row[19], count == row.Length ? ReadWord( row[20..], BigEndian ) : null );
	}

	internal async ValueTask<Marker[]> ReadMarkersAsync( Stream bank, Track track, CancellationToken token = default )
	{
		const int markerBytes = 16;
		var chunk = Array.Find( track.Chunks, entry => entry.Type == 0xbd );
		if ( chunk.Length == 0 ) return [];
		if ( chunk.Length % markerBytes != 0 )
			throw new InvalidDataException( $"AWC track {track.Id:x8} has an incomplete marker row." );

		var markers = new Marker[chunk.Length / markerBytes];
		var buffer = new byte[Math.Min( chunk.Length, 8192 )];
		bank.Position = chunk.Offset;
		for ( int offset = 0; offset < markers.Length; )
		{
			token.ThrowIfCancellationRequested();
			int count = Math.Min( markers.Length - offset, buffer.Length / markerBytes );
			await bank.ReadExactlyAsync( buffer.AsMemory( 0, count * markerBytes ), token ).ConfigureAwait( false );
			for ( int i = 0; i < count; i++ )
			{
				var row = buffer.AsSpan( i * markerBytes, markerBytes );
				markers[offset + i] = new( ReadWord( row, BigEndian ), ReadWord( row[4..], BigEndian ),
					ReadWord( row[8..], BigEndian ), ReadWord( row[12..], BigEndian ) );
			}
			offset += count;
		}
		return markers;
	}

	internal async ValueTask<AwcMidiSequence> ReadMidiAsync( Stream bank, Track track, CancellationToken token = default )
	{
		var chunk = Array.Find( track.Chunks, entry => entry.Type == 0x68 );
		if ( chunk.Length == 0 ) return null;
		if ( chunk.Length > 4 * 1024 * 1024 ) throw new InvalidDataException( "The AWC MIDI chunk exceeds the supported size." );
		var bytes = new byte[chunk.Length];
		bank.Position = chunk.Offset;
		await bank.ReadExactlyAsync( bytes, token ).ConfigureAwait( false );
		return AwcMidiSequence.Read( bytes );
	}

	internal BlockLayout ReadBlockLayout( Stream bank )
	{
		if ( Tracks.Length == 0 || Tracks[0].Id != 0 ) return null;
		var format = Array.Find( Tracks[0].Chunks, chunk => chunk.Type == 0x48 );
		var data = Array.Find( Tracks[0].Chunks, chunk => chunk.Type == 0x55 );
		if ( format.Length < 12 || data.Length == 0 )
			throw new InvalidDataException( "AWC block format or payload is missing." );

		Span<byte> row = stackalloc byte[16];
		bank.Position = format.Offset;
		bank.ReadExactly( row[..12] );
		uint blocks = ReadWord( row, BigEndian );
		uint blockSize = ReadWord( row[4..], BigEndian );
		uint channelCount = ReadWord( row[8..], BigEndian );
		if ( channelCount == 0 || channelCount > (format.Length - 12) / row.Length || blocks == 0 || blockSize == 0 )
			throw new InvalidDataException( "Invalid AWC block format." );

		var channels = new Channel[channelCount];
		for ( int i = 0; i < channels.Length; i++ )
		{
			bank.ReadExactly( row );
			channels[i] = new( ReadWord( row, BigEndian ), ReadWord( row[4..], BigEndian ),
				(short)ReadHalfWord( row[8..] ), ReadHalfWord( row[10..] ), row[12], row[13], (short)ReadHalfWord( row[14..] ) );
		}
		return new( blocks, blockSize, data, channels );
	}

	ushort ReadHalfWord( ReadOnlySpan<byte> source )
		=> BigEndian ? BinaryPrimitives.ReadUInt16BigEndian( source ) : BinaryPrimitives.ReadUInt16LittleEndian( source );

	AwcDirectory( uint flags, bool bigEndian, Track[] tracks )
	{
		Flags = flags;
		BigEndian = bigEndian;
		Tracks = tracks;
	}

	internal static AwcDirectory Read( Stream bank )
	{
		bank.Position = 0;
		Span<byte> header = stackalloc byte[16];
		bank.ReadExactly( header );
		bool bigEndian = header[..4].SequenceEqual( "TADA"u8 );
		if ( !bigEndian && !header[..4].SequenceEqual( "ADAT"u8 ) )
			throw new InvalidDataException( "Invalid AWC signature." );

		uint flags = ReadWord( header[4..], bigEndian );
		long count = ReadWord( header[8..], bigEndian );
		long table = header.Length;
		if ( (flags & 0x00010000) != 0 ) table += 2 * count;
		if ( (flags & 0x00200000) != 0 ) table += 4 + 4 * count;
		long descriptors = table + 4 * count;
		if ( count > Array.MaxLength || descriptors > bank.Length )
			throw new InvalidDataException( "The AWC track table extends past the bank." );

		bank.Position = table;
		var tracks = new Track[(int)count];
		long chunkCount = 0;
		for ( int i = 0; i < tracks.Length; i++ )
		{
			bank.ReadExactly( header[..4] );
			uint field = ReadWord( header, bigEndian );
			int chunks = (int)(field >> 29);
			chunkCount += chunks;
			tracks[i] = new( field & 0x1fffffff, chunks == 0 ? [] : new Chunk[chunks] );
		}
		if ( chunkCount > (bank.Length - descriptors) / 8 )
			throw new InvalidDataException( "The AWC chunk table extends past the bank." );

		foreach ( var track in tracks )
		{
			for ( int i = 0; i < track.Chunks.Length; i++ )
			{
				bank.ReadExactly( header[..8] );
				ulong field = bigEndian ? BinaryPrimitives.ReadUInt64BigEndian( header ) : BinaryPrimitives.ReadUInt64LittleEndian( header );
				int offset = (int)(field & 0xfffffff);
				int length = (int)((field >> 28) & 0xfffffff);
				if ( (long)offset + length > bank.Length )
					throw new InvalidDataException( $"AWC track {track.Id:x8} has a chunk outside the bank." );
				track.Chunks[i] = new( (byte)(field >> 56), offset, length );
			}
		}
		return new( flags, bigEndian, tracks );
	}

	static uint ReadWord( ReadOnlySpan<byte> source, bool bigEndian )
		=> bigEndian ? BinaryPrimitives.ReadUInt32BigEndian( source ) : BinaryPrimitives.ReadUInt32LittleEndian( source );
}
