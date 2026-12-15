using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class AwcResampledVoice
{
	internal const int WindowFrames = 1024;
	readonly short[] samples;
	readonly double step;
	readonly float gain;
	uint start;
	internal AwcCueVoice Voice { get; }
	internal int FrameCount => (int)Math.Min( int.MaxValue, Math.Ceiling( Voice.FrameCount / step ) );

	internal AwcResampledVoice( AwcCueVoice voice, VehicleAudioCatalog.SoundMix mix, int outputRate )
	{
		Voice = voice;
		if ( outputRate < 1024 ) throw new ArgumentOutOfRangeException( nameof(outputRate) );
		step = voice.SampleRate / (double)outputRate * Math.Pow( 2, mix.Pitch / 1200.0 );
		gain = MathF.Pow( 10f, mix.Volume / 2000f );
		if ( voice.Channels != 1 || step is <= 0 or > 4 || !float.IsFinite( gain )
			|| mix is not { PitchVariance: 0, VolumeVariance: 0 } )
			throw new NotSupportedException( "Unsupported AWC source format or mix." );
		samples = new short[(int)Math.Ceiling( WindowFrames * step ) + 2];
	}

	internal uint RequiredFrames( int lastOutputFrame ) => checked((uint)(lastOutputFrame * step) + 2);

	internal async Task ReadAsync( int frame, int count, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( frame );
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( count );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( count, WindowFrames );
		var loop = Voice.ContinuousLoop;
		if ( loop is null ) ArgumentOutOfRangeException.ThrowIfGreaterThan( (long)frame + count, (long)FrameCount );
		start = (uint)(frame * step);
		int length = (int)(RequiredFrames( checked(frame + count - 1) ) - start);
		uint physicalStart = start;
		if ( loop is { } interval && physicalStart >= interval.End )
			physicalStart = interval.Start + (physicalStart - interval.End) % (interval.End - interval.Start);
		int available = loop is null ? (int)Math.Min( length, Voice.FrameCount - physicalStart ) : length;
		await Voice.SeekAsync( physicalStart, token ).ConfigureAwait( false );
		if ( await Voice.ReadAsync( samples, available, token ).ConfigureAwait( false ) != available )
			throw new EndOfStreamException( "An AWC source ended during its resampled window." );
		if ( available < length ) samples[available] = samples[available - 1];
	}

	internal float ReadSample( int frame )
	{
		double position = frame * step;
		uint index = (uint)position;
		int offset = (int)(index - start);
		return (samples[offset] + (samples[offset + 1] - samples[offset]) * (float)(position - index)) * gain;
	}
}
