using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Diagnostics;

namespace GtaV;

public sealed class GtaVehicleCueAudio : Component, Sandbox.Internal.IUpdateSubscriber
{
	static readonly Logger CueLog = new( nameof(GtaVehicleCueAudio) );
	public string ModelName { get; set; }
	public string Cue { get; set; }
	public uint HornVariantSeed { get; set; }
	public bool VehicleRecording { get; set; }
	public float RecordingDuration { get; private set; }
	public bool SurfaceRoll { get; set; }
	public bool ExactSurfaceMaterial { get; set; }
	public uint SynthSoundId { get; set; }
	public uint StreamingSoundId { get; set; }
	public uint LoopingSoundId { get; set; }
	public uint RecordedAutomationId { get; set; }
	public Func<(uint Sound, byte Key, byte Velocity, byte Mode, short Volume, ushort VolumeVariance, short Pitch, ushort PitchVariance),
		(short Volume, short Pitch)> RecordedNoteMix { get; set; }
	public Func<bool> CanStart { get; set; }
	public Func<Vector2> PlaybackControls { get; set; }
	public Action<uint, uint, uint, uint> MarkerReached { get; set; }
	double deadline;
	readonly CancellationTokenSource lifetime = new();
	Task<(AwcCueVoice Voice, float Gain, float Pitch, (uint Frame, uint Name, uint Value, uint Flags)[] Markers)> request;
	Task<VehicleAudioDecoder.TwinLoopSource> twinRequest;
	Task<SurfaceSkidPcm> skidRequest;
	Task<SynthPcmVoice> synthRequest;
	Task<AutomationSamplePlayer> automationRequest;
	Task<StreamingSoundPcm> streamingRequest;
	Task<VehicleAudioDecoder.CueLayer[]> shiftRequest;
	ImmutableDictionary<uint, float> streamingParameters = ImmutableDictionary<uint, float>.Empty;
	SynthPcmVoice synthVoice;
	Component emitter;
	Component[] shiftEmitters;
	bool shiftStartPending;
	PropertyDescription deferPlayback;
	PropertyDescription preparedAudio;
	PropertyDescription finished;
	PropertyDescription failed;
	PropertyDescription volumeControl;
	PropertyDescription pitchControl;
	MethodDescription stopPlayback;
	MethodDescription seekPlayback;
	float sourcePitch = 1f;

	protected override void OnStart()
	{
		deadline = SurfaceRoll || (VehicleRecording && Cue is ("engine_idle" or "engine_load" or "engine_coast")) ? double.PositiveInfinity : Time.Now + 0.65;
		if ( Sandbox.Mounting.Directory.Get( "gtav" ) is not GtaMount mount ) return;
		const string skidPrefix = "surface_skid_";
		if ( StreamingSoundId != 0 )
			streamingRequest = mount.ReadStreamingSoundAsync( StreamingSoundId, lifetime.Token );
		else if ( LoopingSoundId != 0 )
			streamingRequest = mount.ReadRecordingLoopAsync( LoopingSoundId, lifetime.Token );
		else if ( RecordedAutomationId != 0 && RecordedNoteMix is { } resolve )
			automationRequest = mount.ReadRecordedAutomationAsync( RecordedAutomationId, (note, mix) =>
			{
				var result = resolve( (note.Sound, note.Key, note.Velocity, note.Mode, mix.Volume, mix.VolumeVariance, mix.Pitch, mix.PitchVariance) );
				return new( result.Volume, 0, result.Pitch, 0 );
			}, lifetime.Token );
		else if ( SynthSoundId != 0 )
			synthRequest = mount.ReadSynthPcmAsync( SynthSoundId, lifetime.Token );
		else if ( SurfaceRoll )
			twinRequest = mount.ReadSurfaceTwinLoopAsync( "roll", Cue, lifetime.Token );
		else if ( Cue?.StartsWith( skidPrefix, StringComparison.Ordinal ) == true )
		{
			deadline = double.PositiveInfinity;
			skidRequest = mount.ReadSurfaceSkidAsync( Cue[skidPrefix.Length..], ExactSurfaceMaterial, lifetime.Token );
		}
		else if ( VehicleRecording && !string.IsNullOrEmpty( ModelName ) && Cue is not ("backfire" or "limiter_pop") )
			request = PrepareAsync( mount.ReadVehicleRecordingAsync( ModelName, Cue, lifetime.Token ), lifetime.Token );
		else if ( !string.IsNullOrEmpty( ModelName ) )
			shiftRequest = mount.ReadVehicleCueLayersAsync( ModelName, Cue, lifetime.Token );
		else
			request = PrepareAsync( mount.ReadHornPcmAsync( Cue, lifetime.Token, HornVariantSeed ), lifetime.Token );
	}

	static async Task<(AwcCueVoice Voice, float Gain, float Pitch, (uint Frame, uint Name, uint Value, uint Flags)[] Markers)>
		PrepareAsync( Task<(AwcCueVoice Voice, float Gain, float Pitch)> source, CancellationToken token )
	{
		var (voice, gain, pitch) = await source.ConfigureAwait( false );
		if ( voice is null ) return (null, gain, pitch, []);
		try
		{
			var markers = await VehicleAudioDecoder.ReadCueMarkersAsync( voice, token ).ConfigureAwait( false );
			return (voice, gain, pitch, Array.ConvertAll( markers, marker => (marker.SampleOffset, marker.Name, marker.Value, marker.Flags) ));
		}
		catch ( Exception error ) when ( error is System.IO.IOException or System.IO.InvalidDataException )
		{
			return (voice, gain, pitch, []);
		}
		catch
		{
			await voice.DisposeAsync().ConfigureAwait( false );
			throw;
		}
	}

	protected override void OnUpdate()
	{
		if ( shiftEmitters is { } outputs )
		{
			if ( Array.Exists( outputs, output => !output.IsValid() || failed.GetValue( output ) is true ) ||
				Array.TrueForAll( outputs, output => finished.GetValue( output ) is true ) )
				GameObject.Destroy();
			else if ( shiftStartPending )
			{
				if ( Time.Now >= deadline || CanStart?.Invoke() == false ||
					Array.Exists( outputs, output => finished.GetValue( output ) is true ) )
					GameObject.Destroy();
				else if ( Array.TrueForAll( outputs, output => preparedAudio.GetValue( output ) is true ) )
				{
					foreach ( var output in outputs ) deferPlayback.SetValue( output, false );
					shiftStartPending = false;
				}
			}
			return;
		}
		if ( emitter.IsValid() )
		{
			if ( finished.GetValue( emitter ) is true || failed.GetValue( emitter ) is true ) GameObject.Destroy();
			else if ( PlaybackControls is { } controls )
			{
				var input = controls();
				volumeControl?.SetValue( emitter, input.x );
				pitchControl?.SetValue( emitter, sourcePitch * input.y );
			}
			return;
		}
		if ( CanStart?.Invoke() == false )
		{
			GameObject.Destroy();
			return;
		}
		if ( shiftRequest is { } shift )
		{
			if ( Time.Now < deadline )
			{
				if ( !shift.IsCompleted ) return;
				if ( shift is { IsCompletedSuccessfully: true, Result: { Length: > 0 } layers } && StartShiftLayers( layers ) ) return;
			}
			GameObject.Destroy();
			return;
		}
		if ( streamingRequest is { } streaming )
		{
			if ( !streaming.IsCompleted ) return;
			if ( streaming is { IsCompletedSuccessfully: true, Result: { } pcm } )
			{
				pcm.SetParameters( streamingParameters );
				var loop = pcm.RecordingLoop;
				if ( !pcm.HasParameters || StartVoice( pcm.SampleRate, pcm.Channels, 1f, pcm.ReadAsync, pcm.SeekAsync,
					pcm.Markers, loop is { } interval ? (interval.Start, interval.End) : null, pcm.Pitch, loop?.RepeatCount ?? -1 ) )
					return;
			}
			GameObject.Destroy();
			return;
		}
		if ( (request is { IsCompleted: false } || twinRequest is { IsCompleted: false } || synthRequest is { IsCompleted: false }
			|| skidRequest is { IsCompleted: false } || automationRequest is { IsCompleted: false }) && Time.Now < deadline ) return;
		if ( skidRequest is { IsCompletedSuccessfully: true, Result: { } skidSource } && Time.Now < deadline )
		{
			if ( skidSource.LayerCount == 0 ) return;
			if ( StartVoice( SurfaceSkidPcm.SampleRate, 1, 0f, skidSource.ReadAsync, pcmPlaybackGain: SurfaceSkidPcm.PcmPlaybackGain ) ) return;
		}
		if ( automationRequest is { IsCompletedSuccessfully: true, Result: { } automation } && Time.Now < deadline
			&& StartVoice( automation.SampleRate, 1, 1f, automation.ReadAsync, automation.SeekAsync ) ) return;
		if ( synthRequest is { IsCompletedSuccessfully: true, Result: { } synth } && Time.Now < deadline
			&& StartVoice( synth.SampleRate, 1, 1f, synth.ReadAsync ) )
		{
			synthVoice = synth;
			return;
		}
		if ( twinRequest is { IsCompletedSuccessfully: true, Result: { } pair } && Time.Now < deadline )
		{
			try
			{
				var pcm = new TwinLoopPcm( pair, new Random() );
				if ( StartVoice( pcm.SampleRate, 1, 0f, pcm.ReadAsync ) ) return;
			}
			catch ( NotSupportedException error )
			{
				CueLog.Warning( error, $"Could not start the GTA tire cue {Cue}." );
			}
		}
		if ( request is { IsCompletedSuccessfully: true } && Time.Now < deadline )
		{
			var (voice, gain, pitch, markers) = request.Result;
			if ( VehicleRecording && voice is not null ) RecordingDuration = voice.FrameCount / (voice.SampleRate * pitch);
			if ( voice is not null && StartVoice( voice.SampleRate, voice.Channels, gain, voice.ReadAsync,
				(frame, token) => voice.SeekAsync( frame, token ).AsTask(), markers, voice.ContinuousLoop, pitch ) ) return;
		}
		GameObject.Destroy();
	}

	protected override void OnDestroy()
	{
		var stop = shiftEmitters is { } outputs
			? System.Threading.Tasks.Task.WhenAll( outputs.Select( RequestWorkerStop ) ) : RequestWorkerStop( emitter );
		_ = CloseSourceAsync( request, twinRequest, skidRequest, synthRequest, automationRequest, streamingRequest, shiftRequest, stop, lifetime );
		request = null;
		twinRequest = null;
		skidRequest = null;
		synthRequest = null;
		automationRequest = null;
		streamingRequest = null;
		shiftRequest = null;
		synthVoice = null;
	}

	Task RequestWorkerStop( Component output )
	{
		try
		{
			if ( output is not null && stopPlayback?.Invoke( output ) is Task stop ) return stop;
		}
		catch ( Exception error )
		{
			CueLog.Warning( error, "Could not request a stop for the GTA audio worker." );
		}
		return System.Threading.Tasks.Task.CompletedTask;
	}

	bool StartShiftLayers( VehicleAudioDecoder.CueLayer[] layers )
	{
		shiftEmitters = new Component[layers.Length];
		shiftStartPending = layers.Length > 1;
		for ( int i = 0; i < layers.Length; i++ )
		{
			var layer = layers[i];
			var voice = layer.Voice;
			emitter = null;
			bool started = StartVoice( voice.SampleRate, voice.Channels, layer.Gain, voice.ReadAsync,
				(frame, token) => voice.SeekAsync( frame, token ).AsTask(), layer.Markers, voice.ContinuousLoop, pitch: layer.Pitch, deferStart: shiftStartPending );
			shiftEmitters[i] = emitter;
			if ( !started ) return false;
		}
		return true;
	}

	public bool TrySetSynthParameter( uint parameter, float value ) => synthVoice?.SetParameter( parameter, value ) == true;

	public void SetStreamingParameter( uint parameter, float value )
	{
		ArgumentOutOfRangeException.ThrowIfZero( parameter );
		if ( !float.IsFinite( value ) ) throw new ArgumentOutOfRangeException( nameof(value) );
		streamingParameters = streamingParameters.SetItem( parameter, value );
		if ( streamingRequest is { IsCompletedSuccessfully: true, Result: { } pcm } )
			pcm.SetParameters( streamingParameters );
	}

	public bool TrySeekStreamingFrame( uint frame ) =>
		emitter.IsValid() && streamingRequest is { IsCompletedSuccessfully: true, Result: { } pcm } &&
		frame <= pcm.FrameCount && seekPlayback?.Invoke( emitter, [frame] ) is true;

	static async Task CloseSourceAsync( Task<(AwcCueVoice Voice, float Gain, float Pitch,
		(uint Frame, uint Name, uint Value, uint Flags)[] Markers)> pending, Task<VehicleAudioDecoder.TwinLoopSource> twin, Task<SurfaceSkidPcm> skid,
		Task<SynthPcmVoice> synth, Task<AutomationSamplePlayer> automation, Task<StreamingSoundPcm> streaming,
		Task<VehicleAudioDecoder.CueLayer[]> shift, Task stop, CancellationTokenSource lifetime )
	{
		using ( lifetime )
		{
			try
			{
				try
				{
					var cancel = lifetime.CancelAsync();
					await System.Threading.Tasks.Task.WhenAll( cancel, stop ?? System.Threading.Tasks.Task.CompletedTask ).ConfigureAwait( false );
				}
				catch ( Exception error )
				{
					CueLog.Warning( error, "Could not stop the GTA audio worker cleanly." );
				}
				if ( automation is not null && await automation.ConfigureAwait( false ) is { } player )
					await player.DisposeAsync().ConfigureAwait( false );
				if ( streaming is not null && await streaming.ConfigureAwait( false ) is { } pcm )
					await pcm.DisposeAsync().ConfigureAwait( false );
				if ( shift is not null && await shift.ConfigureAwait( false ) is { } layers )
					foreach ( var layer in layers ) await layer.DisposeAsync().ConfigureAwait( false );
				if ( synth is not null ) await synth.ConfigureAwait( false );
				if ( skid is not null && await skid.ConfigureAwait( false ) is { } skidPcm )
					await skidPcm.DisposeAsync().ConfigureAwait( false );
				if ( twin is not null && await twin.ConfigureAwait( false ) is { } pair )
					await pair.DisposeAsync().ConfigureAwait( false );
				if ( pending is null ) return;
				var result = await pending.ConfigureAwait( false );
				if ( result.Voice is { } voice ) await voice.DisposeAsync().ConfigureAwait( false );
			}
			catch ( OperationCanceledException ) when ( lifetime.IsCancellationRequested ) { }
			catch ( Exception error )
			{
				CueLog.Warning( error, "Could not close the GTA audio cue." );
			}
		}
	}

	bool StartVoice( int sampleRate, int channelCount, float gain, Func<short[], int, CancellationToken, Task<int>> readFrames,
		Func<uint, CancellationToken, Task> seekFrames = null, (uint Frame, uint Name, uint Value, uint Flags)[] markers = null,
		(uint Start, uint End)? sourceLoop = null, float pitch = 1f, int loopRepeatCount = -1, bool deferStart = false, float pcmPlaybackGain = 1f )
	{
		var type = Game.TypeLibrary.GetType( "Smod.ProceduralAudioEmitter", exactFullName: true );
		var read = type?.GetProperty( "ReadFramesAsync" );
		var seek = type?.GetProperty( "SeekFramesAsync" );
		var sourceMarkers = type?.GetProperty( "SourceMarkers" );
		var notify = type?.GetProperty( "MarkerReached" );
		finished = type?.GetProperty( "Finished" );
		failed = type?.GetProperty( "Failed" );
		var rate = type?.GetProperty( "SampleRate" );
		var channels = type?.GetProperty( "Channels" );
		var volume = type?.GetProperty( "Volume" );
		var playbackGain = type?.GetProperty( "PcmPlaybackGain" );
		volumeControl = volume;
		pitchControl = type?.GetProperty( "Pitch" );
		seekPlayback = type?.GetMethod( "TrySeekFrame" );
		var fade = type?.GetProperty( "FadeInSeconds" );
		stopPlayback = type?.GetMethod( "StopPlaybackAsync" );
		deferPlayback = type?.GetProperty( "DeferPlayback" );
		preparedAudio = type?.GetProperty( "HasPreparedAudio" );
		if ( read is null || finished is null || failed is null || rate is null || channels is null || volume is null )
			return false;

		if ( sampleRate < 1024 ) return false;
		if ( pcmPlaybackGain != 1f && playbackGain is null ) return false;
		if ( deferStart && (deferPlayback is null || preparedAudio is null) ) return false;
		emitter = Components.Create( type );
		if ( !emitter.IsValid() ) return false;
		if ( deferStart ) deferPlayback.SetValue( emitter, true );
		read.SetValue( emitter, readFrames );
		seek?.SetValue( emitter, seekFrames );
		sourceMarkers?.SetValue( emitter, markers );
		type.GetProperty( "SourceLoop" )?.SetValue( emitter, sourceLoop );
		type.GetProperty( "SourceLoopRepeatCount" )?.SetValue( emitter, loopRepeatCount );
		notify?.SetValue( emitter, (Action<uint, uint, uint, uint>)((frame, name, value, flags) => MarkerReached?.Invoke( frame, name, value, flags )) );
		rate.SetValue( emitter, sampleRate );
		playbackGain?.SetValue( emitter, pcmPlaybackGain );
		channels.SetValue( emitter, channelCount );
		sourcePitch = pitch;
		bool shift = Cue?.StartsWith( "shift_", StringComparison.Ordinal ) == true;
		var initial = PlaybackControls?.Invoke();
		pitchControl?.SetValue( emitter, pitch * (initial?.y ?? 1f) );
		volume.SetValue( emitter, initial?.x ?? (shift ? gain * 0.5f : gain) );
		if ( shift ) fade?.SetValue( emitter, 0.015f );
		else if ( PlaybackControls is not null ) fade?.SetValue( emitter, 0.08f );
		return true;
	}
}
