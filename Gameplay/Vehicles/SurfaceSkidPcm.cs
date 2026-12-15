using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class SurfaceSkidPcm : IAsyncDisposable
{
	internal const int SampleRate = 48_000;
	internal const float PcmPlaybackGain = 4f;
	sealed record Layer( Func<Memory<float>, CancellationToken, Task> Read, float Gain, IAsyncDisposable Source = null );
	internal readonly record struct VolumeEnvelope( int AttackFrames, int DecayFrames, float Sustain )
	{
		internal float GainAt( long frame )
		{
			if ( frame < AttackFrames ) return 1f;
			long decayFrame = frame - AttackFrames;
			return decayFrame < DecayFrames ? 1f + (Sustain - 1f) * (decayFrame / (float)DecayFrames) : Sustain;
		}
	}
	readonly List<Layer> layers = new();
	readonly float[] scratch = new float[AwcResampledVoice.WindowFrames];
	readonly float[] mix = new float[AwcResampledVoice.WindowFrames];
	internal int LayerCount => layers.Count;

	sealed class PitchedSynth( ManagedReader.SynthPcmVoice synth, double step )
	{
		readonly float[] buffer = new float[AwcResampledVoice.WindowFrames];
		int cursor = AwcResampledVoice.WindowFrames;
		float current, next;
		double fraction;
		bool initialized;

		internal void Read( Span<float> output )
		{
			if ( !initialized )
			{
				current = TakeSample();
				next = TakeSample();
				initialized = true;
			}
			for ( int i = 0; i < output.Length; i++ )
			{
				output[i] = current + (next - current) * (float)fraction;
				fraction += step;
				while ( fraction >= 1d )
				{
					current = next;
					next = TakeSample();
					fraction -= 1d;
				}
			}
		}

		float TakeSample()
		{
			if ( cursor == buffer.Length )
			{
				synth.ReadMix( buffer );
				cursor = 0;
			}
			return buffer[cursor++];
		}
	}

	internal static Task<SurfaceSkidPcm> OpenAsync( MountArchive archive, string material, Random random, CancellationToken token, bool exactMaterial = false )
		=> Task.Run( async () =>
		{
			var graph = archive.FindSurfaceSound( "skid", material, exactMaterial );
			if ( graph is null || graph.Nodes.Count == 0 ) return null;
			var nodes = graph.Nodes.ToDictionary( node => node.Id );
			var pcm = new SurfaceSkidPcm();
			try
			{
				await AddAsync( graph.Root, 0, 0, 0, ImmutableDictionary<uint, float>.Empty ).ConfigureAwait( false );
				return pcm;
			}
			catch
			{
				await pcm.DisposeAsync().ConfigureAwait( false );
				throw;
			}

			async Task AddAsync( uint id, int parentVolume, int parentPitch, int depth, ImmutableDictionary<uint, float> variables )
			{
				token.ThrowIfCancellationRequested();
				if ( depth >= 16 || pcm.layers.Count >= 16 || !nodes.TryGetValue( id, out var node ) )
					throw new InvalidDataException( $"Invalid DAT54 skid graph node 0x{id:x8}." );
				int volume = parentVolume;
				int pitch = parentPitch;
				if ( node.Kind != 1 )
				{
					volume += node.Mix.Volume + SampleVariance( node.Mix.VolumeVariance );
					pitch += node.Mix.Pitch + SampleVariance( node.Mix.PitchVariance );
				}
				float gain = MathF.Pow( 10f, volume / 2000f );
				switch ( node.Kind )
				{
					case 2 when archive.FindSoundEnvelope( id ) is { } envelope:
						var curves = archive.ReadAudioCurves();
						if ( envelope is not { Mode: 0, HasParameters: false, OutputParameter: 0, Hold: -1, Release: -1,
							AttackVariance: 0, DecayVariance: 0, SustainVariance: 0, HoldVariance: 0, ReleaseVariance: 0, Sustain: <= 100 }
							|| (envelope.Attack > 0 && curves.GetValueOrDefault( envelope.AttackCurve ) is not
								{ Minimum: 0f, Maximum: 1f, Value: AudioCurveRelations.Constant { Value: 1f } })
							|| (envelope.Decay > 0 && curves.GetValueOrDefault( envelope.DecayCurve ) is not
								{ Minimum: 0f, Maximum: 1f, Value: AudioCurveRelations.Linear { Decibels: false, Left: { X: 0f, Y: 1f }, Right: { X: 1f, Y: 0f } } }) )
							throw new NotSupportedException( $"Unsupported DAT54 skid envelope 0x{id:x8} (mode {envelope.Mode})." );
						int firstLayer = pcm.layers.Count;
						await AddAsync( envelope.Child, volume, pitch, depth + 1, variables ).ConfigureAwait( false );
						var shape = new VolumeEnvelope( envelope.Attack * (SampleRate / 1000), envelope.Decay * (SampleRate / 1000), envelope.Sustain / 100f );
						for ( int i = firstLayer; i < pcm.layers.Count; i++ )
						{
							var layer = pcm.layers[i];
							long frame = 0;
							pcm.layers[i] = layer with { Read = async (buffer, cancellation) =>
							{
								await layer.Read( buffer, cancellation ).ConfigureAwait( false );
								for ( int j = 0; j < buffer.Length; j++ ) buffer.Span[j] *= shape.GainAt( frame++ );
							} };
						}
						return;
					case 6 when node.Wrapper is { Fallback: 0, LastPlayTime: 0, MinRepeatTime: 0, Variables.Count: 0 } wrapper:
						if ( wrapper.Child != 0 ) await AddAsync( wrapper.Child, volume, pitch, depth + 1, variables ).ConfigureAwait( false );
						return;
					case 13 when node.Children.Count > 0:
						foreach ( uint child in node.Children ) await AddAsync( child, volume, pitch, depth + 1, variables ).ConfigureAwait( false );
						return;
					case 25 when archive.FindSoundParameterRelation( id ) is ManagedReader.SoundParameterRelation.VariableBlock block:
						foreach ( var variable in block.Variables )
						{
							if ( variable is not { Kind: 0, Variance: 0f } || variable.Name == 0 || !float.IsFinite( variable.Value ) )
								throw new NotSupportedException( $"DAT54 skid variable block 0x{id:x8} contains an unsupported variable 0x{variable.Name:x8}." );
							variables = variables.SetItem( variable.Name, variable.Value );
						}
						await AddAsync( block.Child, volume, pitch, depth + 1, variables ).ConfigureAwait( false );
						return;
					case 18 when archive.FindSynthSource( id ) is { } synth:
						var synthVoice = new ManagedReader.SynthPcmVoice( synth, SampleRate );
						foreach ( var (parameter, value) in variables ) synthVoice.SetParameter( parameter, value );
						double step = Math.Pow( 2, pitch / 1200d );
						if ( step is < 0.25d or > 4d ) throw new NotSupportedException( $"Unsupported DAT54 synth pitch at 0x{id:x8}." );
						var pitched = pitch == 0 ? null : new PitchedSynth( synthVoice, step );
						pcm.layers.Add( new( (buffer, _) =>
						{
							if ( pitched is null ) synthVoice.ReadMix( buffer.Span );
							else pitched.Read( buffer.Span );
							return Task.CompletedTask;
						}, gain ) );
						return;
					case 3:
						var twin = await VehicleAudioDecoder.OpenTwinLoopAsync( archive, id, token ).ConfigureAwait( false )
							?? throw new NotSupportedException( $"Unsupported DAT54 twin loop 0x{id:x8}." );
						try
						{
							int clockRate = checked((int)Math.Round( SampleRate / Math.Pow( 2, pitch / 1200d ) ));
							var twinPcm = new TwinLoopPcm( twin, new Random( random.Next() ), clockRate );
							pcm.layers.Add( new( twinPcm.ReadMixAsync, gain, twin ) );
						}
						catch
						{
							await twin.DisposeAsync().ConfigureAwait( false );
							throw;
						}
						return;
					case 1:
						if ( node.Children is [var loopChild] && nodes.TryGetValue( loopChild, out var childNode ) && childNode.Kind != 14 )
							throw new NotSupportedException( $"DAT54 skid loop 0x{id:x8} has child 0x{loopChild:x8} (type {childNode.Kind}); this loop requires a direct randomized recording selector." );
						var loop = await VehicleAudioDecoder.OpenRandomizedLoopAsync( archive, id, new Random( random.Next() ), token, parentPitch ).ConfigureAwait( false )
							?? throw new NotSupportedException( $"Unsupported DAT54 randomized loop 0x{id:x8}." );
						pcm.layers.Add( new( loop.ReadMixAsync, gain, loop ) );
						return;
					default:
						throw new NotSupportedException( $"Unsupported DAT54 skid node 0x{id:x8} (type {node.Kind})." );
				}
			}

			int SampleVariance( ushort variance ) => variance == 0 ? 0 : random.Next( -variance, variance + 1 );
		}, token );

	internal async Task<int> ReadAsync( short[] destination, int frames, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( frames );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( frames, destination.Length );
		for ( int written = 0; written < frames; )
		{
			int count = Math.Min( frames - written, mix.Length );
			Array.Clear( mix, 0, count );
			foreach ( var layer in layers )
			{
				token.ThrowIfCancellationRequested();
				await layer.Read( scratch.AsMemory( 0, count ), token ).ConfigureAwait( false );
				for ( int i = 0; i < count; i++ ) mix[i] += scratch[i] * layer.Gain;
			}
			for ( int i = 0; i < count; i++ )
				destination[written + i] = (short)Math.Clamp( MathF.Round( mix[i] / PcmPlaybackGain ), short.MinValue, short.MaxValue );
			written += count;
		}
		return frames;
	}

	public async ValueTask DisposeAsync()
	{
		foreach ( var layer in layers )
			if ( layer.Source is { } source ) await source.DisposeAsync().ConfigureAwait( false );
		layers.Clear();
	}
}
