using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcMpegPcm( AwcBlockedMpeg source, int channel ) : IDisposable
{
	const int MaxCompressedBlockBytes = 8 * 1024 * 1024;
	readonly AwcMpegDecoder decoder = new();
	byte[] bytes = [];
	AwcBlockedMpeg.DecodeBlock cachedBlock;
	uint cursor;

	internal AwcDirectory.Channel Format => source.Channels[channel];

	internal async ValueTask<int> ReadFramesAsync( uint firstFrame, Memory<byte> destination, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfGreaterThan( firstFrame, Format.Samples );
		int count = (int)Math.Min( Format.Samples - firstFrame, destination.Length / 2L );
		int written = 0;
		while ( written < count )
		{
			token.ThrowIfCancellationRequested();
			uint position = firstFrame + (uint)written;
			if ( !decoder.IsOpen || position < cursor || position >= cachedBlock.End )
				await OpenBlockAsync( position, token ).ConfigureAwait( false );

			while ( cursor < position )
			{
				token.ThrowIfCancellationRequested();
				cursor += (uint)decoder.Discard( position - cursor );
			}
			int available = (int)Math.Min( count - written, cachedBlock.End - cursor );
			int read = decoder.Read( destination.Span.Slice( 2 * written, 2 * available ), token );
			cursor += (uint)read;
			written += read;
		}
		return written;
	}

	async ValueTask OpenBlockAsync( uint position, CancellationToken token )
	{
		decoder.Dispose();
		if ( cachedBlock is not { } block || position < block.Start || position >= block.End )
		{
			block = await source.FindAsync( channel, position, token ).ConfigureAwait( false );
			int length = block.Segment.Length;
			if ( length > MaxCompressedBlockBytes )
				throw new InvalidDataException( "The AWC MPEG channel exceeds the supported block size." );

			cachedBlock = null;
			if ( bytes.Length < length ) bytes = new byte[length];
			if ( await source.ReadAsync( block, 0, bytes.AsMemory( 0, length ), token ).ConfigureAwait( false ) != length )
				throw new EndOfStreamException( "The AWC MPEG block ended before its declared length." );
			if ( AwcMpegFrames.CountSamples( bytes.AsSpan( 0, length ), token ) < block.Segment.Samples )
				throw new InvalidDataException( "The AWC MPEG block contains fewer samples than its seek table declares." );
			cachedBlock = block;
		}
		try
		{
			decoder.Open( bytes, block.Segment.Length, Format.SampleRate );
			for ( uint lead = block.Segment.SkipSamples; lead > 0; )
			{
				token.ThrowIfCancellationRequested();
				lead -= (uint)decoder.Discard( lead );
			}
			cursor = block.Start;
		}
		catch
		{
			decoder.Dispose();
			throw;
		}
	}

	public void Dispose()
	{
		decoder.Dispose();
		cachedBlock = null;
		bytes = [];
	}
}
