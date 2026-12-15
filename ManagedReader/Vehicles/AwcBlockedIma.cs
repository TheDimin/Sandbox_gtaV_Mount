using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcBlockedIma( AwcBlocks blocks, AwcBlockSeekTable seekTable )
{
	const int WindowFrames = 4096;
	readonly byte[] packet = new byte[AwcIma.BlockBytes];
	byte[] interleaveBuffer;
	AwcBlocks.Segment[] segments;
	int loadedBlock = -1;
	long loadedPacket = -1;
	internal AwcDirectory.Channel[] Channels => blocks.Layout.Channels;
	internal uint FrameCount
	{
		get
		{
			uint end = 0;
			foreach ( var channel in Channels ) end = Math.Max( end, channel.Samples );
			return end;
		}
	}

	internal ValueTask<int> ReadInterleavedAsync( uint firstFrame, Memory<byte> destination, CancellationToken token = default )
		=> ReadInterleavedAsync( firstFrame, destination, null, token );

	internal uint GetFrameCount( int[] channelOrder )
	{
		if ( channelOrder is null ) return FrameCount;
		uint end = 0;
		foreach ( int channel in channelOrder ) end = Math.Max( end, Channels[channel].Samples );
		return end;
	}

	internal async ValueTask<int> ReadInterleavedAsync( uint firstFrame, Memory<byte> destination, int[] channelOrder, CancellationToken token )
	{
		int channels = channelOrder?.Length ?? Channels.Length;
		int frameBytes = channels * sizeof(short);
		uint end = GetFrameCount( channelOrder );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( firstFrame, end );
		int count = (int)Math.Min( end - firstFrame, destination.Length / frameBytes );
		if ( count == 0 ) return 0;

		var mono = interleaveBuffer ??= new byte[WindowFrames * sizeof(short)];
		for ( int offset = 0; offset < count; )
		{
			uint position = firstFrame + (uint)offset;
			uint blockEnd = seekTable.End( seekTable.FindBlock( position ), end );
			int frames = (int)Math.Min( Math.Min( count - offset, WindowFrames ), blockEnd - position );
			for ( int channel = 0; channel < channels; channel++ )
			{
				int sourceChannel = channelOrder is null ? channel : channelOrder[channel];
				int read = 0;
				if ( position < Channels[sourceChannel].Samples )
					read = await ReadFramesAsync( sourceChannel, position, mono.AsMemory( 0, frames * sizeof(short) ), token ).ConfigureAwait( false );
				mono.AsSpan( read * sizeof(short), (frames - read) * sizeof(short) ).Clear();
				Interleave( mono, destination.Span[(offset * frameBytes)..], channel, frameBytes, frames );
			}
			offset += frames;
		}
		return count;
	}

	static void Interleave( ReadOnlySpan<byte> mono, Span<byte> output, int channel, int frameBytes, int frames )
	{
		for ( int frame = 0; frame < frames; frame++ )
			mono.Slice( frame * sizeof(short), sizeof(short) ).CopyTo( output[(frame * frameBytes + channel * sizeof(short))..] );
	}

	internal static async ValueTask<AwcBlockedIma> TryOpenAsync( Stream bank, AwcDirectory directory, byte[] key, CancellationToken token = default )
	{
		var blocks = AwcBlocks.TryOpen( bank, directory, key );
		if ( blocks is null || blocks.Layout.Channels[0].Codec != 4 ) return null;
		return new( blocks, await AwcBlockSeekTable.ReadAsync( bank, directory, blocks.Layout.BlockCount, token ).ConfigureAwait( false ) );
	}

	internal async ValueTask<int> ReadFramesAsync( int channel, uint firstFrame, Memory<byte> destination, CancellationToken token = default )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( channel );
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual( channel, Channels.Length );
		uint frames = Channels[channel].Samples;
		ArgumentOutOfRangeException.ThrowIfGreaterThan( firstFrame, frames );
		int count = (int)Math.Min( frames - firstFrame, destination.Length / 2L );
		int written = 0;
		while ( written < count )
		{
			token.ThrowIfCancellationRequested();
			uint position = firstFrame + (uint)written;
			int block = seekTable.FindBlock( position );
			if ( block != loadedBlock )
			{
				segments = await blocks.ReadBlockAsync( (uint)block, token ).ConfigureAwait( false );
				loadedBlock = block;
			}
			var segment = segments[channel];
			uint relative = position - seekTable.Start( block );
			long offset = (long)(relative / AwcIma.BlockFrames) * AwcIma.BlockBytes;
			int skip = (int)(relative % AwcIma.BlockFrames);
			if ( relative >= segment.Samples || offset > segment.Length - packet.Length )
				throw new InvalidDataException( "The AWC seek table points outside the channel block." );
			int take = (int)Math.Min( Math.Min( count - written, AwcIma.BlockFrames - skip ), segment.Samples - relative );
			if ( loadedPacket != segment.Offset + offset )
			{
				loadedPacket = -1;
				await blocks.ReadAsync( segment, (int)offset, packet, token ).ConfigureAwait( false );
				loadedPacket = segment.Offset + offset;
			}
			AwcIma.Decode( packet, skip, destination.Span.Slice( 2 * written, 2 * take ) );
			written += take;
		}
		return written;
	}
}
