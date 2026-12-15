#if GTAV_STOCK_ENGINE
using SoundData = GtaV.MountWave;
#endif
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class VehicleAudioLoader( string model = null, bool horns = false, bool bikeCues = false, bool marineCues = false ) : ResourceLoader<GtaMount>
{
	protected override Sandbox.Mounting.ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.GameResource;
		if ( model is not null || !name.EndsWith( ".sound", StringComparison.OrdinalIgnoreCase ) ) return null;
		var stem = name[..^6];
		if ( stem.Length is 0 or > 64 ) return null;
		foreach ( char c in stem )
			if ( !char.IsAsciiLetterOrDigit( c ) && c != '_' ) return null;
		return new VehicleAudioLoader( stem, horns, bikeCues, marineCues );
	}

	protected override async Task<object> LoadAsync()
	{
		if ( model is null ) return null;
		if ( horns ) return await Host.LoadVehicleHornAsync( model, Path );
		if ( marineCues ) return await Host.LoadVehicleMarineCueAsync( model, Path );
		if ( bikeCues ) return await Host.LoadVehicleBikeCueAsync( model, Path );
		if ( Application.IsHeadless ) return null;
		var waves = await Host.ReadVehicleEngineAsync( model );
		if ( waves is null ) return null;
		await GameTask.MainThread();
		var sound = new SoundEvent { Sounds = [] };
		var files = new Dictionary<byte[], SoundFile>();
		for ( int i = 0; i < waves.Length; i++ )
		{
			if ( waves[i] is null )
			{
				sound.Sounds.Add( null );
				continue;
			}
			if ( !files.TryGetValue( waves[i], out var file ) )
			{
				file = SoundFile.FromWav( $"{Path}/{i}.vsnd", waves[i], new SoundFile.LoadOptions { Loop = true } );
				files.Add( waves[i], file );
			}
			sound.Sounds.Add( file );
		}
		return sound;
	}
}

internal static class VehicleAudioDecoder
{
	internal sealed record TwinLoopSource( VehicleAudioCatalog.TwinLoopSound Timing, AudioCurveRelations.Curve Curve,
		AwcCueVoice First, VehicleAudioCatalog.SoundMix FirstMix, AwcCueVoice Second, VehicleAudioCatalog.SoundMix SecondMix ) : IAsyncDisposable
	{
		public async ValueTask DisposeAsync()
		{
			try { await First.DisposeAsync().ConfigureAwait( false ); }
			finally { await Second.DisposeAsync().ConfigureAwait( false ); }
		}
	}

	static readonly SemaphoreSlim slots = new( 2 );

	const int AdderExcerptFrames = 12000;
	const int AdderExcerptOverlapFrames = 960;

	internal static async Task<(VehicleAudioCatalog.AutomationSource Source, AwcMidiSequence Midi)> ReadAutomationMidiAsync(
		MountArchive archive, uint sound, CancellationToken token = default )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				if ( archive.FindAutomationSource( sound ) is not { } automation ) return default;
				using var bank = archive.OpenAudioBank( automation.Bank );
				var source = await ReadBankDirectoryAsync( bank, automation.Bank, archive.AudioBanks, token ).ConfigureAwait( false );
				using var decoded = source.Decoded;
				if ( source.Directory is null ) return (automation, (AwcMidiSequence)null);
				uint stream = automation.Sound.Stream & 0x1fffffff;
				var track = Array.Find( source.Directory.Tracks, entry => entry.Id == stream );
				var midi = track.Chunks is null ? null : await source.Directory.ReadMidiAsync( decoded ?? bank, track, token ).ConfigureAwait( false );
				return (automation, midi);
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal sealed record AutomationChild( IReadOnlyList<VehicleAudioCatalog.WeaponSoundNode> Nodes,
		IReadOnlyDictionary<uint, VehicleAudioCatalog.SynthSource> Synths );
	internal sealed record AutomationPlan( VehicleAudioCatalog.AutomationSound Definition, AutomationTimeline Timeline,
		IReadOnlyDictionary<uint, AutomationChild> Children );

	internal static async Task<AutomationPlan> ReadAutomationPlanAsync( MountArchive archive, uint sound, int sampleRate,
		float? playbackRate = null, int pattern = 0, CancellationToken token = default )
	{
		var (source, midi) = await ReadAutomationMidiAsync( archive, sound, token ).ConfigureAwait( false );
		if ( source is null ) return null;
		return await Task.Run( () =>
		{
			var timeline = midi is null ? null : new AutomationTimeline( midi, source, sampleRate, playbackRate ?? source.Sound.PlaybackRate, pattern );
			var children = new Dictionary<uint, AutomationChild>();
			var roots = (source.Notes ?? []).Select( note => note.Child ).Append( source.Sound.Fallback ).Where( id => id != 0 ).Distinct();
			foreach ( var root in roots )
			{
				token.ThrowIfCancellationRequested();
				var nodes = archive.ReadAudioSoundGraph( root );
				var synths = new Dictionary<uint, VehicleAudioCatalog.SynthSource>();
				foreach ( var node in nodes )
					if ( node.Kind == 18 && archive.FindSynthSource( node.Id ) is { } synth )
						synths.Add( node.Id, synth );
				children.Add( root, new( Array.AsReadOnly( nodes ),
					new System.Collections.ObjectModel.ReadOnlyDictionary<uint, VehicleAudioCatalog.SynthSource>( synths ) ) );
			}
			return new AutomationPlan( source.Sound, timeline, new System.Collections.ObjectModel.ReadOnlyDictionary<uint, AutomationChild>( children ) );
		}, token ).ConfigureAwait( false );
	}

	internal static async Task<AutomationSamplePlayer> OpenRecordedAutomationAsync( MountArchive archive, uint sound, int sampleRate,
		Func<AutomationTimeline.Note, VehicleAudioCatalog.SoundMix, VehicleAudioCatalog.SoundMix> resolveMix, CancellationToken token )
	{
		var plan = await ReadAutomationPlanAsync( archive, sound, sampleRate, token: token ).ConfigureAwait( false );
		if ( plan?.Timeline is not { } timeline ) return null;
		var samples = new Dictionary<uint, VehicleAudioCatalog.WeaponSample>();
		foreach ( uint root in timeline.Notes.Where( note => note.IsOn ).Select( note => note.Sound ).Where( id => id != 0 ).Distinct() )
		{
			if ( archive.FindWrappedAudioRecording( root ) is not { } sample )
				throw new NotSupportedException( $"Automation child 0x{root:x8} requires an unsupported sound graph." );
			samples.Add( root, sample );
		}

		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var recordings = new Dictionary<uint, AwcCueVoice>();
				var player = new AutomationSamplePlayer( timeline, sampleRate, recordings, note => resolveMix( note, samples[note.Sound].Mix ) );
				try
				{
					foreach ( var (root, sample) in samples )
					{
						token.ThrowIfCancellationRequested();
						var voice = await OpenSampleVoiceAsync( archive, sample, token ).ConfigureAwait( false )
							?? throw new InvalidDataException( $"Automation child 0x{root:x8} has no supported AWC voice." );
						recordings.Add( root, voice );
					}
					return player;
				}
				catch
				{
					await player.DisposeAsync().ConfigureAwait( false );
					throw;
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static Task<GranularEngineMixer> ReadGranularAsync( MountArchive archive, string model )
		=> Task.Run( async () =>
		{
			if ( archive.FindVehicleEngine( model ) is not { Profile: not null } wave ) return null;
			return await archive.GranularProfiles.GetAsync( new( wave.Bank, wave.Profile ),
				() => DecodeGranularAsync( archive, model, wave ) ).ConfigureAwait( false );
		} );

	internal static async Task<byte[][]> ReadEngineAsync( MountArchive archive, string game, string model )
	{
		await slots.WaitAsync().ConfigureAwait( false );
		try
		{
			return await Task.Run( () => DecodeRecordedAsync( archive, game, model ) ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	static async Task<GranularEngineMixer> DecodeGranularAsync( MountArchive archive, string model, VehicleAudioCatalog.Wave wave )
	{
		await slots.WaitAsync().ConfigureAwait( false );
		try
		{
			var profile = wave.Profile;
			var streams = profile.Channels.Select( channel => channel.Stream ).ToArray();
			using var bank = new BufferedStream( archive.OpenAudioBank( wave.Bank ), 8192 );
			var source = await ReadBankDirectoryAsync( bank, wave.Bank, archive.AudioBanks ).ConfigureAwait( false );
			using var clear = source.Decoded;
			if ( source.Directory is null ) throw new InvalidDataException( $"Could not open granular metadata for {model}." );
			var payload = clear ?? bank;
			var metadata = (await GranularWaveBank.ReadSelectedAsync( payload, source.Directory, streams ).ConfigureAwait( false ))
				.ToDictionary( stream => stream.Id );
			var channels = new GranularEngineMixer.Channel[streams.Length];
			for ( int i = 0; i < channels.Length; i++ )
			{
				var role = i < 2 ? GranularEngineMixer.Role.Acceleration : i < 4 ? GranularEngineMixer.Role.Coast : GranularEngineMixer.Role.Idle;
				float baseGain = i % 2 == 0 ? 0.35f : 0.25f;
				float gain = baseGain * MathF.Pow( 10f, profile.Channels[i].GainCentibels / 2000f );
				var location = i % 2 == 0 ? GranularEngineMixer.Source.Engine : GranularEngineMixer.Source.Exhaust;
				if ( !metadata.TryGetValue( streams[i] & 0x1fffffff, out var grains ) )
					throw new InvalidDataException( $"AWC stream {streams[i]:x8} has no grain table." );

#pragma warning disable CA2000
				using var track = AwcMonoTrack.TryOpen( payload, source.Directory, streams[i],
					() => archive.AudioBanks.GetProtectionKey( ReadDecoderKey ), clear is not null, archive.AudioBanks, wave.Bank );
#pragma warning restore CA2000
				if ( track is null ) throw new NotSupportedException( $"Cannot decode granular AWC stream {streams[i]:x8} for {model}." );
				channels[i] = await ReadGranularChannelAsync( track, grains, role, gain, location ).ConfigureAwait( false );
			}
			return new( 48000, profile.MinHertz, profile.MaxHertz, channels );
		}
		finally
		{
			slots.Release();
		}
	}

	static async Task<GranularEngineMixer.Channel> ReadGranularChannelAsync( AwcMonoTrack track, GranularWaveBank.Stream grains,
		GranularEngineMixer.Role role, float gain, GranularEngineMixer.Source location )
	{
		int bytes = checked(track.FrameCount * sizeof(short));
		var buffer = ArrayPool<byte>.Shared.Rent( bytes );
		try
		{
			const int readFrames = 4096;
			for ( int frame = 0; frame < track.FrameCount; )
			{
				int count = Math.Min( readFrames, track.FrameCount - frame );
				int read = await track.ReadFramesAsync( frame, buffer.AsMemory( frame * sizeof(short), count * sizeof(short) ) ).ConfigureAwait( false );
				if ( read <= 0 ) throw new EndOfStreamException( $"Truncated granular AWC track {grains.Id:x8}." );
				frame += read;
			}
			return new( grains, MemoryMarshal.Cast<byte, short>( buffer.AsSpan( 0, bytes ) ), track.SampleRate, role, gain, location );
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( buffer );
		}
	}

	static async Task<byte[][]> DecodeRecordedAsync( MountArchive archive, string game, string model )
	{
		if ( archive.FindVehicleEngine( model ) is not { } wave ) return null;
		uint?[] layers = [wave.Idle, wave.Accel, wave.Decel];
		ArchiveIndex.FileEntry[] banks = [wave.Bank, wave.AccelBank ?? wave.Bank, wave.DecelBank ?? wave.Bank];
		var result = new byte[layers.Length][];
		foreach ( var group in Enumerable.Range( 0, layers.Length ).Where( i => layers[i].HasValue ).GroupBy( i => banks[i] ) )
		{
			var indices = group.ToArray();
			var decoded = await ReadBankWavesAsync( archive, group.Key, game, model, indices.Select( i => layers[i].Value ).ToArray() ).ConfigureAwait( false );
			for ( int i = 0; i < indices.Length; i++ )
				result[indices[i]] = decoded[i];
		}
		if ( model.Equals( "adder", StringComparison.OrdinalIgnoreCase ) )
		{
			result[1] = Sustain( result[1], 3.25f );
			result[2] = Sustain( result[2], 2.50f );
		}
		return result;
	}

	internal static async Task<(byte[] Wave, bool Loop)[]> ReadHornAsync( MountArchive archive, string game, string name )
	{
		await slots.WaitAsync().ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var choices = new List<(int Index, byte[] Wave, bool Loop)>();
				foreach ( var bank in archive.FindVehicleHornBanks( name ) )
				{
					var waves = await ReadBankWavesAsync( archive, bank.File, game, name, bank.Streams ).ConfigureAwait( false );
					for ( int i = 0; i < waves.Length; i++ )
						choices.Add( (bank.Indices[i], waves[i], bank.Loops[i]) );
				}
				return choices.OrderBy( choice => choice.Index ).Select( choice => (choice.Wave, choice.Loop) ).ToArray();
			} ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static async Task<CueLayer[]> OpenLayeredDefaultHornAsync( MountArchive archive, string model, CancellationToken token )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var recordings = archive.FindLayeredDefaultHorn( model ) ?? [];
				var layers = new CueLayer[recordings.Length];
				int opened = 0;
				try
				{
					for ( ; opened < recordings.Length; opened++ )
					{
						var recording = recordings[opened];
						var voice = await OpenSampleVoiceAsync( archive, recording, token ).ConfigureAwait( false )
							?? throw new InvalidDataException( $"Could not open layered horn audio for {model}." );
						var mix = recording.Mix;
						float gain = MathF.Pow( 10f, (mix.Volume + SampleVariance( mix.VolumeVariance )) / 2000f );
						float pitch = MathF.Pow( 2f, (mix.Pitch + SampleVariance( mix.PitchVariance )) / 1200f );
						layers[opened] = new( voice, gain, pitch, [] );
						try
						{
							if ( voice.RecordingLoopStart is not { } start || voice.WaveFormat?.LoopPoint is not >= 0 || start >= voice.FrameCount )
								throw new NotSupportedException( $"Unsupported AWC loop bounds in the layered horn for {model}." );
							await voice.SetLoopAsync( start, voice.FrameCount, -1, token ).ConfigureAwait( false );
						}
						catch
						{
							await voice.DisposeAsync().ConfigureAwait( false );
							throw;
						}
					}
					return layers;
				}
				catch
				{
					for ( int i = 0; i < opened; i++ ) await layers[i].DisposeAsync().ConfigureAwait( false );
					throw;
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	static int SampleVariance( ushort variance ) => variance == 0 ? 0 : Random.Shared.Next( -variance, variance + 1 );

	internal static async Task<(byte[][] Waves, float[] Weights, double SilenceWeight)> ReadRoadPopVariationsAsync( MountArchive archive, string game, string name )
	{
		await slots.WaitAsync().ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var choices = archive.FindVehiclePopVariations( name, out double silenceWeight );
				var waves = new byte[choices.Length][];
				foreach ( var bank in choices.Select( (choice, index) => (choice.Stream, index, choice.Bank) ).GroupBy( choice => choice.Bank ) )
				{
					var entries = bank.ToArray();
					var decoded = await ReadBankWavesAsync( archive, bank.Key, game, name, entries.Select( entry => entry.Stream ).ToArray() ).ConfigureAwait( false );
					for ( int i = 0; i < entries.Length; i++ ) waves[entries[i].index] = decoded[i];
				}
				var weights = silenceWeight > 0 || choices.Any( choice => choice.Weight != choices[0].Weight )
					? choices.Select( choice => choice.Weight ).ToArray() : null;
				return (waves, weights, silenceWeight);
			} ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static byte[] MakeFreewheelLoop()
	{
		const int rate = 24_000;
		const int interval = rate / 18;
		const int samples = interval * 18;
		using var memory = new MemoryStream( 44 + samples * 2 );
		using var wav = new BinaryWriter( memory );
		wav.Write( "RIFF"u8 ); wav.Write( 36 + samples * 2 );
		wav.Write( "WAVEfmt "u8 ); wav.Write( 16 );
		wav.Write( (short)1 ); wav.Write( (short)1 ); wav.Write( rate );
		wav.Write( rate * 2 ); wav.Write( (short)2 ); wav.Write( (short)16 );
		wav.Write( "data"u8 ); wav.Write( samples * 2 );
		for ( int i = 0; i < samples; i++ )
		{
			float age = (i % interval) / (float)rate;
			float gain = i / interval % 2 == 0 ? 1f : 0.72f;
			float click = (MathF.Sin( age * MathF.Tau * 2900f ) + 0.4f * MathF.Sin( age * MathF.Tau * 4100f ))
				* MathF.Exp( -age * 850f );
			wav.Write( (short)(gain * click * 2200f) );
		}
		return memory.ToArray();
	}

	internal static async Task<byte[]> ReadBikeCueAsync( MountArchive archive, string game, string name, bool marine = false )
		=> (await ReadBikeCueRecordingAsync( archive, game, name, marine ).ConfigureAwait( false )).Wave;

	internal static async Task<(byte[] Wave, VehicleAudioCatalog.SoundMix Mix)> ReadBikeCueRecordingAsync(
		MountArchive archive, string game, string name, bool marine = false )
	{
		await slots.WaitAsync().ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				if ( archive.OpenVehicleBikeCue( name, marine ) is not { } cue ) return default((byte[], VehicleAudioCatalog.SoundMix));
				using var bank = new BufferedStream( cue.Bank, 8192 );
				if ( await TryReadPcmWaveAsync( bank, cue.Stream, cue.File, archive.AudioBanks ).ConfigureAwait( false ) is { } direct )
					return (direct, cue.Mix);
				bank.Position = 0;
				var waves = await ExportWavesAsync( bank, game, name, [cue.Stream] ).ConfigureAwait( false );
				return (waves[0], cue.Mix);
			} ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static async Task<AwcCueVoice> OpenBikeCueVoiceAsync( MountArchive archive, string name,
		bool marine = false, CancellationToken token = default )
		=> (await OpenVehicleRecordingAsync( archive, name, marine, token ).ConfigureAwait( false )).Voice;

	internal static async Task<AwcDirectory.Marker[]> ReadCueMarkersAsync( AwcCueVoice voice, CancellationToken token )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () => await voice.ReadMarkersAsync( token ).ConfigureAwait( false ), token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static async Task<(AwcCueVoice Voice, VehicleAudioCatalog.SoundMix Mix)> OpenVehicleRecordingAsync(
		MountArchive archive, string name, bool marine = false, CancellationToken token = default )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				int separator = name.LastIndexOf( "__", StringComparison.Ordinal );
				int engineLayer = !marine && separator >= 0 ? name.AsSpan( separator + 2 ) switch
				{
					"engine_idle" => 0,
					"engine_load" => 1,
					"engine_coast" => 2,
					_ => -1
				} : -1;
				if ( engineLayer >= 0 )
				{
					var engine = await OpenEngineLoopAsync( archive, name[..separator], engineLayer, token ).ConfigureAwait( false );
					return (engine, default);
				}
				if ( archive.OpenVehicleBikeCue( name, marine ) is not { } cue ) return default((AwcCueVoice, VehicleAudioCatalog.SoundMix));
				BufferedStream bank = null;
				try
				{
					bank = new BufferedStream( cue.Bank, 8192 );
					var source = await TryOpenCueVoiceAsync( bank, cue.Stream, cue.File, archive.AudioBanks, token ).ConfigureAwait( false );
					if ( source?.OwnsBank( bank ) == true ) bank = null;
					return (source, cue.Mix);
				}
				finally
				{
					bank?.Dispose();
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	static async ValueTask<AwcCueVoice> OpenEngineLoopAsync( MountArchive archive, string model, int layer, CancellationToken token )
	{
		if ( archive.FindVehicleEngine( model ) is not { } wave ) return null;
		var (bank, stream) = layer switch
		{
			0 => (wave.Bank, (uint?)wave.Idle),
			1 => (wave.AccelBank ?? wave.Bank, wave.Accel),
			_ => (wave.DecelBank ?? wave.Bank, wave.Decel)
		};
		if ( stream is not { } id ) return null;
		var voice = await OpenSampleVoiceAsync( archive, bank, id, token ).ConfigureAwait( false );
		if ( voice is null ) return null;
		try
		{
			if ( layer is 1 or 2 && model.Equals( "adder", StringComparison.OrdinalIgnoreCase ) &&
				voice is { Channels: 1, SampleRate: 48000 } )
			{
				uint start = layer == 1 ? 156000u : 120000u;
				if ( start + AdderExcerptFrames <= voice.FrameCount )
				{
					await voice.SetCrossfadedExcerptAsync( start, AdderExcerptFrames, AdderExcerptOverlapFrames, token ).ConfigureAwait( false );
					return voice;
				}
			}
			await voice.SetLoopAsync( voice.RecordingLoopStart ?? 0, voice.FrameCount, -1, token ).ConfigureAwait( false );
			return voice;
		}
		catch
		{
			await voice.DisposeAsync().ConfigureAwait( false );
			throw;
		}
	}

	static async Task<byte[]> TryReadPcmWaveAsync( Stream bank, uint stream, ArchiveIndex.FileEntry file, AwcBankCache cache )
	{
		var source = await TryOpenPcmAsync( bank, stream, file, cache ).ConfigureAwait( false );
		await using var decoded = source.Decoded;
		using var track = source.Track;
		return await ReadPcmWaveAsync( track ).ConfigureAwait( false );
	}

	internal sealed record CueLayer( AwcCueVoice Voice, float Gain, float Pitch,
		(uint Frame, uint Name, uint Value, uint Flags)[] Markers ) : IAsyncDisposable
	{
		public ValueTask DisposeAsync() => Voice.DisposeAsync();
	}

	internal static async Task<CueLayer[]> OpenVehicleCueLayersAsync( MountArchive archive, string model, string cue, CancellationToken token = default )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				string name = $"{model}__{cue}";
				var selected = cue is "backfire" or "limiter_pop"
					? archive.SelectRoadPopRecordings( model, cue, Random.Shared )
					: archive.SelectShiftRecordings( model, cue, Random.Shared );
				var layers = new CueLayer[selected.Length];
				int opened = 0;
				try
				{
					for ( ; opened < selected.Length; opened++ )
						layers[opened] = await OpenVehicleCueLayerAsync( archive, name, selected[opened], token ).ConfigureAwait( false );
					return layers;
				}
				catch
				{
					for ( int i = 0; i < opened; i++ ) await layers[i].DisposeAsync().ConfigureAwait( false );
					throw;
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	static async Task<CueLayer> OpenVehicleCueLayerAsync( MountArchive archive, string name,
		VehicleAudioCatalog.ShiftRecording layer, CancellationToken token )
	{
		var voice = await OpenSampleVoiceAsync( archive, layer.Sample, token ).ConfigureAwait( false )
			?? throw new NotSupportedException( $"Cannot stream the AWC recording for {name}." );
		try
		{
			if ( layer.Envelope is { } envelope ) voice.SetEnvelope( envelope, layer.Pitch );
			var markers = await voice.ReadMarkersAsync( token ).ConfigureAwait( false );
			return new( voice, layer.Gain, layer.Pitch,
				Array.ConvertAll( markers, marker => (marker.SampleOffset, marker.Name, marker.Value, marker.Flags) ) );
		}
		catch ( Exception error ) when ( error is IOException or InvalidDataException )
		{
			return new( voice, layer.Gain, layer.Pitch, [] );
		}
		catch
		{
			await voice.DisposeAsync().ConfigureAwait( false );
			throw;
		}
	}

	internal static async ValueTask<AwcCueVoice> TryOpenBlockedVoiceAsync( Stream bank, uint stream, CancellationToken token = default,
		AwcDirectory directory = null, uint[] outputTracks = null, Func<byte[]> readKey = null )
	{
		if ( directory is null )
		{
			if ( bank.Length < 16 ) return null;
			var signature = new byte[4];
			bank.Position = 0;
			await bank.ReadExactlyAsync( signature, token ).ConfigureAwait( false );
			if ( !signature.AsSpan().SequenceEqual( "ADAT"u8 ) && !signature.AsSpan().SequenceEqual( "TADA"u8 ) ) return null;
			directory = AwcDirectory.Read( bank );
		}
		if ( directory.Tracks.Length == 0 || directory.Tracks[0].Id != 0 ) return null;
		var layout = directory.ReadBlockLayout( bank );
		if ( layout is null ) return null;
		int[] channelOrder = outputTracks?.Select( id => Array.FindIndex( layout.Channels,
			channel => (channel.Id & 0x1fffffff) == (id & 0x1fffffff) ) ).ToArray();
		if ( channelOrder is not null && (channelOrder.Length is < 1 or > 16 || Array.Exists( channelOrder, index => index < 0 )) )
			return null;
		bool interleaved = stream == 0;
		int channel = channelOrder?[0] ?? (interleaved ? 0 : Array.FindIndex( layout.Channels, ch => (ch.Id & 0x1fffffff) == (stream & 0x1fffffff) && ch.Codec is 4 or 7 ));
		if ( channel < 0 ) return null;
		var format = layout.Channels[channel];
		var formats = channelOrder is not null ? channelOrder.Select( index => layout.Channels[index] ) : layout.Channels;
		if ( interleaved && ((channelOrder?.Length ?? layout.Channels.Length) > 16
			|| formats.Any( ch => ch.Codec != format.Codec || ch.SampleRate != format.SampleRate )) ) return null;
		var markerTrack = Array.Find( directory.Tracks, entry => entry.Id == (stream & 0x1fffffff) );
		ValueTask<AwcDirectory.Marker[]> ReadMarkers( CancellationToken cancellation )
			=> markerTrack.Chunks is null ? ValueTask.FromResult<AwcDirectory.Marker[]>( [] )
				: directory.ReadMarkersAsync( bank, markerTrack, cancellation );

		try
		{
			byte[] key = (directory.Flags & 0x80000) != 0 ? (readKey ?? ReadDecoderKey)() : null;
			if ( format.Codec == 7 )
			{
				if ( interleaved && formats.Any( ch => ch.Samples != format.Samples ) ) return null;
				var mpeg = await AwcBlockedMpeg.TryOpenAsync( bank, directory, key, token ).ConfigureAwait( false );
				if ( mpeg is null ) return null;
				return interleaved && (channelOrder?.Length ?? layout.Channels.Length) > 1
					? new AwcCueVoice( bank, new AwcInterleavedMpegPcm( mpeg, channelOrder ), ReadMarkers )
					: new AwcCueVoice( bank, new AwcMpegPcm( mpeg, channel ), ReadMarkers );
			}
			if ( format.Codec != 4 ) return null;
			var track = await AwcBlockedIma.TryOpenAsync( bank, directory, key, token ).ConfigureAwait( false );
			if ( track is not null && channelOrder is not null ) return new AwcCueVoice( bank, track, channelOrder, ReadMarkers );
			return track is null ? null : interleaved ? new AwcCueVoice( bank, track, ReadMarkers ) : new AwcCueVoice( bank, track, channel, ReadMarkers );
		}
		catch ( InvalidDataException )
		{
			return null;
		}
	}

	internal static async Task<AwcCueVoice> OpenHornVoiceAsync( MountArchive archive, string name, CancellationToken token = default, uint variantSeed = 0 )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var choices = archive.FindVehicleHornBanks( name ).SelectMany( group => group.Streams.Select( (stream, index) =>
					(File: group.File, Stream: stream, Index: group.Indices[index], Loop: group.Loops[index]) ) )
					.OrderBy( choice => choice.Index ).ToArray();
				if ( choices.Length == 0 )
				{
					archive.ReportUnsupportedHorn( name );
					return null;
				}
				var (file, stream, _, loop) = choices[variantSeed % (uint)choices.Length];
				BufferedStream bank = null;
				try
				{
					bank = new BufferedStream( archive.OpenAudioBank( file ), 8192 );
					var source = await TryOpenCueVoiceAsync( bank, stream, file, archive.AudioBanks, token ).ConfigureAwait( false );
					if ( source?.OwnsBank( bank ) == true ) bank = null;
					if ( source is { } voice && loop )
					{
						try
						{
							if ( voice.WaveFormat is not { LoopBegin: 0, LoopEnd: 0, PlayBegin: 0, PlayEnd: 0, LoopPoint: >= 0 } format
								|| (uint)format.LoopPoint >= voice.FrameCount )
								throw new NotSupportedException( $"Unsupported AWC loop bounds for horn {name}." );

							await voice.SetLoopAsync( (uint)format.LoopPoint, voice.FrameCount, -1, token ).ConfigureAwait( false );
						}
						catch
						{
							await voice.DisposeAsync().ConfigureAwait( false );
							throw;
						}
					}
					return source;
				}
				finally
				{
					bank?.Dispose();
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage( "Reliability", "CA2000",
		Justification = "Successful calls transfer the voice to the caller. The finally block disposes any decoder and decoded stream that the voice did not take." )]
	static async ValueTask<AwcCueVoice> TryOpenCueVoiceAsync( Stream bank, uint stream,
		ArchiveIndex.FileEntry file, AwcBankCache cache, CancellationToken token, uint[] outputTracks = null )
	{
		var source = await ReadBankDirectoryAsync( bank, file, cache, token ).ConfigureAwait( false );
		if ( source.Directory is null ) return default;
		var decoded = source.Decoded;
		var payload = decoded ?? bank;
		byte[] Key() => cache.GetProtectionKey( ReadDecoderKey );
		AwcInterleavedMonoPcm tracks = null;
		AwcMonoTrack track = null;
		try
		{
			AwcCueVoice voice;
			if ( source.Directory.Tracks.Length > 0 && source.Directory.Tracks[0].Id == 0 )
				voice = await TryOpenBlockedVoiceAsync( payload, stream, token, directory: source.Directory, outputTracks: outputTracks, readKey: Key ).ConfigureAwait( false );
			else if ( outputTracks is not null )
			{
				tracks = AwcInterleavedMonoPcm.TryOpen( payload, source.Directory, outputTracks, Key, decoded is not null, cache, file );
				if ( tracks is null ) return default;
				voice = new AwcCueVoice( payload, tracks );
				tracks = null;
			}
			else
			{
				track = AwcMonoTrack.TryOpen( payload, source.Directory, stream, Key, decoded is not null, cache, file );
				if ( track is null ) return default;
				voice = new AwcCueVoice( payload, track );
				track = null;
			}

			if ( voice is null ) return default;
			decoded = null;
			return voice;
		}
		catch ( InvalidDataException )
		{
			return default;
		}
		finally
		{
			tracks?.Dispose();
			track?.Dispose();
			decoded?.Dispose();
		}
	}

	internal static async Task<(AwcCueVoice Voice, VehicleAudioCatalog.StreamingSound Definition, VehicleAudioCatalog.WeaponSample[] Channels, StreamingGainCurve[][] GainCurves)>
		OpenStreamingSoundAsync( MountArchive archive, uint sound, CancellationToken token = default )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var definition = archive.FindStreamingSound( sound );
				if ( definition is null || definition.Children.Count == 0 )
					return default((AwcCueVoice, VehicleAudioCatalog.StreamingSound, VehicleAudioCatalog.WeaponSample[], StreamingGainCurve[][]));
				var channels = archive.ResolveStreamingChannels( definition, out var gainCurves );
				var voice = await OpenRecordingChannelsAsync( archive, channels, token ).ConfigureAwait( false );
				return (voice, definition, channels, gainCurves);
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	static async ValueTask<AwcCueVoice> OpenRecordingChannelsAsync( MountArchive archive, VehicleAudioCatalog.WeaponSample[] channels, CancellationToken token )
	{
		if ( channels.Length == 0 || Array.Exists( channels, channel => channel.Bank != channels[0].Bank ) ) return null;
		var file = channels[0].Bank;
		BufferedStream bank = null;
		try
		{
			bank = new BufferedStream( archive.OpenAudioBank( file ), 8192 );
			var source = await TryOpenCueVoiceAsync( bank, 0, file, archive.AudioBanks, token,
				channels.Select( channel => channel.Stream ).ToArray() ).ConfigureAwait( false );
			if ( source?.OwnsBank( bank ) == true ) bank = null;
			return source;
		}
		finally
		{
			bank?.Dispose();
		}
	}

	static async Task<(AwcMonoTrack Track, Stream Decoded)> TryOpenPcmAsync( Stream bank, uint stream, ArchiveIndex.FileEntry file, AwcBankCache cache )
	{
		var source = await ReadBankDirectoryAsync( bank, file, cache ).ConfigureAwait( false );
		if ( source.Directory is null ) return default;
		AwcMonoTrack track = null;
		try
		{
			track = AwcMonoTrack.TryOpen( source.Decoded ?? bank, source.Directory, stream,
				() => cache.GetProtectionKey( ReadDecoderKey ), source.Decoded is not null, cache, file );
			return track is null ? default : (track, source.Decoded);
		}
		catch ( InvalidDataException )
		{
			return default;
		}
		finally
		{
			if ( track is null ) source.Decoded?.Dispose();
		}
	}

	static async Task<(AwcDirectory Directory, Stream Decoded)> ReadBankDirectoryAsync( Stream bank, ArchiveIndex.FileEntry file, AwcBankCache cache, CancellationToken token = default )
	{
		var signature = new byte[4];
		if ( bank.Length < 16 ) return default;
		bank.Position = 0;
		await bank.ReadExactlyAsync( signature, token ).ConfigureAwait( false );
		try
		{
			if ( signature.AsSpan().SequenceEqual( "ADAT"u8 ) || signature.AsSpan().SequenceEqual( "TADA"u8 ) )
				return (AwcDirectory.Read( bank ), null);
			if ( bank.Length > AwcBankCache.MaxBankBytes || bank.Length % 4 != 0 ) return default;
			var decoded = await cache.GetAsync( file, bank, ReadDecoderKey, token ).ConfigureAwait( false );
			return (decoded.Directory, new MemoryStream( decoded.Bytes, writable: false ));
		}
		catch ( InvalidDataException )
		{
			return default;
		}
	}

	static async Task<byte[]> ReadPcmWaveAsync( AwcMonoTrack track )
	{
		if ( track is null || track.FrameCount > 512 * 1024 ) return null;

		var result = CreatePcmWave( track.FrameCount, 1, track.SampleRate );
		await track.ReadFramesAsync( 0, result.AsMemory( 44 ) ).ConfigureAwait( false );
		return result;
	}

	static async Task<byte[]> ReadBlockedImaWaveAsync( Stream bank, AwcDirectory directory, bool containerDecoded, AwcBankCache cache )
	{
		if ( containerDecoded || directory.Tracks.Length == 0 || directory.Tracks[0].Id != 0 ) return null;
		var layout = directory.ReadBlockLayout( bank );
		if ( layout.Channels.Any( ch => ch.Codec != 4 ) || layout.Channels.Length > 16 ) return null;
		int rate = layout.Channels[0].SampleRate;
		uint frames = layout.Channels.Max( ch => ch.Samples );
		if ( frames is 0 or > 512 * 1024 || rate == 0 || layout.Channels.Any( ch => ch.SampleRate != rate ) ) return null;

		byte[] key = (directory.Flags & 0x80000) != 0 ? cache.GetProtectionKey( ReadDecoderKey ) : null;
		var track = await AwcBlockedIma.TryOpenAsync( bank, directory, key ).ConfigureAwait( false );
		if ( track is null ) return null;
		var wave = CreatePcmWave( (int)frames, (short)layout.Channels.Length, rate );
		await track.ReadInterleavedAsync( 0, wave.AsMemory( 44 ) ).ConfigureAwait( false );
		return wave;
	}

	static byte[] CreatePcmWave( int frames, short channels, int rate )
	{
		short frameBytes = (short)(channels * sizeof(short));
		int dataLength = frameBytes * frames;
		var result = new byte[44 + dataLength];
		using var memory = new MemoryStream( result, writable: true );
		using var writer = new BinaryWriter( memory );
		writer.Write( "RIFF"u8 ); writer.Write( 36 + dataLength );
		writer.Write( "WAVEfmt "u8 ); writer.Write( 16 );
		writer.Write( (short)1 ); writer.Write( channels ); writer.Write( rate );
		writer.Write( frameBytes * rate ); writer.Write( frameBytes ); writer.Write( (short)16 );
		writer.Write( "data"u8 ); writer.Write( dataLength );
		return result;
	}

	internal static async Task<(VehicleAudioCatalog.WeaponSample Sample, byte[] Wave)[]> ReadWeaponSamplesAsync(
		MountArchive archive, string game, uint profile, int field )
		=> await ReadWeaponSamplesAsync( archive, game, () => archive.FindWeaponAudioSamples( profile, field ) ).ConfigureAwait( false );

	internal static async Task<byte[]> ReadWeaponSampleAsync( MountArchive archive, string game, uint sound )
	{
		var waves = await ReadWeaponSamplesAsync( archive, game, () =>
			archive.FindWeaponAudioSample( sound ) is { } sample ? [sample] : [] ).ConfigureAwait( false );
		return waves.Length == 0 ? null : waves[0].Wave;
	}

	internal static async Task<(AwcCueVoice Voice, VehicleAudioCatalog.WeaponSample Sample)> OpenWeaponSampleVoiceAsync(
		MountArchive archive, uint sound, CancellationToken token = default )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				if ( archive.FindWrappedAudioRecording( sound ) is not { } sample ) return default;
				return (await OpenSampleVoiceAsync( archive, sample, token ).ConfigureAwait( false ), sample);
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static async Task<StreamingSoundPcm> OpenRecordingLoopAsync( MountArchive archive, uint sound, CancellationToken token = default )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				if ( archive.FindRecordingLoop( sound ) is not { } source )
					throw new NotSupportedException( $"DAT54 loop {sound:x8} requires an unsupported child or loop control." );
				var voice = (source.Channels.Length == 1
					? await OpenSampleVoiceAsync( archive, source.Channels[0], token ).ConfigureAwait( false )
					: await OpenRecordingChannelsAsync( archive, source.Channels, token ).ConfigureAwait( false ))
					?? throw new NotSupportedException( $"Could not open the channel layout for DAT54 loop {sound:x8}." );
				try
				{
					if ( voice.RecordingLoopStart is not { } start )
						throw new NotSupportedException( $"DAT54 loop {sound:x8} requires unsupported AWC playback bounds." );
					int repeatCount = source.Loop.Count;
					if ( source.Loop.CountVariance > 0 )
						repeatCount = Random.Shared.Next( Math.Max( 0, repeatCount - source.Loop.CountVariance ), repeatCount + source.Loop.CountVariance + 1 );
					if ( repeatCount != 0 )
					{
						if ( start >= voice.FrameCount )
							throw new InvalidDataException( $"The AWC loop point for DAT54 loop {sound:x8} is outside its recording." );
						await voice.SetLoopAsync( start, voice.FrameCount, repeatCount, token ).ConfigureAwait( false );
					}
					var pcm = StreamingSoundPcm.Create( voice, source.Mix, source.Channels, source.GainCurves );
					var markers = await voice.ReadMarkersAsync( token ).ConfigureAwait( false );
					pcm.Markers = Array.ConvertAll( markers, marker => (marker.SampleOffset, marker.Name, marker.Value, marker.Flags) );
					return pcm;
				}
				catch
				{
					await voice.DisposeAsync().ConfigureAwait( false );
					throw;
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static Task<RandomizedLoopPcm> OpenRandomizedLoopAsync( MountArchive archive, uint sound, Random random, CancellationToken token, int parentPitch = 0 )
	{
		return Task.Run( () => archive.FindRandomizedRecordingLoop( sound ) is { } loop
			? new RandomizedLoopPcm( loop.Selection, loop.LoopMix with { Pitch = checked((short)(loop.LoopMix.Pitch + parentPitch)) },
				loop.SelectionMix, loop.Samples, random, Open ) : null, token );

		async Task<AwcCueVoice> Open( VehicleAudioCatalog.WeaponSample sample, CancellationToken cancellation )
		{
			await slots.WaitAsync( cancellation ).ConfigureAwait( false );
			try
			{
				return await Task.Run( async () => await OpenSampleVoiceAsync( archive, sample, cancellation ).ConfigureAwait( false ), cancellation )
					.ConfigureAwait( false );
			}
			finally
			{
				slots.Release();
			}
		}
	}

	internal static Task<TwinLoopSource> OpenSurfaceTwinLoopAsync( MountArchive archive, string role, string material, CancellationToken token = default )
		=> OpenTwinLoopAsync( archive, () => archive.FindSurfaceTwinLoop( role, material ), token );

	internal static Task<TwinLoopSource> OpenTwinLoopAsync( MountArchive archive, uint sound, CancellationToken token = default )
		=> OpenTwinLoopAsync( archive, () => archive.FindTwinLoop( sound ), token );

	static async Task<TwinLoopSource> OpenTwinLoopAsync( MountArchive archive,
		Func<(VehicleAudioCatalog.TwinLoopSound Timing, AudioCurveRelations.Curve Curve,
			VehicleAudioCatalog.WeaponSample First, VehicleAudioCatalog.WeaponSample Second)?> resolve, CancellationToken token )
	{
		await slots.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				if ( resolve() is not { } definition ) return null;
				var first = await OpenSampleVoiceAsync( archive, definition.First, token ).ConfigureAwait( false );
				if ( first is null ) return null;
				AwcCueVoice second = null;
				try
				{
					second = await OpenSampleVoiceAsync( archive, definition.Second, token ).ConfigureAwait( false );
					if ( second is null ) return null;
					await SetAuthoredLoop( first, token ).ConfigureAwait( false );
					await SetAuthoredLoop( second, token ).ConfigureAwait( false );
					return new TwinLoopSource( definition.Timing, definition.Curve, first, definition.First.Mix, second, definition.Second.Mix );
				}
				catch
				{
					var failed = second;
					second = null;
					if ( failed is not null ) await failed.DisposeAsync().ConfigureAwait( false );
					throw;
				}
				finally
				{
					if ( second is null ) await first.DisposeAsync().ConfigureAwait( false );
				}
			}, token ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}

		static async ValueTask SetAuthoredLoop( AwcCueVoice voice, CancellationToken token )
		{
			if ( voice.WaveFormat?.LoopPoint is >= 0 && voice.RecordingLoopStart is { } start && start < voice.FrameCount )
				await voice.SetLoopAsync( start, voice.FrameCount, -1, token ).ConfigureAwait( false );
		}
	}

	static ValueTask<AwcCueVoice> OpenSampleVoiceAsync( MountArchive archive, VehicleAudioCatalog.WeaponSample sample, CancellationToken token )
		=> OpenSampleVoiceAsync( archive, sample.Bank, sample.Stream, token );

	internal static async ValueTask<AwcCueVoice> OpenSampleVoiceAsync( MountArchive archive, ArchiveIndex.FileEntry file, uint stream, CancellationToken token )
	{
		BufferedStream bank = null;
		try
		{
			bank = new BufferedStream( archive.OpenAudioBank( file ), 8192 );
			var source = await TryOpenCueVoiceAsync( bank, stream, file, archive.AudioBanks, token ).ConfigureAwait( false );
			if ( source?.OwnsBank( bank ) == true ) bank = null;
			return source;
		}
		finally
		{
			bank?.Dispose();
		}
	}

	internal static async Task<(byte[][] Waves, float[] Weights, double SilenceWeight, (float Volume, float Pitch)[] Mix)> ReadWeaponLayerAsync(
		MountArchive archive, string game, uint cue, int layerIndex )
	{
		float[] weights = null;
		double silenceWeight = 0;
		int parentVolume = 0, parentPitch = 0;
		int[] trackCounts = null;
		VehicleAudioCatalog.StaticEnvelope[] envelopes = [];
		var waves = await ReadWeaponSamplesAsync( archive, game, () =>
		{
			uint sound = cue;
			if ( layerIndex >= 0 )
			{
				var layers = archive.FindWeaponAudioLayers( cue );
				if ( layerIndex >= layers.Length ) return [];
				var layer = layers[layerIndex];
				sound = layer.Sound;
				parentVolume = layer.ParentVolume;
				parentPitch = layer.ParentPitch;
				envelopes = layer.Envelopes;
			}
			if ( archive.FindWeaponAudioSample( sound ) is { } sample ) return [sample];
			var variants = archive.FindWeightedWeaponSamples( sound );
			silenceWeight = variants.Where( variant => variant.Samples.Length == 0 ).Sum( variant => (double)variant.Weight );
			var audible = variants.Where( variant => variant.Samples.Length > 0 ).ToArray();
			if ( silenceWeight > 0 || audible.Length > 1 && audible.Any( variant => variant.Weight != audible[0].Weight ) )
				weights = audible.Select( variant => variant.Weight ).ToArray();
			if ( audible.Any( variant => variant.Samples.Length > 1 ) )
				trackCounts = audible.Select( variant => variant.Samples.Length ).ToArray();
			return audible.SelectMany( variant => variant.Samples ).ToArray();
		} ).ConfigureAwait( false );
		float[] groupGain = null;
		if ( trackCounts is not null )
		{
			var grouped = new (VehicleAudioCatalog.WeaponSample Sample, byte[] Wave)[trackCounts.Length];
			groupGain = new float[trackCounts.Length];
			int first = 0;
			for ( int i = 0; i < trackCounts.Length; i++ )
			{
				grouped[i] = waves[first];
				groupGain[i] = 1f;
				if ( trackCounts[i] > 1 )
				{
					var wave = MixVariantTracks( waves.AsSpan( first, trackCounts[i] ), out groupGain[i] );
					if ( wave is null ) return ([], null, 0, null);
					grouped[i].Wave = wave;
				}
				first += trackCounts[i];
			}
			waves = grouped;
		}
		float sustain = 1f;
		foreach ( var shape in envelopes )
			sustain *= shape.SustainPercent / 100f;
		var mix = groupGain is not null || sustain != 1f || parentVolume != 0 || parentPitch != 0 || waves.Any( item => item.Sample.Mix.Volume != 0 || item.Sample.Mix.Pitch != 0 )
			? waves.Select( (item, i) => (Volume: sustain * (groupGain?[i] ?? 1f) * MathF.Pow( 10f, (parentVolume + item.Sample.Mix.Volume) / 2000f ),
				Pitch: MathF.Pow( 2f, (parentPitch + item.Sample.Mix.Pitch) / 1200f )) ).ToArray()
			: null;
		if ( envelopes.Any( shape => shape.HoldVariance > 0 ) )
		{
			var renderedVariants = new byte[waves.Length * 3][];
			var variedWeights = weights is null ? null : new float[renderedVariants.Length];
			var variedMix = mix is null ? null : new (float Volume, float Pitch)[renderedVariants.Length];
			for ( int i = 0; i < waves.Length; i++ )
			{
				for ( int j = 0; j < 3; j++ )
				{
					int index = i * 3 + j;
					renderedVariants[index] = RenderEnvelopes( waves[i].Wave, mix?[i].Pitch ?? 1f, j - 1 );
					if ( variedWeights is not null ) variedWeights[index] = weights[i] / 3f;
					if ( variedMix is not null ) variedMix[index] = mix[i];
				}
			}
			return renderedVariants.Any( wave => wave is null ) ? ([], null, 0, null) :
				(renderedVariants, variedWeights, silenceWeight, variedMix);
		}
		var rendered = waves.Select( (item, i) => RenderEnvelopes( item.Wave, mix?[i].Pitch ?? 1f, 0 ) ).ToArray();
		return rendered.Any( wave => wave is null ) ? ([], null, 0, null) : (rendered, weights, silenceWeight, mix);

		byte[] RenderEnvelopes( byte[] wave, float pitch, int holdChoice )
		{
			foreach ( var shape in envelopes )
			{
				wave = ApplyEnvelope( wave, shape with { HoldMilliseconds = shape.HoldMilliseconds + holdChoice * shape.HoldVariance }, pitch );
				if ( wave is null ) return null;
			}
			return wave;
		}
	}

	static byte[] MixVariantTracks( ReadOnlySpan<(VehicleAudioCatalog.WeaponSample Sample, byte[] Wave)> tracks, out float gain )
	{
		gain = 1f;
		var sources = new SoundData[tracks.Length];
		for ( int i = 0; i < tracks.Length; i++ )
		{
			var source = SoundData.FromWav( tracks[i].Wave );
			if ( source.Format != 1 || source.BitsPerSample != 16 || source.SampleRate == 0 ||
				source.Channels == 0 || source.PCMData.Length % (sizeof(short) * source.Channels) != 0 ||
				(i > 0 && source.Channels != sources[0].Channels) )
				return null;
			sources[i] = source;
		}
		ushort channels = sources[0].Channels;
		uint rate = sources.Max( source => source.SampleRate );
		int length = sources.Max( OutputFrames );
		var sum = new int[checked(length * channels)];
		foreach ( var source in sources )
		{
			var samples = MemoryMarshal.Cast<byte, short>( source.PCMData.AsSpan() );
			if ( source.SampleRate == rate )
			{
				for ( int i = 0; i < samples.Length; i++ )
					sum[i] += samples[i];
				continue;
			}
			int frames = samples.Length / channels;
			int outputFrames = OutputFrames( source );
			for ( int frame = 0; frame < outputFrames; frame++ )
			{
				long position = (long)frame * source.SampleRate;
				int left = (int)(position / rate);
				int right = Math.Min( left + 1, frames - 1 );
				double blend = (position % rate) / (double)rate;
				for ( int channel = 0; channel < channels; channel++ )
				{
					int a = samples[left * channels + channel];
					int b = samples[right * channels + channel];
					sum[frame * channels + channel] += (int)Math.Round( a + (b - a) * blend );
				}
			}
		}
		foreach ( int sample in sum )
			gain = MathF.Max( gain, Math.Abs( sample ) / (float)short.MaxValue );
		var pcm = new short[sum.Length];
		for ( int i = 0; i < pcm.Length; i++ )
			pcm[i] = (short)Math.Clamp( MathF.Round( sum[i] / gain ), short.MinValue, short.MaxValue );
		return WritePcm16( pcm, channels, rate );

		int OutputFrames( SoundData source ) =>
			checked((int)(((long)(source.PCMData.Length / sizeof(short) / channels) * rate + source.SampleRate - 1) / source.SampleRate));
	}

	static byte[] ApplyEnvelope( byte[] wave, VehicleAudioCatalog.StaticEnvelope envelope, float pitch )
	{
		var source = SoundData.FromWav( wave );
		if ( source.Format != 1 || source.BitsPerSample != 16 || !float.IsFinite( pitch ) || pitch <= 0f ) return null;
		var samples = MemoryMarshal.Cast<byte, short>( source.PCMData.AsSpan() );
		int frameCount = samples.Length / source.Channels;
		double framesPerMillisecond = source.SampleRate * (double)pitch / 1000.0;
		if ( envelope.AttackMilliseconds > 0 )
		{
			double attackFrames = Math.Max( 1, Math.Round( envelope.AttackMilliseconds * framesPerMillisecond ) );
			int attackEnd = (int)Math.Min( frameCount, attackFrames );
			for ( int frame = 0; frame < attackEnd; frame++ )
			{
				double t = attackFrames == 1 ? 1 : frame / (attackFrames - 1);
				ApplyGain( samples, frame, source.Channels, envelope.LinearAttack ? t : Math.Sin( t * Math.PI * 0.5 ) );
			}
		}
		if ( envelope.ReleaseMilliseconds == 0 )
			return envelope.AttackMilliseconds > 0 ? WritePcm16( samples, source.Channels, source.SampleRate ) : wave;
		int start = (int)Math.Min( frameCount, Math.Round( (envelope.AttackMilliseconds + envelope.HoldMilliseconds) * framesPerMillisecond ) );
		if ( start == frameCount )
			return envelope.AttackMilliseconds > 0 ? WritePcm16( samples, source.Channels, source.SampleRate ) : wave;
		double fadeFrames = Math.Max( 1, Math.Round( envelope.ReleaseMilliseconds * framesPerMillisecond ) );
		int end = (int)Math.Min( frameCount, start + fadeFrames );
		double tail = Math.Exp( -envelope.ReleaseScaling );
		for ( int frame = start; frame < end; frame++ )
		{
			double t = fadeFrames == 1 ? 1 : (frame - start) / (fadeFrames - 1);
			double gain;
			if ( envelope.EqualPowerRelease )
				gain = Math.Cos( t * Math.PI * 0.5 );
			else
				gain = tail == 1 ? 1 - t : Math.Clamp( (Math.Exp( -envelope.ReleaseScaling * t ) - tail) / (1 - tail), 0, 1 );
			ApplyGain( samples, frame, source.Channels, gain );
		}
		return WritePcm16( samples[..(end * source.Channels)], source.Channels, source.SampleRate );

		static void ApplyGain( Span<short> samples, int frame, ushort channels, double gain )
		{
			int offset = frame * channels;
			for ( int channel = 0; channel < channels; channel++ )
				samples[offset + channel] = (short)Math.Round( samples[offset + channel] * gain );
		}
	}

	static async Task<(VehicleAudioCatalog.WeaponSample Sample, byte[] Wave)[]> ReadWeaponSamplesAsync(
		MountArchive archive, string game, Func<VehicleAudioCatalog.WeaponSample[]> findSamples )
	{
		await slots.WaitAsync().ConfigureAwait( false );
		try
		{
			return await Task.Run( async () =>
			{
				var samples = findSamples();
				var waves = new (VehicleAudioCatalog.WeaponSample Sample, byte[] Wave)[samples.Length];
				foreach ( var group in samples.Select( (sample, index) => (sample, index) ).GroupBy( item => item.sample.Bank ) )
				{
					var entries = group.ToArray();
					var decoded = await ReadBankWavesAsync( archive, group.Key, game, group.Key.Stem,
						entries.Select( entry => entry.sample.Stream ).ToArray() ).ConfigureAwait( false );
					for ( int i = 0; i < entries.Length; ++i )
						waves[entries[i].index] = (entries[i].sample, decoded[i]);
				}
				return waves;
			} ).ConfigureAwait( false );
		}
		finally
		{
			slots.Release();
		}
	}

	internal static async Task<byte[][]> ReadBankWavesAsync( MountArchive archive, ArchiveIndex.FileEntry file, string game, string name, uint[] streams )
	{
		using var bank = new BufferedStream( archive.OpenAudioBank( file ), 8192 );
		var source = await ReadBankDirectoryAsync( bank, file, archive.AudioBanks ).ConfigureAwait( false );
		using var decoded = source.Decoded;
		var result = new byte[streams.Length][];
		var waves = new Dictionary<uint, byte[]>();
		var missing = new List<int>();
		for ( int i = 0; i < streams.Length; i++ )
		{
			uint stream = streams[i];
			if ( source.Directory is not null && !waves.TryGetValue( stream, out result[i] ) )
			{
				try
				{
					if ( stream == 0 )
					{
						result[i] = await ReadBlockedImaWaveAsync( decoded ?? bank, source.Directory, decoded is not null, archive.AudioBanks ).ConfigureAwait( false );
					}
					else
					{
						using var track = AwcMonoTrack.TryOpen( decoded ?? bank, source.Directory, stream,
							() => archive.AudioBanks.GetProtectionKey( ReadDecoderKey ), decoded is not null, archive.AudioBanks, file );
						result[i] = await ReadPcmWaveAsync( track ).ConfigureAwait( false );
					}
				}
				catch ( InvalidDataException )
				{
				}
				waves.Add( stream, result[i] );
			}
			if ( result[i] is null ) missing.Add( i );
		}
		if ( missing.Count > 0 )
		{
			bank.Position = 0;
			var exported = await ExportWavesAsync( bank, game, name, missing.Select( i => streams[i] ).ToArray() ).ConfigureAwait( false );
			for ( int i = 0; i < missing.Count; i++ )
				result[missing[i]] = exported[i];
		}
		return result;
	}

	static async Task<byte[][]> ExportWavesAsync( Stream bank, string game, string name, uint[] streams, CancellationToken token = default )
	{
		string executable = GtaV.ManagedReader.MountPaths.Resolve( "GTA_V_AUDIO_DECODER", "decoder.exe" );
		if ( string.IsNullOrWhiteSpace( executable ) || !System.IO.Path.IsPathFullyQualified( executable ) || !File.Exists( executable ) )
			throw new InvalidOperationException( "Set GTA_V_AUDIO_DECODER to the full path to the audio decoder executable." );
		var work = System.IO.Directory.CreateTempSubdirectory( "sbox-gtav-audio-" );
		try
		{
			string input = System.IO.Path.Combine( work.FullName, "bank.awc" );
			string output = System.IO.Path.Combine( work.FullName, "decoded" );
			await using ( var file = new FileStream( input, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true ) )
				await bank.CopyToAsync( file, 64 * 1024, token ).ConfigureAwait( false );

			var start = new ProcessStartInfo( executable ) { UseShellExecute = false, CreateNoWindow = true,
				RedirectStandardOutput = true, RedirectStandardError = true };
			foreach ( var arg in new[] { "awc", "export", input, output, "--wav", "--game", game } )
				start.ArgumentList.Add( arg );

			using var process = Process.Start( start ) ?? throw new IOException( "Could not start the GTA audio decoder." );
			using var deadline = CancellationTokenSource.CreateLinkedTokenSource( token );
			deadline.CancelAfter( TimeSpan.FromSeconds( 60 ) );
			var stdout = process.StandardOutput.ReadToEndAsync( deadline.Token );
			var stderr = process.StandardError.ReadToEndAsync( deadline.Token );
			try
			{
				await Task.WhenAll( process.WaitForExitAsync( deadline.Token ), stdout, stderr ).ConfigureAwait( false );
			}
			catch ( OperationCanceledException )
			{
				if ( !process.HasExited ) process.Kill( entireProcessTree: true );
				await process.WaitForExitAsync().ConfigureAwait( false );
				token.ThrowIfCancellationRequested();
				throw new TimeoutException( "The GTA audio decoder exceeded its time limit." );
			}

			if ( process.ExitCode != 0 ) throw new InvalidDataException( $"The GTA audio decoder failed for {name}: {stderr.Result.Trim()}" );
			var result = new byte[streams.Length][];
			var decodedStreams = new Dictionary<uint, byte[]>();
			for ( int i = 0; i < streams.Length; i++ )
			{
				uint stream = streams[i];
				if ( !decodedStreams.TryGetValue( stream, out var decoded ) )
				{
					string path = System.IO.Path.Combine( output, $"{stream:X8}.wav" );
					decoded = await File.ReadAllBytesAsync( path, token ).ConfigureAwait( false );
					decodedStreams.Add( stream, decoded );
				}
				result[i] = decoded;
			}
			return result;
		}
		finally
		{
			work.Delete( recursive: true );
		}
	}

	internal static byte[] ReadDecoderKey()
	{
		string path = GtaV.ManagedReader.MountPaths.Resolve( "GTA_V_AUDIO_CACHE", "gta5_enhanced_keys.bin" );
		var info = new FileInfo( path );
		if ( !info.Exists || info.Length is < 28 or > 1048576 )
			throw new InvalidDataException( "GTA_V_AUDIO_CACHE is unavailable." );
		var bytes = File.ReadAllBytes( path );
		if ( bytes.Length < 28 || BinaryPrimitives.ReadUInt32LittleEndian( bytes ) is not (3 or 4)
			|| BinaryPrimitives.ReadUInt64LittleEndian( bytes.AsSpan( bytes.Length - 24 ) ) != 4 )
			throw new InvalidDataException( "GTA_V_AUDIO_CACHE has an unsupported schema." );
		return bytes[^16..];
	}

	static byte[] Sustain( byte[] wave, float seconds )
	{
		var source = SoundData.FromWav( wave );
		if ( source.Format != 1 || source.BitsPerSample != 16 || source.Channels != 1 || source.SampleRate != 48000 )
			return wave;

		int start = (int)(seconds * source.SampleRate);
		var samples = MemoryMarshal.Cast<byte, short>( source.PCMData.AsSpan() );
		if ( start + AdderExcerptFrames > samples.Length ) return wave;

		var loop = samples.Slice( start + AdderExcerptOverlapFrames, AdderExcerptFrames - AdderExcerptOverlapFrames ).ToArray();
		for ( int i = 0; i < AdderExcerptOverlapFrames; i++ )
		{
			int tail = loop.Length - AdderExcerptOverlapFrames + i;
			loop[tail] = AwcCueVoice.BlendLoopSample( loop[tail], samples[start + i], i, AdderExcerptOverlapFrames );
		}

		return WritePcm16( loop, source.Channels, source.SampleRate );
	}

	static byte[] WritePcm16( ReadOnlySpan<short> samples, ushort channels, uint sampleRate )
	{
		var pcm = MemoryMarshal.AsBytes( samples );
		using var output = new MemoryStream( 44 + pcm.Length );
		using var writer = new BinaryWriter( output );
		writer.Write( "RIFF"u8 );
		writer.Write( 36 + pcm.Length );
		writer.Write( "WAVEfmt "u8 );
		writer.Write( 16 );
		writer.Write( (ushort)1 );
		writer.Write( channels );
		writer.Write( sampleRate );
		writer.Write( checked(sampleRate * channels * 2) );
		writer.Write( checked((ushort)(channels * 2)) );
		writer.Write( (ushort)16 );
		writer.Write( "data"u8 );
		writer.Write( pcm.Length );
		writer.Write( pcm );
		return output.ToArray();
	}
}
