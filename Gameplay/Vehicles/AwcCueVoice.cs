using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class AwcCueVoice : IAsyncDisposable
{
	const int MaxReadFrames = 4096;
	readonly Stream stream;
	readonly IDisposable decoder;
	readonly Func<uint, Memory<byte>, CancellationToken, ValueTask<int>> read;
	readonly Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers;
	readonly SemaphoreSlim gate = new( 1 );
	byte[] buffer = [];
	byte[] loopHead;
	uint sourceStart;
	VehicleAudioCatalog.StaticEnvelope? envelope;
	int attackFrames;
	int releaseStart;
	int releaseFrames;
	double releaseTail;
	uint cursor;
	uint loopStart, loopEnd;
	int repeats;
	int configuredRepeats;
	bool closed;
	internal int SampleRate { get; }
	internal uint FrameCount { get; private set; }
	internal int Channels { get; }
	internal AwcDirectory.WaveFormat? WaveFormat { get; }
	internal uint? RecordingLoopStart { get; }
	internal bool OwnsBank( Stream bank ) => ReferenceEquals( stream, bank );
	internal (uint Start, uint End)? ContinuousLoop => repeats == -1 ? (loopStart, loopEnd) : null;
	internal (uint Start, uint End, int RepeatCount)? RecordingLoop =>
		configuredRepeats != 0 ? (loopStart, loopEnd, configuredRepeats) : null;

	internal AwcCueVoice( Stream stream, AwcMonoTrack track )
		: this( stream, track.SampleRate, (uint)track.FrameCount, (frame, bytes, token) => track.ReadFramesAsync( (int)frame, bytes, token ),
			track, readMarkers: track.ReadMarkersAsync )
	{
		WaveFormat = track.Format;
		RecordingLoopStart = AwcInterleavedMonoPcm.GetRecordingLoopStart( track.Format );
	}

	internal AwcCueVoice( Stream stream, AwcBlockedIma track, int channel, Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers )
		: this( stream, track.Channels[channel].SampleRate, track.Channels[channel].Samples,
			(frame, bytes, token) => track.ReadFramesAsync( channel, frame, bytes, token ), readMarkers: readMarkers )
	{
	}

	internal AwcCueVoice( Stream stream, AwcMpegPcm track, Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers )
		: this( stream, track.Format.SampleRate, track.Format.Samples, track.ReadFramesAsync, track, readMarkers: readMarkers )
	{
	}

	internal AwcCueVoice( Stream stream, AwcInterleavedMpegPcm track, Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers )
		: this( stream, track.Format.SampleRate, track.Format.Samples, track.ReadFramesAsync, track, channels: track.ChannelCount, readMarkers: readMarkers )
	{
	}

	internal AwcCueVoice( Stream stream, AwcBlockedIma track, Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers )
		: this( stream, track.Channels[0].SampleRate, track.FrameCount, track.ReadInterleavedAsync,
			channels: track.Channels.Length, readMarkers: readMarkers )
	{
	}

	internal AwcCueVoice( Stream stream, AwcBlockedIma track, int[] channelOrder,
		Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers )
		: this( stream, track.Channels[channelOrder[0]].SampleRate, track.GetFrameCount( channelOrder ),
			(frame, bytes, token) => track.ReadInterleavedAsync( frame, bytes, channelOrder, token ),
			channels: channelOrder.Length, readMarkers: readMarkers )
	{
	}

	internal AwcCueVoice( Stream stream, AwcInterleavedMonoPcm track )
		: this( stream, track.SampleRate, track.FrameCount, track.ReadFramesAsync, track, channels: track.ChannelCount )
	{
		RecordingLoopStart = track.RecordingLoopStart;
	}

	AwcCueVoice( Stream stream, int sampleRate, uint frameCount, Func<uint, Memory<byte>, CancellationToken, ValueTask<int>> read,
		IDisposable decoder = null, int channels = 1, Func<CancellationToken, ValueTask<AwcDirectory.Marker[]>> readMarkers = null )
	{
		this.stream = stream;
		this.read = read;
		this.decoder = decoder;
		this.readMarkers = readMarkers;
		SampleRate = sampleRate;
		FrameCount = frameCount;
		Channels = channels;
	}

	internal async ValueTask<AwcDirectory.Marker[]> ReadMarkersAsync( CancellationToken token = default )
	{
		await gate.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			ObjectDisposedException.ThrowIf( closed, this );
			return readMarkers is null || loopHead is not null ? [] : await readMarkers( token ).ConfigureAwait( false );
		}
		finally
		{
			gate.Release();
		}
	}

	internal async ValueTask SeekAsync( uint frame, CancellationToken token = default )
	{
		ArgumentOutOfRangeException.ThrowIfGreaterThan( frame, FrameCount );
		await gate.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			ObjectDisposedException.ThrowIf( closed, this );
			cursor = frame;
			repeats = configuredRepeats;
		}
		finally
		{
			gate.Release();
		}
	}

	internal async ValueTask SetLoopAsync( uint start, uint end, int repeatCount, CancellationToken token = default )
	{
		ArgumentOutOfRangeException.ThrowIfLessThan( repeatCount, -1 );
		if ( repeatCount != 0 )
		{
			ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual( start, end );
			ArgumentOutOfRangeException.ThrowIfGreaterThan( end, FrameCount );
		}
		await gate.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			ObjectDisposedException.ThrowIf( closed, this );
			loopStart = start;
			loopEnd = end;
			repeats = repeatCount;
			configuredRepeats = repeatCount;
		}
		finally
		{
			gate.Release();
		}
	}

	internal async ValueTask SetCrossfadedExcerptAsync( uint start, uint length, int overlap, CancellationToken token )
	{
		await gate.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			ObjectDisposedException.ThrowIf( closed, this );
			if ( Channels != 1 || loopHead is not null || overlap < 2 || 2L * overlap > length || (ulong)start + length > FrameCount )
				throw new ArgumentOutOfRangeException( nameof(length), "Invalid AWC loop excerpt." );

			var head = new byte[checked(overlap * sizeof(short))];
			if ( await read( start, head, token ).ConfigureAwait( false ) != overlap )
				throw new EndOfStreamException( "An AWC loop excerpt is missing its crossfade head." );
			token.ThrowIfCancellationRequested();
			sourceStart = start + (uint)overlap;
			FrameCount = length - (uint)overlap;
			loopHead = head;
			cursor = loopStart = 0;
			loopEnd = FrameCount;
			repeats = configuredRepeats = -1;
		}
		finally
		{
			gate.Release();
		}
	}

	internal static short BlendLoopSample( short tail, short head, int index, int overlap )
	{
		float blend = index / (float)(overlap - 1);
		blend *= blend * (3f - 2f * blend);
		return (short)(tail * (1f - blend) + head * blend);
	}

	internal void SetEnvelope( VehicleAudioCatalog.StaticEnvelope shape, float pitch )
	{
		double framesPerMillisecond = SampleRate * (double)pitch / 1000.0;
		attackFrames = shape.AttackMilliseconds == 0 ? 0 : checked((int)Math.Max( 1, Math.Round( shape.AttackMilliseconds * framesPerMillisecond ) ));
		releaseStart = checked((int)Math.Min( FrameCount, Math.Round( (shape.AttackMilliseconds + shape.HoldMilliseconds) * framesPerMillisecond ) ));
		releaseFrames = shape.ReleaseMilliseconds == 0 ? 0 : checked((int)Math.Max( 1, Math.Round( shape.ReleaseMilliseconds * framesPerMillisecond ) ));
		if ( releaseFrames != 0 ) FrameCount = (uint)Math.Min( FrameCount, (long)releaseStart + releaseFrames );
		releaseTail = Math.Exp( -shape.ReleaseScaling );
		envelope = shape;
	}

	internal async Task<int> ReadAsync( short[] destination, int frames, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( frames );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( frames, destination.Length / Channels );
		await gate.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			token.ThrowIfCancellationRequested();
			if ( closed ) return 0;
			int frameBytes = Channels * sizeof(short);
			int bytes = Math.Min( frames, MaxReadFrames ) * frameBytes;
			if ( buffer.Length < bytes ) buffer = new byte[bytes];
			uint nextFrame = cursor;
			int remainingRepeats = repeats;
			int written = 0;
			while ( written < frames )
			{
				token.ThrowIfCancellationRequested();
				if ( remainingRepeats != 0 && nextFrame == loopEnd )
				{
					nextFrame = loopStart;
					if ( remainingRepeats > 0 ) remainingRepeats--;
				}
				int requested = Math.Min( frames - written, MaxReadFrames );
				if ( nextFrame >= FrameCount ) break;
				requested = (int)Math.Min( requested, FrameCount - nextFrame );
				if ( nextFrame < loopEnd && remainingRepeats != 0 )
					requested = (int)Math.Min( requested, loopEnd - nextFrame );
				int count = await read( sourceStart + nextFrame, buffer.AsMemory( 0, requested * frameBytes ), token ).ConfigureAwait( false );
				if ( count == 0 ) break;
				if ( loopHead is not null )
				{
					var head = MemoryMarshal.Cast<byte, short>( loopHead.AsSpan() );
					var samples = MemoryMarshal.Cast<byte, short>( buffer.AsSpan( 0, count * sizeof(short) ) );
					int firstBlend = (int)FrameCount - head.Length - (int)nextFrame;
					for ( int i = Math.Max( 0, firstBlend ); i < count; i++ )
						samples[i] = BlendLoopSample( samples[i], head[i - firstBlend], i - firstBlend, head.Length );
				}
				if ( envelope is { } shape )
					ApplyEnvelope( MemoryMarshal.Cast<byte, short>( buffer.AsSpan( 0, count * frameBytes ) ), (int)nextFrame, count, shape );
				Buffer.BlockCopy( buffer, 0, destination, written * frameBytes, count * frameBytes );
				nextFrame += (uint)count;
				written += count;
			}
			token.ThrowIfCancellationRequested();
			cursor = nextFrame;
			repeats = remainingRepeats;
			return written;
		}
		finally
		{
			gate.Release();
		}
	}

	void ApplyEnvelope( Span<short> samples, int start, int count, VehicleAudioCatalog.StaticEnvelope shape )
	{
		for ( int i = 0; i < count; i++ )
		{
			int frame = start + i;
			double gain = 1;
			if ( frame < attackFrames )
			{
				double t = attackFrames == 1 ? 1 : frame / (double)(attackFrames - 1);
				gain = shape.LinearAttack ? t : Math.Sin( t * Math.PI * 0.5 );
			}
			else if ( releaseFrames != 0 && frame >= releaseStart )
			{
				double t = releaseFrames == 1 ? 1 : (frame - releaseStart) / (double)(releaseFrames - 1);
				gain = shape.EqualPowerRelease ? Math.Cos( t * Math.PI * 0.5 )
					: releaseTail == 1 ? 1 - t : Math.Clamp( (Math.Exp( -shape.ReleaseScaling * t ) - releaseTail) / (1 - releaseTail), 0, 1 );
			}
			for ( int channel = 0; channel < Channels; channel++ )
			{
				int index = i * Channels + channel;
				samples[index] = (short)Math.Round( samples[index] * gain );
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		await gate.WaitAsync().ConfigureAwait( false );
		try
		{
			if ( closed ) return;
			closed = true;
			decoder?.Dispose();
			await stream.DisposeAsync().ConfigureAwait( false );
		}
		finally
		{
			gate.Release();
		}
	}
}
