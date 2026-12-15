using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcInterleavedMonoPcm( AwcMonoTrack[] tracks ) : IDisposable
{
	const int WindowFrames = 4096;
	readonly byte[] samples = new byte[WindowFrames * sizeof(short)];

	internal int SampleRate => tracks[0].SampleRate;
	internal int ChannelCount => tracks.Length;
	internal uint FrameCount { get; } = (uint)tracks.Max( track => track.FrameCount );
	internal uint? RecordingLoopStart
	{
		get
		{
			uint? start = GetRecordingLoopStart( tracks[0].Format );
			return start.HasValue && tracks.All( track => track.FrameCount == FrameCount && GetRecordingLoopStart( track.Format ) == start )
				? start : null;
		}
	}

	internal static uint? GetRecordingLoopStart( AwcDirectory.WaveFormat format )
		=> format is { LoopBegin: 0, LoopEnd: 0, PlayBegin: 0, PlayEnd: 0, LoopPoint: >= -1 }
			? (uint)Math.Max( 0, format.LoopPoint ) : null;

	internal static AwcInterleavedMonoPcm TryOpen( Stream bank, AwcDirectory directory, uint[] streams,
		Func<byte[]> readKey, bool containerDecoded, AwcBankCache cache, ArchiveIndex.FileEntry file )
	{
		if ( streams.Length is < 1 or > 16 ) return null;
		var tracks = new AwcMonoTrack[streams.Length];
		bool transferred = false;
		try
		{
			for ( int i = 0; i < streams.Length; i++ )
			{
				tracks[i] = AwcMonoTrack.TryOpen( bank, directory, streams[i], readKey, containerDecoded, cache, file );
				if ( tracks[i] is null || tracks[i].SampleRate != tracks[0].SampleRate ) return null;
			}
			var source = new AwcInterleavedMonoPcm( tracks );
			transferred = true;
			return source;
		}
		finally
		{
			if ( !transferred )
				foreach ( var track in tracks ) track?.Dispose();
		}
	}

	internal async ValueTask<int> ReadFramesAsync( uint firstFrame, Memory<byte> destination, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfGreaterThan( firstFrame, FrameCount );
		int stride = ChannelCount * sizeof(short);
		int frames = (int)Math.Min( FrameCount - firstFrame, destination.Length / stride );
		for ( int offset = 0; offset < frames; )
		{
			int count = Math.Min( frames - offset, WindowFrames );
			int position = checked((int)firstFrame + offset);
			for ( int channel = 0; channel < ChannelCount; channel++ )
			{
				var track = tracks[channel];
				int available = Math.Min( count, Math.Max( 0, track.FrameCount - position ) );
				if ( available > 0 && await track.ReadFramesAsync( position, samples.AsMemory( 0, available * sizeof(short) ), token ).ConfigureAwait( false ) != available )
					throw new EndOfStreamException( "An AWC track ended before its declared sample count." );
				samples.AsSpan( available * sizeof(short), (count - available) * sizeof(short) ).Clear();
				var output = destination.Span[(offset * stride + channel * sizeof(short))..];
				for ( int frame = 0; frame < count; frame++ )
					samples.AsSpan( frame * sizeof(short), sizeof(short) ).CopyTo( output[(frame * stride)..] );
			}
			offset += count;
		}
		return frames;
	}

	public void Dispose()
	{
		foreach ( var track in tracks ) track.Dispose();
	}
}
