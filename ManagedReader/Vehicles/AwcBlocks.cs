using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcBlocks( Stream bank, AwcDirectory.BlockLayout layout, bool bigEndian, byte[] key = null )
{
	internal readonly record struct Segment( long Offset, int Length, uint Samples, uint SkipSamples );
	const int ChannelHeaderBytes = 24;
	const int MaxProtectedBlockBytes = 8 * 1024 * 1024;
	byte[] decoded;
	long decodedOffset = -1;

	internal AwcDirectory.BlockLayout Layout => layout;

	internal static AwcBlocks TryOpen( Stream bank, AwcDirectory directory, byte[] key = null )
	{
		var layout = directory.ReadBlockLayout( bank );
		if ( layout is null ) return null;
		byte codec = layout.Channels[0].Codec;
		if ( codec is not (4 or 7) || Array.Exists( layout.Channels, channel => channel.Codec != codec ) ) return null;
		bool protectedPayload = (directory.Flags & 0x00080000) != 0;
		if ( protectedPayload && key?.Length != 16 ) return null;
		if ( protectedPayload && (layout.BlockSize > MaxProtectedBlockBytes || layout.BlockSize % 4 != 0) )
			throw new InvalidDataException( "Unsupported protected AWC block size." );
		return new( bank, layout, directory.BigEndian, protectedPayload ? (byte[])key.Clone() : null );
	}

	internal async ValueTask<int> ReadAsync( Segment segment, int offset, Memory<byte> destination, CancellationToken cancellationToken = default )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( offset );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( offset, segment.Length );
		int count = Math.Min( destination.Length, segment.Length - offset );
		if ( count == 0 ) return 0;
		if ( key is not null )
		{
			long position = segment.Offset + offset;
			long block = (position - layout.Data.Offset) / layout.BlockSize;
			long blockOffset = layout.Data.Offset + block * layout.BlockSize;
			var bytes = await ReadProtectedBlockAsync( blockOffset, cancellationToken ).ConfigureAwait( false );
			bytes.Slice( (int)(position - blockOffset), count ).CopyTo( destination );
			return count;
		}
		bank.Position = segment.Offset + offset;
		await bank.ReadExactlyAsync( destination[..count], cancellationToken ).ConfigureAwait( false );
		return count;
	}

	internal async ValueTask<Segment[]> ReadBlockAsync( uint block, CancellationToken cancellationToken = default )
	{
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual( block, layout.BlockCount );
		if ( block > (uint)layout.Data.Length / layout.BlockSize ) throw InvalidBlock( block );
		long relativeOffset = (long)block * layout.BlockSize;
		long blockBytes = Math.Min( layout.Data.Length - relativeOffset, layout.BlockSize );
		int tableBytes = layout.Channels.Length * ChannelHeaderBytes;
		if ( tableBytes > blockBytes ) throw InvalidBlock( block );

		long offset = layout.Data.Offset + relativeOffset;
		if ( key is not null )
		{
			var bytes = await ReadProtectedBlockAsync( offset, cancellationToken ).ConfigureAwait( false );
			return Parse( block, bytes.Span[..tableBytes], offset, blockBytes );
		}
		var headers = new byte[tableBytes];
		bank.Position = offset;
		await bank.ReadExactlyAsync( headers, cancellationToken ).ConfigureAwait( false );
		return Parse( block, headers, offset, blockBytes );
	}

	async ValueTask<ReadOnlyMemory<byte>> ReadProtectedBlockAsync( long offset, CancellationToken cancellationToken )
	{
		cancellationToken.ThrowIfCancellationRequested();
		int length = (int)Math.Min( layout.BlockSize, layout.Data.Offset + (long)layout.Data.Length - offset );
		if ( length < 16 || length % 4 != 0 ) throw new InvalidDataException( "Invalid protected AWC block length." );
		decoded ??= new byte[Math.Min( (int)layout.BlockSize, layout.Data.Length )];
		var bytes = decoded.AsMemory( 0, length );
		if ( decodedOffset != offset )
		{
			decodedOffset = -1;
			bank.Position = offset;
			await bank.ReadExactlyAsync( bytes, cancellationToken ).ConfigureAwait( false );
			GranularWaveBank.DecryptContainer( bytes.Span, key, cancellationToken );
			decodedOffset = offset;
		}
		return bytes;
	}

	Segment[] Parse( uint block, ReadOnlySpan<byte> headers, long offset, long blockBytes )
	{
		long data = headers.Length;
		for ( int i = 0; i < headers.Length; i += ChannelHeaderBytes )
			data += 4L * ReadWord( headers[(i + 4)..] );
		data = Align( data, 2048 );
		if ( data > blockBytes ) throw InvalidBlock( block );

		var segments = new Segment[layout.Channels.Length];
		for ( int i = 0; i < segments.Length; i++ )
		{
			var row = headers[(i * ChannelHeaderBytes)..];
			long length = layout.Channels[i].Codec == 4 ? 2048L * ReadWord( row[4..] ) : ReadWord( row[20..] );
			if ( length > blockBytes - data ) throw InvalidBlock( block );
			segments[i] = new( offset + data, (int)length, ReadWord( row[12..] ), ReadWord( row[8..] ) );
			data += Align( length, 16 );
		}
		return segments;
	}

	uint ReadWord( ReadOnlySpan<byte> source )
		=> bigEndian ? BinaryPrimitives.ReadUInt32BigEndian( source ) : BinaryPrimitives.ReadUInt32LittleEndian( source );

	static long Align( long bytes, int alignment ) => (bytes + alignment - 1) & -alignment;
	static InvalidDataException InvalidBlock( uint block ) => new( $"Invalid AWC audio block {block}." );
}
