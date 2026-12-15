using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class RandomizedLoopPcm : IAsyncDisposable
{
	readonly VehicleAudioCatalog.WeaponSample[] samples;
	readonly VehicleAudioCatalog.SoundMix selectionMix;
	readonly (int Volume, int Pitch) loopMix;
	readonly RandomizedSoundSelector selector;
	readonly Random random;
	readonly Func<VehicleAudioCatalog.WeaponSample, CancellationToken, Task<AwcCueVoice>> open;
	AwcResampledVoice active;
	int position;
	bool disposed;

	internal RandomizedLoopPcm( VehicleAudioCatalog.RandomizedSound selection, VehicleAudioCatalog.SoundMix loop,
		VehicleAudioCatalog.SoundMix selectionMix, VehicleAudioCatalog.WeaponSample[] samples, Random random,
		Func<VehicleAudioCatalog.WeaponSample, CancellationToken, Task<AwcCueVoice>> open )
	{
		this.samples = samples;
		this.selectionMix = selectionMix;
		this.random = random;
		this.open = open;
		selector = new( selection, random );
		loopMix = ResolveMix( loop );
	}

	internal async Task ReadMixAsync( Memory<float> destination, CancellationToken token )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		int written = 0;
		while ( written < destination.Length )
		{
			token.ThrowIfCancellationRequested();
			if ( active is null ) await SelectRecordingAsync( token ).ConfigureAwait( false );
			int count = Math.Min( Math.Min( destination.Length - written, AwcResampledVoice.WindowFrames ), active.FrameCount - position );
			await active.ReadAsync( position, count, token ).ConfigureAwait( false );
			for ( int i = 0; i < count; i++ )
				destination.Span[written + i] = active.ReadSample( position + i );
			written += count;
			position += count;
			if ( position == active.FrameCount ) await ReleaseRecordingAsync().ConfigureAwait( false );
		}
	}

	async Task SelectRecordingAsync( CancellationToken token )
	{
		var sample = samples[selector.Next()];
		var selection = ResolveMix( selectionMix );
		var recording = ResolveMix( sample.Mix );
		var mix = new VehicleAudioCatalog.SoundMix( checked((short)(loopMix.Volume + selection.Volume + recording.Volume)), 0,
			checked((short)(loopMix.Pitch + selection.Pitch + recording.Pitch)), 0 );
		var voice = await open( sample, token ).ConfigureAwait( false )
			?? throw new InvalidDataException( $"Could not open DAT54 variation 0x{sample.Sound:x8}." );
		try
		{
			token.ThrowIfCancellationRequested();
			if ( voice.FrameCount == 0 ) throw new InvalidDataException( $"DAT54 variation 0x{sample.Sound:x8} is empty." );
			active = new( voice, mix, 48_000 );
		}
		catch
		{
			await voice.DisposeAsync().ConfigureAwait( false );
			throw;
		}
	}

	(int Volume, int Pitch) ResolveMix( VehicleAudioCatalog.SoundMix mix )
		=> (mix.Volume + Vary( mix.VolumeVariance ), mix.Pitch + Vary( mix.PitchVariance ));

	int Vary( ushort variance ) => variance == 0 ? 0 : random.Next( -variance, variance + 1 );

	async ValueTask ReleaseRecordingAsync()
	{
		var previous = active;
		active = null;
		position = 0;
		if ( previous is not null ) await previous.Voice.DisposeAsync().ConfigureAwait( false );
	}

	public async ValueTask DisposeAsync()
	{
		disposed = true;
		await ReleaseRecordingAsync().ConfigureAwait( false );
	}
}
