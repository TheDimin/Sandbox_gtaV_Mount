using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcBlockedMpeg( AwcBlocks blocks, AwcBlockSeekTable seekTable )
{
	internal sealed record DecodeBlock( uint Start, uint End, AwcBlocks.Segment Segment );
	int cachedBlock = -1;
	AwcBlocks.Segment[] cachedSegments;
	internal AwcDirectory.Channel[] Channels => blocks.Layout.Channels;
	internal uint EndOfBlock( uint sample ) => seekTable.End( seekTable.FindBlock( sample ), Channels[0].Samples );

	internal static async ValueTask<AwcBlockedMpeg> TryOpenAsync( Stream bank, AwcDirectory directory, byte[] key, CancellationToken token = default )
	{
		var blocks = AwcBlocks.TryOpen( bank, directory, key );
		if ( blocks is null || blocks.Layout.Channels[0].Codec != 7 ) return null;
		return new( blocks, await AwcBlockSeekTable.ReadAsync( bank, directory, blocks.Layout.BlockCount, token ).ConfigureAwait( false ) );
	}

	internal async ValueTask<DecodeBlock> FindAsync( int channel, uint sample, CancellationToken token = default )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( channel );
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual( channel, Channels.Length );
		uint channelFrames = Channels[channel].Samples;
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual( sample, channelFrames );
		int block = seekTable.FindBlock( sample );
		uint start = seekTable.Start( block );
		uint end = seekTable.End( block, channelFrames );
		if ( cachedBlock != block )
		{
			cachedSegments = await blocks.ReadBlockAsync( (uint)block, token ).ConfigureAwait( false );
			cachedBlock = block;
		}
		var segment = cachedSegments[channel];
		if ( segment.Samples < segment.SkipSamples || segment.Samples - segment.SkipSamples != end - start )
			throw new InvalidDataException( $"AWC MPEG block {block} is inconsistent with its authored seek table." );
		return new( start, end, segment );
	}

	internal ValueTask<int> ReadAsync( DecodeBlock block, int offset, Memory<byte> destination, CancellationToken token = default )
		=> blocks.ReadAsync( block.Segment, offset, destination, token );
}
