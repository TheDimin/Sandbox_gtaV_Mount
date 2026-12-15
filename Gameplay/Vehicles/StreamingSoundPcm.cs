using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class StreamingSoundPcm( AwcCueVoice voice, float pitch, float[] gains, StreamingGainCurve[][] curves ) : IAsyncDisposable
{
	readonly uint[] requiredParameters = curves.SelectMany( channel => channel ).Select( curve => curve.Parameter ).Distinct().ToArray();
	readonly float[] currentGains = new float[gains.Length];
	ImmutableDictionary<uint, float> parameters = ImmutableDictionary<uint, float>.Empty;
	internal bool HasParameters => requiredParameters.All( Volatile.Read( ref parameters ).ContainsKey );
	internal int SampleRate => voice.SampleRate;
	internal int Channels => voice.Channels;
	internal uint FrameCount => voice.FrameCount;
	internal float Pitch => pitch;
	internal (uint Start, uint End, int RepeatCount)? RecordingLoop => voice.RecordingLoop;
	internal (uint Frame, uint Name, uint Value, uint Flags)[] Markers { get; set; }

	internal static StreamingSoundPcm Create( AwcCueVoice voice, VehicleAudioCatalog.SoundMix root,
		VehicleAudioCatalog.WeaponSample[] channels, StreamingGainCurve[][] curves )
	{
		if ( channels.Length != voice.Channels || curves.Length != channels.Length )
			throw new NotSupportedException( "The DAT54 stream has an incompatible channel layout." );
		var gains = new float[channels.Length];
		int rootVolume = Vary( root.Volume, root.VolumeVariance );
		int channelPitch = Vary( channels[0].Mix.Pitch, channels[0].Mix.PitchVariance );
		int pitchCents = Vary( root.Pitch, root.PitchVariance ) + channelPitch;
		float pitch = MathF.Pow( 2f, pitchCents / 1200f );
		if ( !float.IsFinite( pitch ) || pitch <= 0f )
			throw new InvalidOperationException( "The DAT54 stream pitch is outside the supported range." );
		for ( int i = 0; i < channels.Length; i++ )
		{
			var mix = channels[i].Mix;
			if ( channels.Length > 1 && (mix.Pitch != channelPitch || mix.PitchVariance != 0) )
				throw new NotSupportedException( "The DAT54 stream requires independent channel pitch." );
			gains[i] = MathF.Pow( 10f, (rootVolume + Vary( mix.Volume, mix.VolumeVariance )) / 2000f );
			if ( !float.IsFinite( gains[i] ) )
				throw new InvalidOperationException( "The DAT54 stream gain is outside the supported range." );
		}
		return new( voice, pitch, gains, curves );
	}

	static int Vary( short value, ushort variance )
		=> variance == 0 ? value : value + Random.Shared.Next( -variance, variance + 1 );

	internal void SetParameters( ImmutableDictionary<uint, float> values ) => Volatile.Write( ref parameters, values );

	internal async Task<int> ReadAsync( short[] samples, int frames, CancellationToken token )
	{
		var values = Volatile.Read( ref parameters );
		for ( int channel = 0; channel < gains.Length; channel++ )
		{
			float gain = gains[channel];
			foreach ( var curve in curves[channel] ) gain *= curve.Evaluate( values[curve.Parameter] );
			currentGains[channel] = gain;
		}
		int read = await voice.ReadAsync( samples, frames, token ).ConfigureAwait( false );
		for ( int i = 0; i < read * gains.Length; i++ )
			samples[i] = (short)Math.Clamp( MathF.Round( samples[i] * currentGains[i % gains.Length] ), short.MinValue, short.MaxValue );
		return read;
	}

	internal Task SeekAsync( uint frame, CancellationToken token ) => voice.SeekAsync( frame, token ).AsTask();
	public ValueTask DisposeAsync() => voice.DisposeAsync();
}
