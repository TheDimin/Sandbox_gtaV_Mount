using System;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class TwinLoopPcm
{
	readonly AwcResampledVoice[] inputs;
	readonly VehicleAudioCatalog.TwinLoopSound timing;
	readonly Random random;
	readonly float[] outputBuffer = new float[AwcResampledVoice.WindowFrames];
	int active;
	int age;
	int duration;
	int overlap;

	internal int SampleRate { get; }

	internal TwinLoopPcm( VehicleAudioDecoder.TwinLoopSource source, Random random, int? outputRate = null )
	{
		timing = source.Timing;
		if ( source.Curve is not { Minimum: 0f, Maximum: 1f, Value: AudioCurveRelations.EqualPower { Flip: 0 } } )
			throw new NotSupportedException( $"Unsupported DAT54 TwinLoop curve 0x{timing.CrossfadeCurve:x8}." );
		if ( timing is not { MinSwapParameter: 0, MaxSwapParameter: 0, MinCrossfadeParameter: 0, MaxCrossfadeParameter: 0 } )
			throw new NotSupportedException( "DAT54 TwinLoop parameter-controlled timing is unsupported." );
		if ( timing.MinSwapTime == 0 || timing.MaxSwapTime < timing.MinSwapTime || timing.MaxCrossfadeTime < timing.MinCrossfadeTime )
			throw new NotSupportedException( "Invalid DAT54 TwinLoop timing range." );
		if ( timing.MaxCrossfadeTime >= timing.MinSwapTime )
			throw new NotSupportedException( $"DAT54 TwinLoop crossfade of up to {timing.MaxCrossfadeTime} ms can reach the next swap at {timing.MinSwapTime} ms." );

		this.random = random;
		SampleRate = outputRate ?? source.First.SampleRate;
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( SampleRate );
		inputs = [new( source.First, source.FirstMix, SampleRate ), new( source.Second, source.SecondMix, SampleRate )];
		int longest = MillisecondsToFrames( timing.MaxSwapTime ) + MillisecondsToFrames( timing.MaxCrossfadeTime );
		foreach ( var input in inputs )
			if ( input.Voice.ContinuousLoop is null && input.RequiredFrames( longest - 1 ) > input.Voice.FrameCount )
				throw new NotSupportedException( "A DAT54 TwinLoop input is shorter than the maximum swap interval." );
		ChooseInterval();
	}

	internal async Task<int> ReadAsync( short[] destination, int frames, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( frames );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( frames, destination.Length );
		for ( int written = 0; written < frames; )
		{
			int count = Math.Min( frames - written, outputBuffer.Length );
			await ReadMixAsync( outputBuffer.AsMemory( 0, count ), token ).ConfigureAwait( false );
			for ( int i = 0; i < count; i++ )
				destination[written + i] = (short)Math.Clamp( MathF.Round( outputBuffer[i] ), short.MinValue, short.MaxValue );
			written += count;
		}
		return frames;
	}

	internal async Task ReadMixAsync( Memory<float> destination, CancellationToken token )
	{
		int written = 0;
		while ( written < destination.Length )
		{
			token.ThrowIfCancellationRequested();
			int fadeStart = duration;
			int end = duration + overlap;
			bool fading = age >= fadeStart;
			int count = Math.Min( Math.Min( destination.Length - written, AwcResampledVoice.WindowFrames ), (fading ? end : fadeStart) - age );
			var outgoing = inputs[active];
			var incoming = inputs[1 - active];
			await outgoing.ReadAsync( age, count, token ).ConfigureAwait( false );
			if ( fading ) await incoming.ReadAsync( age - fadeStart, count, token ).ConfigureAwait( false );
			token.ThrowIfCancellationRequested();

			for ( int i = 0; i < count; i++ )
			{
				float value = outgoing.ReadSample( age + i );
				if ( fading )
				{
					float weight = (age - fadeStart + i) / (float)overlap;
					value = value * MathF.Sqrt( 1f - weight ) + incoming.ReadSample( age - fadeStart + i ) * MathF.Sqrt( weight );
				}
				destination.Span[written + i] = value;
			}
			written += count;
			age += count;
			if ( age == end )
			{
				active = 1 - active;
				age = overlap;
				ChooseInterval();
			}
		}
	}

	void ChooseInterval()
	{
		duration = MillisecondsToFrames( random.Next( timing.MinSwapTime, timing.MaxSwapTime + 1 ) );
		overlap = MillisecondsToFrames( random.Next( timing.MinCrossfadeTime, timing.MaxCrossfadeTime + 1 ) );
	}

	int MillisecondsToFrames( int value ) => (int)((long)value * SampleRate / 1000);
}
