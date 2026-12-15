using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcInterleavedMpegPcm( AwcBlockedMpeg source, int[] channelOrder = null ) : IDisposable
{
	const int WindowFrames = 4096;
	readonly AwcMpegPcm[] channels = (channelOrder ?? Enumerable.Range( 0, source.Channels.Length )).Select( index => new AwcMpegPcm( source, index ) ).ToArray();
	readonly byte[] samples = new byte[WindowFrames * sizeof(short)];

	internal AwcDirectory.Channel Format => channels[0].Format;
	internal int ChannelCount => channels.Length;

	internal async ValueTask<int> ReadFramesAsync( uint firstFrame, Memory<byte> destination, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfGreaterThan( firstFrame, Format.Samples );
		int stride = ChannelCount * sizeof(short);
		int count = (int)Math.Min( Format.Samples - firstFrame, destination.Length / stride );
		for ( int written = 0; written < count; )
		{
			uint frame = firstFrame + (uint)written;
			int window = (int)Math.Min( Math.Min( count - written, WindowFrames ), source.EndOfBlock( frame ) - frame );
			for ( int channel = 0; channel < ChannelCount; channel++ )
			{
				int read = await channels[channel].ReadFramesAsync( frame, samples.AsMemory( 0, window * sizeof(short) ), token ).ConfigureAwait( false );
				if ( read != window )
					throw new EndOfStreamException( "An AWC MPEG channel ended before the interleaved frame boundary." );

				var output = destination.Span[(written * stride + channel * sizeof(short))..];
				for ( int i = 0; i < window; i++ )
					samples.AsSpan( i * sizeof(short), sizeof(short) ).CopyTo( output[(i * stride)..] );
			}
			written += window;
		}
		return count;
	}

	public void Dispose()
	{
		foreach ( var channel in channels ) channel.Dispose();
	}
}
