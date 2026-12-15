using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class VehicleAudioCatalog
{
	internal readonly record struct WeaponAudioSettings( ArchiveIndex.FileEntry Source, ReadOnlyMemory<byte> Data );
	internal readonly record struct WeaponSoundProfile( uint Id, ArchiveIndex.FileEntry Source, ReadOnlyMemory<byte> Data );
	readonly Dictionary<uint, WeaponAudioSettings> weaponAudioSettings = new();
	readonly Dictionary<uint, WeaponSoundProfile> weaponSoundProfiles = new();
	readonly Dictionary<uint, WeaponAudioSettings> meleeAudioSettings = new();

	internal WeaponAudioSettings? FindWeaponSettings( uint id )
		=> weaponAudioSettings.TryGetValue( id, out var settings ) ? settings : null;

	internal WeaponSoundProfile[] FindWeaponSoundProfiles( uint id )
	{
		if ( !weaponAudioSettings.TryGetValue( id, out var settings ) ) return [];
		var data = settings.Data.Span;
		int count = ReadWeaponSoundProfileCount( data );
		if ( count < 0 ) return [];

		var profiles = new List<WeaponSoundProfile>();
		var seen = new HashSet<uint>();
		Add( Word( data[4..] ) );
		for ( int i = 0; i < count; i++ )
			Add( Word( data[(16 + i * 8)..] ) );
		return profiles.ToArray();

		void Add( uint id )
		{
			if ( seen.Add( id ) && weaponSoundProfiles.TryGetValue( id, out var profile ) )
				profiles.Add( profile );
		}
	}

	static int ReadWeaponSoundProfileCount( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 12 ) return -1;
		uint count = Word( data[8..] );
		return count <= (data.Length - 12) / 8 ? (int)count : -1;
	}
	internal readonly record struct WeaponSample( uint Sound, ArchiveIndex.FileEntry Bank, uint Stream, SoundMix Mix = default );
	internal readonly record struct WeaponSoundNode( uint Id, byte Kind, IReadOnlyList<uint> Children, WeaponSample? Sample, SoundMix Mix,
		WrapperSound Wrapper = null );
	internal sealed record SurfaceSound( uint Root, IReadOnlyList<WeaponSoundNode> Nodes );
	internal readonly record struct SoundMix( short Volume, ushort VolumeVariance, short Pitch, ushort PitchVariance );
	internal readonly record struct WeaponAudioLayer( uint Root, int Index, uint Sound, int ParentVolume, int ParentPitch, StaticEnvelope[] Envelopes );
	internal readonly record struct WeaponFireRetrigger( WeaponAudioLayer[] Start, WeaponAudioLayer[] Repeat, WeaponAudioLayer[] Stop, float Interval, ushort PitchVariance );
	internal readonly record struct StaticEnvelope( int AttackMilliseconds, int HoldMilliseconds, int ReleaseMilliseconds, float ReleaseScaling,
		int HoldVariance = 0, bool EqualPowerRelease = false, byte SustainPercent = 100, bool LinearAttack = false );
	internal readonly record struct SoundVariation( uint Sound, float Weight );
	internal sealed record RandomizedSound( byte HistoryIndex, ReadOnlyMemory<byte> History, SoundVariation[] Variations );
	internal readonly record struct AutomationOutput( int Channel, uint Parameter );
	internal sealed record AutomationSound( uint Fallback, float PlaybackRate, float PlaybackRateVariance, uint PlaybackRateParameter,
		uint NoteMap, uint Container, uint Stream, AutomationOutput[] Outputs );
	internal readonly record struct AutomationNote( byte FirstNote, byte LastNote, byte Mode, uint Child );
	internal sealed record AutomationSource( AutomationSound Sound, ArchiveIndex.FileEntry Bank, AutomationNote[] Notes );
	internal readonly record struct SynthBinding( uint Variable, uint Parameter, float Value );
	internal sealed record ModularSynth( uint Program, uint Preset, float DurationLimit, int VirtualisationMode, uint TrackCount,
		uint[] Tracks, SynthBinding[] Bindings );
	internal sealed record SynthSource( ModularSynth Sound, SynthRelCatalog.Program Program, SynthRelCatalog.Preset Preset );
	internal sealed record SynthCue( SynthSource Source, IReadOnlyList<SoundParameterRelation> Controls );
	internal readonly record struct SoundEnvelope( ushort Attack, ushort AttackVariance, ushort Decay, ushort DecayVariance,
		byte Sustain, byte SustainVariance, int Hold, ushort HoldVariance, int Release, int ReleaseVariance, uint Child,
		uint AttackCurve, uint DecayCurve, uint ReleaseCurve, bool HasParameters, int Mode, uint OutputParameter );
	internal readonly record struct RetriggeredSound( short Count, ushort CountVariance, ushort Delay,
		ushort DelayVariance, uint CountParameter, uint DelayParameter, uint Start, uint Repeat, uint Stop );
	internal readonly record struct LoopingSound( short Count, short CountVariance, short LoopPoint, uint Child, uint CountParameter );
	internal sealed record StreamingSound( int Duration, IReadOnlyList<uint> Children, SoundMix Mix );
	internal readonly record struct CollapsingStereoSound( uint Left, uint Right, float MinDistance, float MaxDistance,
		uint MinDistanceParameter, uint MaxDistanceParameter, uint CrossfadeOverrideParameter,
		uint LeftPanParameter, uint RightPanParameter, float RelativePanDamping, uint PanDampingParameter, byte Mode );
	internal readonly record struct WrapperVariable( uint Name, byte Value );
	internal sealed record WrapperSound( uint Child, int LastPlayTime, uint Fallback, short MinRepeatTime, IReadOnlyList<WrapperVariable> Variables );
	readonly Dictionary<uint, WrapperSound> wrappers = new();
	internal WrapperSound FindWrapper( uint id ) => wrappers.GetValueOrDefault( id );
	internal readonly record struct ConditionalSound( uint WhenTrue, uint WhenFalse, uint Variable, byte Comparison, float Value, uint RightVariable );
	readonly Dictionary<uint, ConditionalSound> conditionalSounds = new();
	internal sealed record SoundSwitch( uint Parameter, uint[] Branches )
	{
		internal uint Select( float value )
			=> value >= 0 && value < Branches.Length && value == MathF.Truncate( value ) ? Branches[(int)value] : 0;
	}
	readonly Dictionary<uint, SoundSwitch> soundSwitches = new();
	internal ConditionalSound? FindConditionalSound( uint id ) => conditionalSounds.TryGetValue( id, out var condition ) ? condition : null;
	internal readonly record struct TwinLoopSound( ushort MinSwapTime, ushort MaxSwapTime, ushort MinCrossfadeTime, ushort MaxCrossfadeTime,
		uint CrossfadeCurve, uint MinSwapParameter, uint MaxSwapParameter, uint MinCrossfadeParameter, uint MaxCrossfadeParameter );
	readonly Dictionary<uint, TwinLoopSound> twinLoops = new();
	internal TwinLoopSound? FindTwinLoop( uint id ) => twinLoops.TryGetValue( id, out var loop ) ? loop : null;
	readonly Dictionary<uint, RandomizedSound> randomizedSounds = new();
	readonly Dictionary<uint, AutomationSound> automationSounds = new();
	readonly Dictionary<uint, AutomationNote[]> automationNotes = new();
	readonly Dictionary<uint, ModularSynth> modularSynths = new();
	readonly Dictionary<uint, SoundParameterRelation> parameterRelations = new();
	readonly Lazy<SynthRelCatalog> synths;
	readonly Dictionary<uint, SoundEnvelope> soundEnvelopes = new();
	readonly Dictionary<uint, RetriggeredSound> retriggeredSounds = new();
	readonly Dictionary<uint, LoopingSound> loopingSounds = new();
	readonly Dictionary<uint, StreamingSound> streamingSounds = new();
	readonly Dictionary<uint, CollapsingStereoSound> collapsingStereoSounds = new();
	readonly Dictionary<uint, SoundCurve> soundCurves = new();
	readonly Dictionary<uint, SoundMix> soundMixes = new();

	internal enum SoundCurveKind : byte
	{
		Linear = 2,
		EqualPower = 5,
		DecayingExponential = 8,
		DecayingSquaredExponential = 9,
		Sine = 10
	}

	internal readonly record struct SineCurve( float StartPhase, float EndPhase, float Frequency, float VerticalScaling, float VerticalOffset );

	internal readonly record struct SoundCurve( SoundCurveKind Kind, float MinInput, float MaxInput, bool Flip = false,
		float HorizontalScaling = 0, SineCurve Sine = default );

	internal SoundCurve? FindSoundCurve( uint id )
		=> soundCurves.TryGetValue( id, out var curve ) ? curve : null;

	internal IReadOnlyList<SoundVariation> FindSoundVariations( uint sound )
		=> randomizedSounds.TryGetValue( sound, out var random ) ? Array.AsReadOnly( random.Variations ) : [];

	internal (RandomizedSound Selection, SoundMix LoopMix, SoundMix SelectionMix, WeaponSample[] Samples)? FindRandomizedRecordingLoop( uint sound )
	{
		if ( FindLoopingSound( sound ) is not { Count: -1, CountVariance: 0, LoopPoint: 0, CountParameter: 0 } loop
			|| !randomizedSounds.TryGetValue( loop.Child, out var selection ) || selection.Variations.Length == 0 )
			return null;
		var recordings = new WeaponSample[selection.Variations.Length];
		for ( int i = 0; i < recordings.Length; i++ )
		{
			uint child = selection.Variations[i].Sound;
			if ( !samples.TryGetValue( child, out var channel ) || FindWeaponSample( child, channel ) is not { } sample )
				return null;
			recordings[i] = sample;
		}
		return (selection, soundMixes.GetValueOrDefault( sound ), soundMixes.GetValueOrDefault( loop.Child ), recordings);
	}

	internal AutomationSource FindAutomationSource( uint id )
	{
		if ( !automationSounds.TryGetValue( id, out var automation ) || !banks.TryGetValue( automation.Container, out var bank ) ) return null;
		var notes = automationNotes.GetValueOrDefault( automation.NoteMap );
		return new( automation, bank, notes );
	}

	internal SynthSource FindSynthSource( uint id )
		=> modularSynths.TryGetValue( id, out var synth ) ? new( synth, synths.Value.FindProgram( synth.Program ), synths.Value.FindPreset( synth.Preset ) ) : null;

	internal SoundParameterRelation FindParameterRelation( uint id ) => parameterRelations.GetValueOrDefault( id );

	internal SynthCue FindSynthCue( uint root )
	{
		var controls = new List<SoundParameterRelation>();
		var visited = new HashSet<uint>();
		uint id = root;
		while ( parameterRelations.TryGetValue( id, out var relation ) )
		{
			if ( !visited.Add( id ) )
				throw new InvalidDataException( $"Cycle in DAT54 synth controls at 0x{id:x8}." );

			controls.Add( relation );
			id = relation.Child;
		}

		return FindSynthSource( id ) is { } source ? new( source, controls.AsReadOnly() ) : null;
	}

	internal SoundEnvelope? FindSoundEnvelope( uint sound )
		=> soundEnvelopes.TryGetValue( sound, out var envelope ) ? envelope : null;

	internal RetriggeredSound? FindRetriggeredSound( uint sound )
		=> retriggeredSounds.TryGetValue( sound, out var retrigger ) ? retrigger : null;

	internal LoopingSound? FindLoopingSound( uint sound )
		=> loopingSounds.TryGetValue( sound, out var loop ) ? loop : null;

	internal (LoopingSound Loop, WeaponSample[] Channels, SoundMix Mix, StreamingGainCurve[][] GainCurves)? FindRecordingLoop( uint sound )
	{
		if ( FindLoopingSound( sound ) is not { Count: >= -1, CountVariance: >= 0, LoopPoint: 0, CountParameter: 0 } loop ||
			(loop.Count == -1 && loop.CountVariance != 0) )
			return null;
		var channels = ResolveRecordingChannels( [loop.Child], out var curves );
		return channels.Length == 0 ? null : (loop, channels, soundMixes.GetValueOrDefault( sound ), curves);
	}

	internal StreamingSound FindStreamingSound( uint sound ) => streamingSounds.GetValueOrDefault( sound );

	internal CollapsingStereoSound? FindCollapsingStereoSound( uint sound ) =>
		collapsingStereoSounds.TryGetValue( sound, out var stereo ) ? stereo : null;

	internal WeaponSample[] ResolveStreamingChannels( StreamingSound stream, out StreamingGainCurve[][] gainCurves )
		=> ResolveRecordingChannels( stream.Children, out gainCurves );

	WeaponSample[] ResolveRecordingChannels( IReadOnlyList<uint> roots, out StreamingGainCurve[][] gainCurves )
	{
		var channels = new List<WeaponSample>();
		var perChannel = new List<StreamingGainCurve[]>();
		var pathCurves = new List<StreamingGainCurve>();
		var ancestors = new HashSet<uint>();
		gainCurves = [];
		foreach ( uint child in roots )
			if ( !AddChannels( child, 0, 0 ) ) return [];
		gainCurves = perChannel.ToArray();
		return channels.ToArray();

		bool AddChannels( uint id, int volume, int pitch )
		{
			if ( FindWrappedRecording( id ) is { } sample )
			{
				volume += sample.Mix.Volume;
				pitch += sample.Mix.Pitch;
				if ( channels.Count == 16 || volume is < short.MinValue or > short.MaxValue || pitch is < short.MinValue or > short.MaxValue )
					return false;
				channels.Add( sample with { Mix = sample.Mix with { Volume = (short)volume, Pitch = (short)pitch } } );
				perChannel.Add( pathCurves.ToArray() );
				return true;
			}
			if ( !soundChildren.TryGetValue( id, out var relation ) || relation is not { Kind: 13 or 28, Children.Length: > 0 }
				|| soundMixes.GetValueOrDefault( id ) is not { VolumeVariance: 0, PitchVariance: 0 } mix
				|| !ancestors.Add( id ) )
				return false;

			int curveStart = pathCurves.Count;
			if ( relation.Kind == 28 )
			{
				if ( FindParameterRelation( id ) is not SoundParameterRelation.ParameterTransform transform ) return false;
				foreach ( var input in transform.Inputs )
					foreach ( var output in input.Outputs )
					{
						if ( !StreamingGainCurve.Supports( input, output ) ) return false;
						pathCurves.Add( new( input, output ) );
					}
			}
			foreach ( uint child in relation.Children )
				if ( !AddChannels( child, volume + mix.Volume, pitch + mix.Pitch ) ) return false;
			pathCurves.RemoveRange( curveStart, pathCurves.Count - curveStart );
			ancestors.Remove( id );
			return true;
		}
	}

	internal WeaponSample[] FindWeaponSamples( uint profile, int offset )
	{
		if ( FindWeaponSound( profile, offset ) is not { } sound ) return [];
		var channels = new List<Channel>();
		CollectSamples( sound, new(), channels, excludeDefaultLayer: false, followScheduledCues: true );
		return channels.Select( channel => new WeaponSample( sound, banks[channel.Bank], channel.Stream ) ).ToArray();
	}

	internal WeaponSample? FindWeaponSample( uint sound )
	{
		return samples.TryGetValue( sound, out var channel ) ? FindWeaponSample( sound, channel ) : null;
	}

	internal WeaponSample? FindWrappedRecording( uint root )
	{
		var visited = new HashSet<uint>();
		uint child = root;
		int volume = 0;
		int pitch = 0;
		while ( visited.Add( child ) && FindWrapper( child ) is { LastPlayTime: 0, MinRepeatTime: 0, Variables.Count: 0 } wrapper )
		{
			var mix = soundMixes.GetValueOrDefault( child );
			if ( mix.VolumeVariance != 0 || mix.PitchVariance != 0 || wrapper.Child == 0 ) return null;
			volume += mix.Volume;
			pitch += mix.Pitch;
			child = wrapper.Child;
		}

		if ( FindWeaponSample( child ) is not { } sample ) return null;
		volume += sample.Mix.Volume;
		pitch += sample.Mix.Pitch;
		if ( volume is < short.MinValue or > short.MaxValue || pitch is < short.MinValue or > short.MaxValue ) return null;
		return sample with { Mix = sample.Mix with { Volume = (short)volume, Pitch = (short)pitch } };
	}

	WeaponSample? FindWeaponSample( uint sound, Channel channel )
		=> banks.TryGetValue( channel.Bank, out var bank ) ? new WeaponSample( sound, bank, channel.Stream, soundMixes.GetValueOrDefault( sound ) ) : null;

	internal WeaponAudioLayer[] FindWeaponAudioLayers( uint sound, bool requireComplete = false )
	{
		var layers = new List<WeaponAudioLayer>();
		if ( !Add( sound, new HashSet<uint>(), 0, 0, [] ) && requireComplete ) return [];
		return layers.ToArray();

		bool Add( uint id, HashSet<uint> visited, int volume, int pitch, StaticEnvelope[] shape )
		{
			if ( !visited.Add( id ) ) return false;
			bool complete = true;
			if ( silentWrappers.Contains( id ) )
				complete = true;
			else if ( FindWeaponSample( id ).HasValue )
				layers.Add( new( sound, layers.Count, id, volume, pitch, shape ) );
			else if ( FindWeightedWeaponSamples( id ) is { Length: > 0 } variants )
			{
				var mix = soundMixes.GetValueOrDefault( id );
				if ( variants.Any( variant => variant.Samples.Length > 0 ) )
					layers.Add( new( sound, layers.Count, id, volume + mix.Volume, pitch + mix.Pitch, shape ) );
			}
			else if ( soundChildren.TryGetValue( id, out var relation ) && relation.Kind is 6 or 13 )
			{
				var mix = soundMixes.GetValueOrDefault( id );
				foreach ( uint child in relation.Children )
					complete &= Add( child, visited, volume + mix.Volume, pitch + mix.Pitch, shape );
			}
			else if ( FindSoundEnvelope( id ) is { } envelope && TryReadStaticEnvelope( envelope ) is { } childShape &&
				(childShape.HoldVariance == 0 || !shape.Any( parent => parent.HoldVariance > 0 )) )
			{
				var mix = soundMixes.GetValueOrDefault( id );
				complete = Add( envelope.Child, visited, volume + mix.Volume, pitch + mix.Pitch, [.. shape, childShape] );
			}
			else complete = false;
			visited.Remove( id );
			return complete;
		}
	}

	StaticEnvelope? TryReadStaticEnvelope( SoundEnvelope envelope )
	{
		if ( envelope is not { AttackVariance: 0, DecayVariance: 0, Sustain: > 0 and <= 100, SustainVariance: 0,
			ReleaseVariance: 0, HasParameters: false, Mode: 0, OutputParameter: 0 } ||
			(envelope.Decay > 0 && envelope.Sustain != 100) )
			return null;
		bool linearAttack = false;
		if ( envelope.Attack > 0 )
		{
			if ( FindSoundCurve( envelope.AttackCurve ) is not
				{ Kind: SoundCurveKind.EqualPower or SoundCurveKind.Linear, MinInput: 0f, MaxInput: 1f, Flip: false } attack )
				return null;
			linearAttack = attack.Kind == SoundCurveKind.Linear;
		}
		if ( envelope is { Attack: > 0, Hold: -1, HoldVariance: 0, Release: -1 } )
			return new( envelope.Attack, 0, 0, 0, SustainPercent: envelope.Sustain, LinearAttack: linearAttack );
		if ( envelope is { Hold: >= 0, Release: > 0 } && envelope.HoldVariance <= envelope.Hold &&
			FindSoundCurve( envelope.ReleaseCurve ) is { MinInput: 0f, MaxInput: 1f } curve )
		{
			int hold = envelope.Hold + envelope.Decay;
			if ( curve is { Kind: SoundCurveKind.DecayingExponential, HorizontalScaling: > 0f } )
				return new( envelope.Attack, hold, envelope.Release, curve.HorizontalScaling, envelope.HoldVariance, SustainPercent: envelope.Sustain, LinearAttack: linearAttack );
			if ( curve is { Kind: SoundCurveKind.EqualPower, Flip: true } )
				return new( envelope.Attack, hold, envelope.Release, 0, envelope.HoldVariance, EqualPowerRelease: true, SustainPercent: envelope.Sustain, LinearAttack: linearAttack );
		}
		return null;
	}

	internal (WeaponSample[] Samples, float Weight)[] FindWeightedWeaponSamples( uint sound )
	{
		if ( !randomizedSounds.TryGetValue( sound, out var random ) || random.Variations.Length == 0 )
			return [];
		var variants = random.Variations;
		var result = new List<(WeaponSample[], float)>( variants.Length );
		foreach ( var variant in variants )
		{
			if ( variant.Weight == 0f ) continue;
			if ( !float.IsFinite( variant.Weight ) || variant.Weight < 0f ) return [];
			if ( FindWeaponSample( variant.Sound ) is { } sample )
				result.Add( ([sample], variant.Weight) );
			else if ( silentWrappers.Contains( variant.Sound ) )
				result.Add( ([], variant.Weight) );
			else
			{
				var tracks = ReadVariantTracks( variant.Sound );
				if ( tracks is null ) return [];
				result.Add( (tracks, variant.Weight) );
			}
		}
		return result.ToArray();
	}

	WeaponSample[] ReadVariantTracks( uint sound )
	{
		if ( !soundChildren.TryGetValue( sound, out var relation ) || relation.Kind != 13 ||
			relation.Children.Length is < 2 or > 8 || soundMixes.GetValueOrDefault( sound ) != default )
			return null;
		var tracks = new WeaponSample[relation.Children.Length];
		for ( int i = 0; i < tracks.Length; i++ )
		{
			if ( FindWeaponSample( relation.Children[i] ) is not { Mix: { VolumeVariance: 0, PitchVariance: 0 } mix } sample ||
				(i > 0 && mix != tracks[0].Mix) )
				return null;
			tracks[i] = sample;
		}
		return tracks;
	}

	internal IReadOnlyDictionary<uint, uint> FindPlayerReloadSoundSet( uint audioId )
	{
		const int reloadSetOffset = 104;
		if ( FindWeaponSoundProfile( audioId, player: true ) is not { } profile ||
			profile.Data.Length < reloadSetOffset + sizeof(uint) )
			return null;

		return soundSets.GetValueOrDefault( Word( profile.Data.Span[reloadSetOffset..] ) );
	}

	internal WeaponSoundProfile? FindWeaponSoundProfile( uint audioId, bool player )
	{
		if ( !weaponAudioSettings.TryGetValue( audioId, out var settings ) || settings.Data.Length < 12 )
			return null;
		if ( !player )
		{
			uint fallback = Word( settings.Data.Span[4..] );
			return weaponSoundProfiles.TryGetValue( fallback, out var profile ) ? profile : null;
		}
		const uint playerCategory = 0x6F0783F5;
		int count = ReadWeaponSoundProfileCount( settings.Data.Span );
		for ( int i = 0; i < count; i++ )
		{
			var row = settings.Data.Span[(12 + i * 8)..];
			if ( Word( row ) != playerCategory ) continue;
			return weaponSoundProfiles.TryGetValue( Word( row[4..] ), out var profile ) ? profile : null;
		}
		return null;
	}

	internal WeaponAudioLayer[] FindFireLayers( uint audioId, bool suppressed, bool player, bool requireComplete = true )
	{
		if ( FindWeaponSoundProfile( audioId, player ) is not { } profile ||
			FindWeaponSound( profile.Id, suppressed ? 12 : 8 ) is not { } sound ) return [];
		return FindWeaponAudioLayers( sound, requireComplete );
	}

	internal WeaponFireRetrigger? FindFireRetrigger( uint audioId, bool suppressed, bool player, bool automatic = false )
	{
		if ( FindWeaponSoundProfile( audioId, player ) is not { } profile )
			return null;
		if ( automatic && player && !suppressed && FindWeaponSound( profile.Id, 16 ) is { } burst &&
			ReadFireRetrigger( burst ) is { } cue )
			return cue;
		return FindWeaponSound( profile.Id, suppressed ? 12 : 8 ) is { } shot ? ReadFireRetrigger( shot ) : null;
	}

	internal WeaponAudioLayer[] FindWeaponPlaybackLayers( uint root ) =>
		ReadFireRetrigger( root ) is { } cue ? [.. cue.Start, .. cue.Stop, .. cue.Repeat] : FindWeaponAudioLayers( root );

	WeaponFireRetrigger? ReadFireRetrigger( uint sound )
	{
		if ( FindRetriggeredSound( sound ) is not
				{ Count: -1, CountVariance: 0, Delay: > 0, DelayVariance: 0, CountParameter: 0, DelayParameter: 0 } cue ||
			cue.Start == 0 || cue.Repeat == 0 || cue.Stop == 0 ||
			soundMixes.GetValueOrDefault( sound ) is not { VolumeVariance: 0 } mix )
			return null;
		var start = FindWeaponAudioLayers( cue.Start, requireComplete: true );
		var stop = FindWeaponAudioLayers( cue.Stop, requireComplete: true );
		var repeat = cue.Start == cue.Repeat ? [] : FindWeaponAudioLayers( cue.Repeat, requireComplete: true );
		if ( start.Length == 0 || stop.Length == 0 || (cue.Start != cue.Repeat && repeat.Length == 0) ) return null;
		ApplyRoot( start, 0 );
		ApplyRoot( stop, start.Length );
		ApplyRoot( repeat, start.Length + stop.Length );
		return new( start, repeat, stop, cue.Delay / 1000f, mix.PitchVariance );

		void ApplyRoot( WeaponAudioLayer[] layers, int offset )
		{
			for ( int i = 0; i < layers.Length; i++ )
			{
				var layer = layers[i];
				layers[i] = layer with { Root = sound, Index = offset + i,
					ParentVolume = layer.ParentVolume + mix.Volume, ParentPitch = layer.ParentPitch + mix.Pitch };
			}
		}
	}

	internal WeaponSoundNode[] ReadWeaponSoundGraph( uint profile, int offset )
	{
		if ( FindWeaponSound( profile, offset ) is not { } sound ) return [];
		return ReadWeaponSoundGraph( sound );
	}

	internal WeaponAudioSettings? FindMeleeAudioSettings( uint id ) =>
		meleeAudioSettings.TryGetValue( id, out var settings ) ? settings : null;

	internal WeaponSoundNode[] ReadWeaponSoundGraph( uint sound )
	{
		var nodes = new List<WeaponSoundNode>();
		var visited = new HashSet<uint>();
		var pending = new Stack<uint>();
		pending.Push( sound );
		while ( pending.TryPop( out uint id ) )
		{
			if ( !visited.Add( id ) ) continue;
			if ( samples.TryGetValue( id, out var channel ) )
			{
				nodes.Add( new( id, 12, [], FindWeaponSample( id, channel ), soundMixes.GetValueOrDefault( id ) ) );
			}
			else if ( soundChildren.TryGetValue( id, out var relation ) )
			{
				var wrapper = FindWrapper( id );
				nodes.Add( new( id, relation.Kind, Array.AsReadOnly( relation.Children ), null, soundMixes.GetValueOrDefault( id ), wrapper ) );
				if ( wrapper is { Fallback: not 0 } ) pending.Push( wrapper.Fallback );
				for ( int i = relation.Children.Length - 1; i >= 0; --i )
					pending.Push( relation.Children[i] );
			}
		}
		return nodes.ToArray();
	}

	uint? FindWeaponSound( uint profile, int offset )
	{
		if ( !weaponSoundProfiles.TryGetValue( profile, out var source ) ||
			offset < sizeof(uint) || offset > source.Data.Length - sizeof(uint) || offset % sizeof(uint) != 0 )
			return null;
		return Word( source.Data.Span[offset..] );
	}

	internal readonly record struct GranularChannel( uint Stream, short GainCentibels );
	internal sealed record GranularProfile( GranularChannel[] Channels, float MinHertz, float MaxHertz );
	internal readonly record struct Wave( ArchiveIndex.FileEntry Bank, uint Idle, uint? Accel, uint? Decel, GranularProfile Profile )
	{
		internal ArchiveIndex.FileEntry? AccelBank { get; init; }
		internal ArchiveIndex.FileEntry? DecelBank { get; init; }
	}
	readonly record struct Channel( uint Bank, uint Stream );

	readonly VehicleArchetypes archetypes;
	readonly Dictionary<uint, uint> cars = new();
	readonly Dictionary<uint, uint> electricEnginesByVehicle = new();
	readonly Dictionary<uint, (uint Speed, uint Off)> electricEngines = new();
	readonly Dictionary<uint, uint> electricStartup = new();
	readonly Dictionary<uint, uint> standardEnginesByVehicle = new();
	readonly Dictionary<uint, (uint Idle, uint Low, uint Off)> standardEngines = new();
	readonly Dictionary<uint, uint> carHornLists = new();
	readonly Dictionary<uint, uint[]> marineCues = new();
	readonly Dictionary<uint, uint> stopSounds = new();
	readonly Dictionary<uint, uint[]> bicycleCues = new();
	readonly Dictionary<uint, uint[]> vehicleCues = new();
	readonly Dictionary<uint, uint[]> engineCues = new();
	readonly Dictionary<uint, uint> vehicleShutdownCues = new();
	readonly Dictionary<uint, (uint Interior, uint Exterior)> upgradedShiftCues = new();
	readonly Dictionary<uint, int> shiftVolumeCentibels = new();
	readonly Dictionary<uint, (uint Roll, uint DetailRoll, uint Skid, uint BicycleRoll, uint Grit)> surfaceCues = new();

	internal SurfaceSound FindSurfaceSound( string role, string material, bool exactMaterial = false )
	{
		var surface = GetSurfaceCues( material, exactMaterial );
		uint root = GetSurfaceCue( surface, role );
		return root == 0 ? null : new( root, Array.AsReadOnly( ReadWeaponSoundGraph( root ) ) );
	}

	(uint Roll, uint DetailRoll, uint Skid, uint BicycleRoll, uint Grit) GetSurfaceCues( string material, bool exactMaterial = false )
	{
		string gtaMaterial = exactMaterial ? material : material switch
		{
			"asphalt" or "generic" => "tarmac",
			"sand" => "sand_loose",
			"snow" => "snow_loose",
			"gravel" => "gravel_deep",
			"rock" => "stone",
			"steel" => "metal_solid_road_surface",
			"metal" => "metal_solid_medium",
			"wood" => "wood_solid_medium",
			"carpet" => "carpet_solid",
			"glass" => "glass_shoot_through",
			"plaster" => "plaster_solid",
			"fabric" or "curtain" => "cloth",
			_ => material
		};
		return surfaceCues.GetValueOrDefault( ArchiveIndex.HashName( "am_base_" + gtaMaterial ) );
	}

	static uint GetSurfaceCue( (uint Roll, uint DetailRoll, uint Skid, uint BicycleRoll, uint Grit) surface, string role ) => role switch
	{
		"roll" => surface.Roll,
		"cycle" => surface.BicycleRoll,
		"grit" => surface.Grit,
		"skid" => surface.Skid,
		_ => 0
	};
	readonly Dictionary<uint, uint[]> hornLists = new();
	readonly Dictionary<uint, Dictionary<uint, uint>> soundSets = new();
	readonly Dictionary<uint, uint> engines = new();
	readonly Dictionary<uint, uint> limiterPops = new();
	readonly Dictionary<uint, (Channel Idle, Channel Accel, Channel Decel)> engineSounds = new();
	readonly Dictionary<uint, GranularProfile> granularProfiles = new();
	readonly Dictionary<uint, ArchiveIndex.FileEntry> banks = new();
	readonly Dictionary<string, ArchiveIndex.FileEntry> carHornBanks = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<uint, Channel> samples = new();
	readonly Dictionary<uint, (byte Kind, uint[] Children)> soundChildren = new();
	readonly HashSet<uint> silentWrappers = new();
	readonly Dictionary<uint, SoundCrossfade> soundCrossfades = new();

	internal readonly record struct SoundCrossfade( uint Near, uint Far, byte Mode, float MinDistance, float MaxDistance,
		int Hysteresis, uint Curve, bool HasParameters );

	internal SoundCrossfade? FindSoundCrossfade( uint id ) =>
		soundCrossfades.TryGetValue( id, out var crossfade ) ? crossfade : null;

	internal IEnumerable<string> CarHornNames => carHornBanks.Keys.Order( StringComparer.Ordinal );
	internal readonly record struct HornChoice( ArchiveIndex.FileEntry Bank, uint Stream, bool ContinuousLoop );

	internal (ArchiveIndex.FileEntry Bank, uint Stream)? FindHorn( string name )
	{
		const string defaultPrefix = "default_";
		if ( name.StartsWith( defaultPrefix, StringComparison.OrdinalIgnoreCase ) )
			return FindDefaultHorns( name[defaultPrefix.Length..] )
				.Select( sample => ((ArchiveIndex.FileEntry Bank, uint Stream)?)(sample.Bank, sample.Stream) ).FirstOrDefault();
		const string releasePrefix = "release_";
		if ( name.StartsWith( releasePrefix, StringComparison.OrdinalIgnoreCase ) )
			return FindDefaultHornRelease( name[releasePrefix.Length..] );

		if ( carHornBanks.TryGetValue( name, out var recording ) )
			return (recording, 0);

		return FindSingleSample( HornHash( name ), excludeDefaultLayer: true );
	}

	internal HornChoice[] FindHornChoices( string name )
	{
		const string defaultPrefix = "default_";
		if ( name.StartsWith( defaultPrefix, StringComparison.OrdinalIgnoreCase ) )
			return FindDefaultHorns( name[defaultPrefix.Length..] ).Distinct().ToArray();
		if ( FindHorn( name ) is not { } sample ) return [];
		bool continuous = !name.StartsWith( "release_", StringComparison.OrdinalIgnoreCase ) && HasContinuousHornLoop( HornHash( name ) );
		return [new( sample.Bank, sample.Stream, continuous )];
	}

	static uint HornHash( string name )
		=> name.StartsWith( "hash_", StringComparison.OrdinalIgnoreCase )
			&& uint.TryParse( name.AsSpan( 5 ), System.Globalization.NumberStyles.HexNumber, null, out var hash )
			? hash : ArchiveIndex.HashName( name );

	IEnumerable<HornChoice> FindDefaultHorns( string model )
	{
		foreach ( uint sound in FindDefaultHornRoots( model ) )
			if ( FindSingleSample( sound ) is { } sample ) yield return new( sample.Bank, sample.Stream, HasContinuousHornLoop( sound ) );
	}

	internal SynthSource[] FindDefaultHornSynths( string model ) => FindDefaultHornRoots( model )
		.SelectMany( root => ReadWeaponSoundGraph( root ) )
		.Select( node => node.Id )
		.Distinct()
		.Select( FindSynthSource )
		.OfType<SynthSource>()
		.ToArray();

	internal WeaponSample[] FindLayeredDefaultHorn( string model )
	{
		var roots = FindDefaultHornRoots( model );
		if ( roots.Length == 0 ) return null;
		if ( roots.All( silentWrappers.Contains ) ) return [];
		if ( roots.Length != 1 || !soundChildren.TryGetValue( roots[0], out var relation ) || relation is not { Kind: 13, Children.Length: > 1 } )
			return null;
		var rootMix = soundMixes.GetValueOrDefault( roots[0] );
		if ( rootMix is not { VolumeVariance: 0, PitchVariance: 0 } ) return null;
		var layers = new WeaponSample[relation.Children.Length];
		for ( int i = 0; i < layers.Length; i++ )
		{
			uint child = relation.Children[i];
			SoundMix wrapperMix = default;
			if ( FindWrapper( child ) is { } wrapper )
			{
				if ( wrapper is not { LastPlayTime: 0, Fallback: 0, MinRepeatTime: 0, Variables.Count: 0 } ) return null;
				wrapperMix = soundMixes.GetValueOrDefault( child );
				child = wrapper.Child;
			}
			if ( FindWeaponSample( child ) is not { } sample
				|| (sample.Mix.VolumeVariance != 0 && wrapperMix.VolumeVariance != 0)
				|| (sample.Mix.PitchVariance != 0 && wrapperMix.PitchVariance != 0) ) return null;
			int volume = rootMix.Volume + wrapperMix.Volume + sample.Mix.Volume;
			int pitch = rootMix.Pitch + wrapperMix.Pitch + sample.Mix.Pitch;
			if ( volume is < short.MinValue or > short.MaxValue || pitch is < short.MinValue or > short.MaxValue ) return null;
			layers[i] = sample with { Mix = new( (short)volume, Math.Max( sample.Mix.VolumeVariance, wrapperMix.VolumeVariance ),
				(short)pitch, Math.Max( sample.Mix.PitchVariance, wrapperMix.PitchVariance ) ) };
		}
		return layers;
	}

	bool HasContinuousHornLoop( uint sound )
	{
		var visited = new HashSet<uint>();
		while ( visited.Add( sound ) && soundChildren.TryGetValue( sound, out var relation ) && relation.Children.Length == 1 )
		{
			if ( FindLoopingSound( sound ) is { } loop )
				return loop is { Count: -1, CountVariance: 0, LoopPoint: 0, CountParameter: 0 };
			sound = relation.Children[0];
		}
		return false;
	}

	(ArchiveIndex.FileEntry Bank, uint Stream)? FindDefaultHornRelease( string model )
	{
		foreach ( uint root in FindDefaultHornRoots( model ) )
		{
			uint sound = root;
			var visited = new HashSet<uint>();
			while ( visited.Add( sound ) && soundChildren.TryGetValue( sound, out var relation ) )
			{
				if ( stopSounds.TryGetValue( sound, out uint release ) )
					return FindSingleSample( release );
				if ( relation.Children.Length != 1 ) break;
				sound = relation.Children[0];
			}
		}
		return null;
	}

	uint[] FindDefaultHornRoots( string model )
	{
		uint hash = ArchiveIndex.HashName( model );
		uint list = hash switch
		{
			0x06ff6914 => 0x329fe267,
			0xdc19d101 => 0x28435c95,
			_ => 0
		};
		if ( list == 0 && !carHornLists.TryGetValue( archetypes.AudioHash( hash ), out list ) &&
			!carHornLists.TryGetValue( hash, out list ) ) return [];
		return hornLists.GetValueOrDefault( list ) ?? [];
	}

	(ArchiveIndex.FileEntry Bank, uint Stream)? FindSingleSample( uint id, bool excludeDefaultLayer = false, bool representative = false )
	{
		var channels = new HashSet<Channel>();
		CollectSamples( id, new(), channels, excludeDefaultLayer );
		if ( channels.Count == 0 || (!representative && channels.Count != 1) ) return null;
		var channel = channels.First();
		return (banks[channel.Bank], channel.Stream);
	}

	void CollectSamples( uint sound, HashSet<uint> visited, ICollection<Channel> channels, bool excludeDefaultLayer, bool followScheduledCues = false )
	{
		const uint defaultHornTrack = 0x63ec09eb;
		if ( (excludeDefaultLayer && sound == defaultHornTrack) || !visited.Add( sound ) ) return;
		if ( samples.TryGetValue( sound, out var sample ) && banks.ContainsKey( sample.Bank ) && !channels.Contains( sample ) )
			channels.Add( sample );
		if ( soundChildren.TryGetValue( sound, out var relation ) && (relation.Kind is not (2 or 8 or 10 or 11 or 22) || followScheduledCues) )
			foreach ( uint child in relation.Children )
				CollectSamples( child, visited, channels, excludeDefaultLayer, followScheduledCues );
	}

	internal VehicleAudioCatalog( ArchiveIndex index, ArchiveContent content, VehicleArchetypes archetypes )
	{
		this.archetypes = archetypes;
		synths = new( () => new( index, content ) );
		var files = new List<ArchiveIndex.FileEntry>();
		foreach ( var file in index.Files )
		{
			if ( !index.Ranks[file.Rank].Active ) continue;
			if ( file.Extension == ".awc"
				|| file.Extension == ".rel" && (file.Stem.EndsWith( ".dat151", StringComparison.Ordinal )
					|| file.Stem.EndsWith( ".dat54", StringComparison.Ordinal )
					|| file.Stem.EndsWith( ".dat16", StringComparison.Ordinal )) )
				files.Add( file );
		}

		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			if ( file.Extension == ".awc" )
			{
				string group = Path.GetFileNameWithoutExtension( index.Archives[file.Archive].Path );
				banks[ArchiveIndex.HashName( group + "/" + file.Stem )] = file;
				string logicalGroup = Path.GetFileName( file.Directory );
				if ( logicalGroup.Length > 0 && !logicalGroup.Equals( group, StringComparison.OrdinalIgnoreCase ) )
					banks[ArchiveIndex.HashName( logicalGroup + "/" + file.Stem )] = file;
				if ( file.Stem.StartsWith( "vehicle_by_horn_car_", StringComparison.OrdinalIgnoreCase ) )
					carHornBanks[file.Stem] = file;
			}
			else
			{
				ReadRelations( file, content.Extract( file ) );
			}
		}
	}

	internal Wave? FindEngine( string model )
	{
		uint modelHash = ArchiveIndex.HashName( model );
		uint settings = archetypes.AudioHash( modelHash );
		if ( (cars.TryGetValue( settings, out uint engine ) || cars.TryGetValue( modelHash, out engine ))
			&& engines.TryGetValue( engine, out uint sound )
			&& engineSounds.TryGetValue( sound, out var wave )
			&& banks.TryGetValue( wave.Idle.Bank, out var bank )
			&& banks.TryGetValue( wave.Accel.Bank, out var accelBank )
			&& banks.TryGetValue( wave.Decel.Bank, out var decelBank ) )
			return new Wave( bank, wave.Idle.Stream, wave.Accel.Stream, wave.Decel.Stream, granularProfiles.GetValueOrDefault( sound ) )
			{
				AccelBank = accelBank,
				DecelBank = decelBank
			};
		if ( (electricEnginesByVehicle.TryGetValue( settings, out engine ) || electricEnginesByVehicle.TryGetValue( modelHash, out engine ))
			&& electricEngines.TryGetValue( engine, out var electric ) )
		{
			var driveChannels = new List<Channel>();
			CollectSamples( electric.Speed, new(), driveChannels, excludeDefaultLayer: false );
			if ( driveChannels.Count > 0 )
			{
				var lowSpeed = driveChannels[0];
				var highSpeed = driveChannels.Count > 1 ? driveChannels[1] : lowSpeed;
				var release = FindSingleSample( electric.Off );
				var electricBank = banks[lowSpeed.Bank];
				return new Wave( electricBank, lowSpeed.Stream, highSpeed.Stream,
					release?.Stream ?? lowSpeed.Stream, null )
				{
					AccelBank = banks[highSpeed.Bank],
					DecelBank = release?.Bank
				};
			}
		}
		if ( !(standardEnginesByVehicle.TryGetValue( settings, out engine ) || standardEnginesByVehicle.TryGetValue( modelHash, out engine ))
			|| !standardEngines.TryGetValue( engine, out var ordinary ) ) return null;
		if ( FindSingleSample( ordinary.Idle ) is not { } idle ) return null;
		var low = FindSingleSample( ordinary.Low );
		if ( ordinary.Low != 0 && low is null ) return null;
		var off = FindSingleSample( ordinary.Off ) ?? low;
		return new Wave( idle.Bank, idle.Stream, low?.Stream, off?.Stream, null )
		{
			AccelBank = low?.Bank,
			DecelBank = off?.Bank
		};
	}

	internal (ArchiveIndex.FileEntry Bank, uint Stream)? FindMarineCue( string model, string cue )
	{
		uint hash = ArchiveIndex.HashName( model );
		var cues = marineCues.GetValueOrDefault( archetypes.AudioHash( hash ) ) ?? marineCues.GetValueOrDefault( hash );
		if ( cues is null ) return null;
		int index = cue switch
		{
			"engine_1_loop" => 0,
			"engine_2_loop" => 1,
			"low_resonance_loop" => 2,
			"resonance_loop" => 3,
			"water_turbulence_loop" => 4,
			"horn_loop" => 5,
			"ignition" => 6,
			"shutdown" => 7,
			"wave_hit" => 8,
			"idle_hull_loop" => 9,
			"bank_spray" => 10,
			"ignition_loop" => 11,
			"engine_startup" => 12,
			_ => -1
		};
		return index >= 0 && cues[index] != 0 ? FindSingleSample( cues[index] ) : null;
	}

	internal (ArchiveIndex.FileEntry Bank, uint Stream, float Weight)[] FindRoadPopVariations( string model, string cue, out double silenceWeight )
	{
		silenceWeight = 0;
		uint sound = FindRoadPopRoot( model, cue );
		var visited = new HashSet<uint>();
		while ( sound != 0 && visited.Add( sound ) )
		{
			if ( randomizedSounds.TryGetValue( sound, out var random ) )
			{
				var result = new List<(ArchiveIndex.FileEntry Bank, uint Stream, float Weight)>();
				double silent = 0;
				foreach ( var choice in random.Variations )
				{
					if ( choice.Weight == 0f ) continue;
					if ( !float.IsFinite( choice.Weight ) || choice.Weight < 0f ) return [];
					if ( silentWrappers.Contains( choice.Sound ) )
					{
						silent += choice.Weight;
						continue;
					}
					if ( FindSingleSample( choice.Sound ) is not { } sample ) return [];
					result.Add( (sample.Bank, sample.Stream, choice.Weight) );
				}
				silenceWeight = silent;
				return result.ToArray();
			}
			if ( !soundChildren.TryGetValue( sound, out var relation ) || relation.Children.Length != 1 ) break;
			sound = relation.Children[0];
		}
		return [];
	}

	uint FindRoadPopRoot( string model, string cue )
	{
		uint hash = ArchiveIndex.HashName( model );
		uint settings = archetypes.AudioHash( hash );
		return cue switch
		{
			"backfire" => engineCues.GetValueOrDefault( standardEnginesByVehicle.GetValueOrDefault( settings,
				standardEnginesByVehicle.GetValueOrDefault( hash ) ) )?[2] ?? 0,
			"limiter_pop" => limiterPops.GetValueOrDefault( cars.GetValueOrDefault( settings, cars.GetValueOrDefault( hash ) ) ),
			_ => 0
		};
	}

	internal float GetGearChangeGain( string model )
	{
		uint hash = ArchiveIndex.HashName( model );
		uint settings = archetypes.AudioHash( hash );
		uint engine = standardEnginesByVehicle.GetValueOrDefault( settings, standardEnginesByVehicle.GetValueOrDefault( hash ) );
		return MathF.Pow( 10f, shiftVolumeCentibels.GetValueOrDefault( engine ) / 2000f );
	}

	uint FindShiftRoot( uint model, uint engine, string cue )
	{
		bool interior = cue is "shift_interior" or "shift_upgraded_interior";
		if ( cue is "shift_upgraded_interior" or "shift_upgraded_exterior" )
		{
			var upgraded = upgradedShiftCues.GetValueOrDefault( engine );
			uint exact = interior ? upgraded.Interior : upgraded.Exterior;
			if ( exact != 0 ) return exact;
		}
		if ( model == ArchiveIndex.HashName( "windsor" ) ) return 0;
		string key = cue == "shift_bike" ? "GearChange_Bike" : interior ? "GearChange_Internal" : "GearChange_External";
		return soundSets.GetValueOrDefault( ArchiveIndex.HashName( "VehicleExtras" ) )?.GetValueOrDefault( ArchiveIndex.HashName( key ) ) ?? 0;
	}

	internal readonly record struct ShiftRecording( WeaponSample Sample, float Gain, float Pitch, StaticEnvelope? Envelope = null );

	internal ShiftRecording[] SelectShiftRecordings( string model, string cue, Random random )
	{
		uint hash = ArchiveIndex.HashName( model );
		uint settings = archetypes.AudioHash( hash );
		uint engine = standardEnginesByVehicle.GetValueOrDefault( settings, standardEnginesByVehicle.GetValueOrDefault( hash ) );
		return SelectVehicleRecordings( FindShiftRoot( hash, engine, cue ), shiftVolumeCentibels.GetValueOrDefault( engine ), random ) ?? [];
	}

	internal ShiftRecording[] SelectRoadPopRecordings( string model, string cue, Random random )
	{
		uint root = FindRoadPopRoot( model, cue );
		return SelectVehicleRecordings( root, 0, random ) ??
			throw new NotSupportedException( $"GTA vehicle cue {cue} for {model} uses unsupported DAT54 graph 0x{root:x8}." );
	}

	ShiftRecording[] SelectVehicleRecordings( uint root, int baseVolume, Random random )
	{
		var recordings = new List<ShiftRecording>();
		var visited = new HashSet<uint>();
		return Add( root, baseVolume, 0, null ) ? recordings.ToArray() : null;

		bool Add( uint id, int volume, int pitch, StaticEnvelope? envelope )
		{
			if ( id == 0 || silentWrappers.Contains( id ) ) return true;
			if ( !visited.Add( id ) ) return false;
			var mix = soundMixes.GetValueOrDefault( id );
			volume += Vary( mix.Volume, mix.VolumeVariance );
			pitch += Vary( mix.Pitch, mix.PitchVariance );
			bool supported;
			if ( FindWeaponSample( id ) is { } sample )
			{
				if ( recordings.Count == 16 ) return false;
				recordings.Add( new( sample, MathF.Pow( 10f, volume / 2000f ), MathF.Pow( 2f, pitch / 1200f ), envelope ) );
				supported = true;
			}
			else if ( FindWrapper( id ) is { LastPlayTime: 0, MinRepeatTime: 0, Variables.Count: 0 } wrapper )
				supported = Add( wrapper.Child, volume, pitch, envelope );
			else if ( randomizedSounds.TryGetValue( id, out var variants ) )
				supported = Add( SelectShiftVariation( variants.Variations, random.NextDouble() ), volume, pitch, envelope );
			else if ( envelope is null && FindSoundEnvelope( id ) is { } authored &&
				TryReadStaticEnvelope( authored ) is { HoldVariance: 0, SustainPercent: 100 } shape )
				supported = Add( authored.Child, volume, pitch, shape );
			else
				supported = soundChildren.TryGetValue( id, out var relation ) && relation is { Kind: 13, Children.Length: > 0 }
					&& relation.Children.All( child => Add( child, volume, pitch, envelope ) );
			visited.Remove( id );
			return supported;
		}

		int Vary( short value, ushort variance )
			=> variance == 0 ? value : value + random.Next( -variance, variance + 1 );
	}

	internal static uint SelectShiftVariation( SoundVariation[] choices, double roll )
	{
		double total = 0;
		foreach ( var choice in choices )
		{
			if ( !float.IsFinite( choice.Weight ) || choice.Weight < 0 ) return 0;
			total += choice.Weight;
		}
		double target = roll * total;
		foreach ( var choice in choices )
		{
			target -= choice.Weight;
			if ( target < 0 ) return choice.Sound;
		}
		return 0;
	}

	internal (ArchiveIndex.FileEntry Bank, uint Stream)? FindBikeCue( string model, string cue )
	{
		uint modelHash = ArchiveIndex.HashName( model );
		uint settings = archetypes.AudioHash( modelHash );
		uint[] Lookup( Dictionary<uint, uint[]> rows ) => rows.GetValueOrDefault( settings ) ?? rows.GetValueOrDefault( modelHash );
		(ArchiveIndex.FileEntry Bank, uint Stream)? Sample( uint hash ) => FindSingleSample( hash, representative: true );

		var bicycle = Lookup( bicycleCues ) ?? bicycleCues.GetValueOrDefault( ArchiveIndex.HashName( "scorcher" ) );
		var vehicle = Lookup( vehicleCues );
		uint engineId = standardEnginesByVehicle.GetValueOrDefault( settings, standardEnginesByVehicle.GetValueOrDefault( modelHash ) );
		var engine = engineCues.GetValueOrDefault( engineId );
		if ( cue is "shift_bike" or "shift_interior" or "shift_exterior" or "shift_upgraded_interior" or "shift_upgraded_exterior" )
			return Sample( FindShiftRoot( modelHash, engineId, cue ) );
		if ( cue == "vehicle_shutdown" )
		{
			uint shutdownHash = vehicleShutdownCues.GetValueOrDefault( settings, vehicleShutdownCues.GetValueOrDefault( modelHash ) );
			var shutdown = Sample( shutdownHash );
			return shutdown != Sample( engine?[1] ?? 0 ) ? shutdown : null;
		}
		if ( cue == "startup" )
		{
			uint electric = electricEnginesByVehicle.GetValueOrDefault( settings, electricEnginesByVehicle.GetValueOrDefault( modelHash ) );
			var startup = Sample( engine is null ? electricStartup.GetValueOrDefault( electric ) : engine[3] );
			return startup != Sample( engine?[0] ?? 0 ) ? startup : null;
		}
		if ( cue == "ignition_stop" )
			return FindIgnitionRecording( engine?[0] ?? 0, release: true ) is { } release ? (release.Bank, release.Stream) : null;
		if ( cue == "limiter_pop" )
		{
			uint granularEngine = cars.GetValueOrDefault( settings, cars.GetValueOrDefault( modelHash ) );
			return Sample( limiterPops.GetValueOrDefault( granularEngine ) );
		}
		if ( cue.StartsWith( "surface_", StringComparison.Ordinal ) )
		{
			var fields = cue.Split( '_', 3 );
			if ( fields.Length != 3 ) return null;
			var surface = GetSurfaceCues( fields[2] );
			uint cueHash = GetSurfaceCue( surface, fields[1] );
			if ( Sample( cueHash ) is { } exact ) return exact;
			if ( fields[1] is not ("roll" or "cycle") ) return null;
			var tarmac = surfaceCues.GetValueOrDefault( ArchiveIndex.HashName( "am_base_tarmac" ) );
			return Sample( surface.DetailRoll ) ?? Sample( tarmac.DetailRoll ) ?? Sample( tarmac.Roll );
		}
		uint hash = cue switch
		{
			"chain" => bicycle?[0] ?? 0,
			"coast" => bicycle?[1] ?? 0,
			"pedal" => bicycle?[2] ?? 0,
			"bicycle_bump" => bicycle?[3] ?? 0,
			"land" => bicycle?[4] ?? 0,
			"bell" => bicycle?[5] ?? 0,
			"brake" => bicycle?[6] ?? 0,
			"wet_brake" => bicycle?[7] ?? 0,
			"road" => vehicle?[0] ?? 0,
			"bump" => vehicle?[1] ?? 0,
			"siren" => vehicle?[2] ?? 0,
			"wind" => vehicle?[3] ?? 0,
			"ignition" => ResolveIgnitionSwitch( engine?[0] ?? 0 ),
			"shutdown" => engine?[1] ?? 0,
			"backfire" => engine?[2] ?? 0,
			_ => 0
		};
		if ( hash == 0 ) return null;
		if ( cue == "siren" && soundSets.TryGetValue( hash, out var sirens ) )
		{
			foreach ( string variant in new[] { "slow", "fast", "warning" } )
				if ( sirens.TryGetValue( ArchiveIndex.HashName( variant ), out uint sound ) && Sample( sound ) is { } sample )
					return sample;
			return null;
		}
		if ( hornLists.TryGetValue( hash, out var choices ) )
		{
			foreach ( uint sound in choices )
				if ( Sample( sound ) is { } sample ) return sample;
		}
		return Sample( hash ) ?? (cue is "brake" or "wet_brake"
			? Sample( ArchiveIndex.HashName( "bicycle_skids" ) ) : null);
	}

	uint ResolveIgnitionSwitch( uint sound )
	{
		if ( FindParameterRelation( sound ) is not SoundParameterRelation.VariableBlock { Variables.Length: 1 } block ||
			!soundSwitches.TryGetValue( block.Child, out var selector ) )
			return sound;
		var value = block.Variables[0];
		return value.Name == selector.Parameter && value is { Kind: 1, Variance: 0 } ? selector.Select( value.Value ) : 0;
	}

	internal WeaponSample? FindIgnitionRecordingForVehicle( string model, bool release )
	{
		uint hash = ArchiveIndex.HashName( model );
		uint settings = archetypes.AudioHash( hash );
		uint engine = standardEnginesByVehicle.GetValueOrDefault( settings, standardEnginesByVehicle.GetValueOrDefault( hash ) );
		return FindIgnitionRecording( engineCues.GetValueOrDefault( engine )?[0] ?? 0, release );
	}

	WeaponSample? FindIgnitionRecording( uint root, bool release )
	{
		uint ignition = ResolveIgnitionSwitch( root );
		bool hasStopNode = stopSounds.TryGetValue( ignition, out uint stop );
		uint recording = ignition;
		if ( release )
		{
			if ( !hasStopNode || FindSingleSample( ignition, representative: true ) is null ) return null;
			recording = stop;
		}
		else if ( hasStopNode && soundChildren.GetValueOrDefault( ignition ).Children is { Length: 1 } children )
			recording = children[0];

		if ( FindWrappedRecording( recording ) is not { Mix: { VolumeVariance: 0, PitchVariance: 0 } } sample ) return null;

		int volume = sample.Mix.Volume;
		int pitch = sample.Mix.Pitch;
		if ( hasStopNode && !AddFixedMix( ignition ) ) return null;
		if ( ignition != root && (!AddFixedMix( root ) ||
			FindParameterRelation( root ) is not SoundParameterRelation.VariableBlock block || !AddFixedMix( block.Child )) ) return null;
		if ( volume is < short.MinValue or > short.MaxValue || pitch is < short.MinValue or > short.MaxValue ) return null;
		return sample with { Mix = sample.Mix with { Volume = (short)volume, Pitch = (short)pitch } };

		bool AddFixedMix( uint id )
		{
			var mix = soundMixes.GetValueOrDefault( id );
			volume += mix.Volume;
			pitch += mix.Pitch;
			return mix is { VolumeVariance: 0, PitchVariance: 0 };
		}
	}

	void ReadRelations( ArchiveIndex.FileEntry file, byte[] bytes )
	{
		var data = bytes.AsSpan();
		uint type = Word( data );
		if ( type is not (16 or 54 or 151) ) return;
		var relations = AudioRelDirectory.Read( bytes );
		foreach ( var entry in relations.Records )
		{
			uint name = entry.Hash;
			var record = relations.ReadRecord( entry );
			if ( type == 16 )
			{
				ReadSoundCurve( name, record );
				continue;
			}
			if ( type == 151 && !record.IsEmpty )
			{
				if ( record[0] == 50 )
					weaponAudioSettings[name] = new( file, record.ToArray() );
				else if ( record[0] == 17 )
					weaponSoundProfiles[name] = new( name, file, record.ToArray() );
				else if ( record[0] == 9 && record.Length == 76 )
					meleeAudioSettings[name] = new( file, record.ToArray() );
			}

			if ( record.Length >= 16 && type == 151 && record[0] == 3 )
			{
				cars[name] = Word( record[12..] );
				if ( record.Length >= 220 ) electricEnginesByVehicle[name] = Word( record[216..] );
				else electricEnginesByVehicle.Remove( name );
				standardEnginesByVehicle[name] = Word( record[8..] );
				vehicleShutdownCues[name] = ReadCue( record, 236 );
				if ( record.Length >= 20 ) carHornLists[name] = Word( record[16..] );
				else carHornLists.Remove( name );
				vehicleCues[name] = [ReadCue( record, 36 ), ReadCue( record, 44 ), ReadCue( record, 168 ), ReadCue( record, 140 )];
			}
			if ( type == 151 && record.Length >= 98 && record[0] == 16 )
				marineCues[name] = [ReadCue( record, 8 ), ReadCue( record, 20 ), ReadCue( record, 32 ), ReadCue( record, 44 ),
					ReadCue( record, 56 ), ReadCue( record, 86 ), ReadCue( record, 90 ), ReadCue( record, 94 ), ReadCue( record, 130 ),
					ReadCue( record, 138 ), ReadCue( record, 150 ), ReadCue( record, 154 ), ReadCue( record, 158 )];
			if ( type == 151 && record.Length >= 76 && record[0] == 56 )
				bicycleCues[name] = [Word( record[4..] ), Word( record[8..] ), Word( record[12..] ), Word( record[28..] ),
					Word( record[44..] ), Word( record[64..] ), Word( record[68..] ), Word( record[72..] )];
			if ( type == 151 && record.Length >= 176 && record[0] == 5 )
				surfaceCues[name] = (ReadCue( record, 164 ), ReadCue( record, 168 ), ReadCue( record, 172 ), ReadCue( record, 272 ), ReadCue( record, 296 ));
			if ( record.Length >= 48 && type == 151 && record[0] == 108 )
			{
				electricEngines[name] = (Word( record[8..] ), Word( record[44..] ));
				electricStartup[name] = ReadCue( record, 64 );
			}
			if ( record.Length >= 52 && type == 151 && record[0] == 4 )
			{
				standardEngines[name] = (Word( record[48..] ), Word( record[20..] ), Word( record[36..] ));
				engineCues[name] = [ReadCue( record, 116 ), ReadCue( record, 120 ), ReadCue( record, 128 ), ReadCue( record, 144 )];
				upgradedShiftCues[name] = (ReadCue( record, 176 ), ReadCue( record, 180 ));
				shiftVolumeCentibels[name] = unchecked((int)ReadCue( record, 140 ));
			}
			if ( type == 54 && record.Length >= 11 && record[0] == 35 )
			{
				uint sounds = Word( record[7..] );
				if ( sounds <= (record.Length - 11) / sizeof(uint) )
				{
					var hashes = new uint[sounds];
					for ( int j = 0; j < hashes.Length; j++ ) hashes[j] = Word( record[(11 + j * 4)..] );
					hornLists[name] = hashes;
				}
			}
			if ( type == 54 && record.Length >= 9 && record[0] == 32 )
			{
				uint itemCount = Word( record[5..] );
				if ( itemCount <= (record.Length - 9) / 8 )
				{
					var sounds = new Dictionary<uint, uint>();
					for ( int j = 0; j < itemCount; j++ )
						sounds[Word( record[(9 + j * 8)..] )] = Word( record[(13 + j * 8)..] );
					soundSets[name] = sounds;
				}
			}
			if ( record.Length >= 16 && type == 151 && record[0] == 88 )
			{
				engines[name] = Word( record[12..] );
				limiterPops[name] = ReadCue( record, 152 );
			}
			if ( type == 54 && record.Length >= 5 )
			{
				int payloadOffset = SoundHeaderEnd( record );
				if ( payloadOffset <= record.Length )
				{
					var mix = ReadSoundMix( record[..payloadOffset] );
					if ( mix == default ) soundMixes.Remove( name );
					else soundMixes[name] = mix;
					ReadSampleRelation( name, record[0], record[payloadOffset..] );
				}
			}
			if ( record.Length >= 5 && type == 54 && record[0] == 19 )
			{
				int channels = SoundHeaderEnd( record ) + 4;
				if ( record.Length >= channels + 5 * 8 )
					engineSounds[name] = (ReadChannel( record[(channels + 32)..] ), ReadChannel( record[channels..] ),
						ReadChannel( record[(channels + 16)..] ));
				granularProfiles.Remove( name );
				if ( ReadGranularProfile( record, channels ) is { } profile )
					granularProfiles[name] = profile;
			}
		}

		static uint ReadCue( ReadOnlySpan<byte> record, int offset ) => record.Length >= offset + 4 ? Word( record[offset..] ) : 0;
	}

	void ReadSoundCurve( uint name, ReadOnlySpan<byte> record )
	{
		if ( record.Length < 20 ) return;
		var kind = (SoundCurveKind)record[0];
		int requiredLength = kind switch
		{
			SoundCurveKind.Linear => 32,
			SoundCurveKind.Sine => 36,
			SoundCurveKind.EqualPower or SoundCurveKind.DecayingExponential or SoundCurveKind.DecayingSquaredExponential => 20,
			_ => 0
		};
		if ( record.Length != requiredLength ) return;

		var curve = AudioCurveRelations.Read( record );
		float min = curve.Minimum;
		float max = curve.Maximum;
		if ( !float.IsFinite( min ) || !float.IsFinite( max ) || max < min ) return;
		switch ( curve.Value )
		{
			case AudioCurveRelations.Linear { Left: { X: 0f, Y: 0f }, Right: { X: 1f, Y: 1f } } linear
				when BitConverter.SingleToInt32Bits( linear.Left.X ) == 0 && BitConverter.SingleToInt32Bits( linear.Left.Y ) == 0:
				soundCurves[name] = new( kind, min, max );
				break;
			case AudioCurveRelations.Sine sine when float.IsFinite( sine.StartPhase ) && float.IsFinite( sine.EndPhase ) &&
				float.IsFinite( sine.Frequency ) && float.IsFinite( sine.Scale ) && float.IsFinite( sine.Offset ):
				soundCurves[name] = new( kind, min, max, Sine: new( sine.StartPhase, sine.EndPhase, sine.Frequency, sine.Scale, sine.Offset ) );
				break;
			case AudioCurveRelations.EqualPower power:
				soundCurves[name] = new( kind, min, max, power.Flip != 0 );
				break;
			case AudioCurveRelations.HorizontalScale scale when float.IsFinite( scale.Value ):
				soundCurves[name] = new( kind, min, max, HorizontalScaling: scale.Value );
				break;
		}
	}

	void ReadSampleRelation( uint name, byte kind, ReadOnlySpan<byte> payload )
	{
		silentWrappers.Remove( name );
		wrappers.Remove( name );
		soundEnvelopes.Remove( name );
		randomizedSounds.Remove( name );
		automationSounds.Remove( name );
		automationNotes.Remove( name );
		modularSynths.Remove( name );
		parameterRelations.Remove( name );
		retriggeredSounds.Remove( name );
		loopingSounds.Remove( name );
		streamingSounds.Remove( name );
		collapsingStereoSounds.Remove( name );
		conditionalSounds.Remove( name );
		soundSwitches.Remove( name );
		twinLoops.Remove( name );
		soundCrossfades.Remove( name );
		samples.Remove( name );
		stopSounds.Remove( name );
		soundChildren[name] = (kind, []);
		switch ( kind )
		{
			case 12 when payload.Length >= 9:
				samples[name] = ReadChannel( payload );
				break;
			case 1 when payload.Length >= 14:
				var loop = new LoopingSound( BinaryPrimitives.ReadInt16LittleEndian( payload ), BinaryPrimitives.ReadInt16LittleEndian( payload[2..] ),
					BinaryPrimitives.ReadInt16LittleEndian( payload[4..] ), Word( payload[6..] ), Word( payload[10..] ) );
				loopingSounds[name] = loop;
				soundChildren[name] = (kind, [loop.Child]);
				break;
			case 2 when payload.Length == 76:
				uint child = Word( payload[56..] );
				soundEnvelopes[name] = new( BinaryPrimitives.ReadUInt16LittleEndian( payload ), BinaryPrimitives.ReadUInt16LittleEndian( payload[2..] ),
					BinaryPrimitives.ReadUInt16LittleEndian( payload[4..] ), BinaryPrimitives.ReadUInt16LittleEndian( payload[6..] ),
					payload[8], payload[9], (int)Word( payload[10..] ), BinaryPrimitives.ReadUInt16LittleEndian( payload[14..] ),
					(int)Word( payload[16..] ), (int)Word( payload[20..] ), child,
					Word( payload[24..] ), Word( payload[28..] ), Word( payload[32..] ),
					payload.Slice( 36, 20 ).IndexOfAnyExcept( (byte)0 ) >= 0,
					(int)Word( payload[60..] ), Word( payload[64..] ) );
				soundChildren[name] = (kind, [child]);
				break;
			case 6 when payload.Length >= 15 && payload.Length == 15 + payload[14] * 5:
				uint wrappedChild = Word( payload );
				var wrapperVariables = new WrapperVariable[payload[14]];
				for ( int i = 0; i < wrapperVariables.Length; i++ )
				{
					var entry = payload[(15 + i * 5)..];
					wrapperVariables[i] = new( Word( entry ), entry[4] );
				}
				wrappers[name] = new( wrappedChild, BinaryPrimitives.ReadInt32LittleEndian( payload[4..] ), Word( payload[8..] ),
					BinaryPrimitives.ReadInt16LittleEndian( payload[12..] ), Array.AsReadOnly( wrapperVariables ) );
				if ( payload.IndexOfAnyExcept( (byte)0 ) < 0 ) silentWrappers.Add( name );
				else soundChildren[name] = (kind, [wrappedChild]);
				break;
			case 5 when payload.Length >= 12:
				stopSounds[name] = Word( payload[4..] );
				soundChildren[name] = (kind, [Word( payload )]);
				break;
			case 20 when payload.Length >= 4:
			case 27 when payload.Length >= 4:
				soundChildren[name] = (kind, [Word( payload )]);
				break;
			case 25 when SoundParameterRelation.ReadVariableBlock( payload ) is { } variables:
				parameterRelations[name] = variables;
				soundChildren[name] = (kind, [variables.Child]);
				break;
			case 22 when payload.Length >= 5 && payload.Length == 5 + payload[4] * sizeof(uint):
				ReadChildren( payload[4..], sizeof(uint) );
				soundSwitches[name] = new( Word( payload ), soundChildren[name].Children );
				break;
			case 28 when SoundParameterRelation.ReadParameterTransform( payload ) is { } transform:
				parameterRelations[name] = transform;
				soundChildren[name] = (kind, [transform.Child]);
				break;
			case 26 when payload.Length == 21:
				var condition = new ConditionalSound( Word( payload ), Word( payload[4..] ), Word( payload[8..] ),
					payload[12], BinaryPrimitives.ReadSingleLittleEndian( payload[13..] ), Word( payload[17..] ) );
				conditionalSounds[name] = condition;
				soundChildren[name] = (kind, [condition.WhenTrue, condition.WhenFalse]);
				break;
			case 3 when payload.Length >= 29:
				twinLoops[name] = new( BinaryPrimitives.ReadUInt16LittleEndian( payload ), BinaryPrimitives.ReadUInt16LittleEndian( payload[2..] ),
					BinaryPrimitives.ReadUInt16LittleEndian( payload[4..] ), BinaryPrimitives.ReadUInt16LittleEndian( payload[6..] ),
					Word( payload[8..] ), Word( payload[12..] ), Word( payload[16..] ), Word( payload[20..] ), Word( payload[24..] ) );
				ReadChildren( payload[28..], 4 );
				break;
			case 7:
			case 13 when payload.Length > 0 && payload.Length >= 1 + payload[0] * 4:
				ReadChildren( payload, 4 );
				break;
			case 8 when payload.Length >= 5 && payload.Length == 5 + payload[4] * sizeof(uint):
				ReadChildren( payload[4..], sizeof(uint) );
				streamingSounds[name] = new( BinaryPrimitives.ReadInt32LittleEndian( payload ),
					Array.AsReadOnly( soundChildren[name].Children ), soundMixes.GetValueOrDefault( name ) );
				break;
			case 9 when payload.Length >= 28:
				var retrigger = new RetriggeredSound( BinaryPrimitives.ReadInt16LittleEndian( payload ),
					BinaryPrimitives.ReadUInt16LittleEndian( payload[2..] ), BinaryPrimitives.ReadUInt16LittleEndian( payload[4..] ),
					BinaryPrimitives.ReadUInt16LittleEndian( payload[6..] ), Word( payload[8..] ), Word( payload[12..] ),
					Word( payload[16..] ), Word( payload[20..] ), Word( payload[24..] ) );
				retriggeredSounds[name] = retrigger;
				soundChildren[name] = (kind, [retrigger.Start, retrigger.Repeat, retrigger.Stop]);
				break;
			case 10 when payload.Length >= 45:
				var crossfade = new SoundCrossfade( Word( payload ), Word( payload[4..] ), payload[8],
					BinaryPrimitives.ReadSingleLittleEndian( payload[9..] ), BinaryPrimitives.ReadSingleLittleEndian( payload[13..] ),
					BinaryPrimitives.ReadInt32LittleEndian( payload[17..] ), Word( payload[21..] ),
					payload.Slice( 25, 20 ).IndexOfAnyExcept( (byte)0 ) >= 0 );
				soundCrossfades[name] = crossfade;
				soundChildren[name] = (kind, [crossfade.Near, crossfade.Far]);
				break;
			case 11 when payload.Length == 45:
				var stereo = new CollapsingStereoSound( Word( payload ), Word( payload[4..] ),
					BinaryPrimitives.ReadSingleLittleEndian( payload[8..] ), BinaryPrimitives.ReadSingleLittleEndian( payload[12..] ),
					Word( payload[16..] ), Word( payload[20..] ), Word( payload[24..] ), Word( payload[28..] ), Word( payload[32..] ),
					BinaryPrimitives.ReadSingleLittleEndian( payload[36..] ), Word( payload[40..] ), payload[44] );
				collapsingStereoSounds[name] = stereo;
				soundChildren[name] = (kind, [stereo.Left, stereo.Right]);
				break;
			case 14 when payload.Length >= 3 && payload[1] < payload.Length - 2:
				var table = payload[(2 + payload[1])..];
				int count = table[0];
				if ( count > (table.Length - 1) / 8 ) break;
				var variants = new SoundVariation[count];
				var sounds = new uint[count];
				for ( int i = 0; i < count; i++ )
				{
					var entry = table[(1 + i * 8)..];
					sounds[i] = Word( entry );
					variants[i] = new( sounds[i], BitConverter.UInt32BitsToSingle( Word( entry[4..] ) ) );
				}
				randomizedSounds[name] = new( payload[0], payload.Slice( 2, payload[1] ).ToArray(), variants );
				soundChildren[name] = (kind, sounds);
				break;
			case 30 when payload.Length >= 32:
				uint outputCount = Word( payload[28..] );
				if ( outputCount > (payload.Length - 32) / 8 ) break;
				var outputs = new AutomationOutput[outputCount];
				for ( int i = 0; i < outputs.Length; i++ )
				{
					var entry = payload[(32 + i * 8)..];
					outputs[i] = new( unchecked((int)Word( entry )), Word( entry[4..] ) );
				}
				automationSounds[name] = new( Word( payload ), BinaryPrimitives.ReadSingleLittleEndian( payload[4..] ),
					BinaryPrimitives.ReadSingleLittleEndian( payload[8..] ), Word( payload[12..] ), Word( payload[16..] ),
					Word( payload[20..] ), Word( payload[24..] ), outputs );
				break;
			case 33 when !payload.IsEmpty && payload[0] <= (payload.Length - 1) / 7:
				var notes = new AutomationNote[payload[0]];
				for ( int i = 0; i < notes.Length; i++ )
				{
					var entry = payload[(1 + i * 7)..];
					notes[i] = new( entry[0], entry[1], entry[2], Word( entry[3..] ) );
				}
				automationNotes[name] = notes;
				break;
			case 18 when payload.Length >= 40:
				uint bindingCount = Word( payload[36..] );
				if ( bindingCount > (payload.Length - 40) / 12 ) break;
				uint[] tracks = [Word( payload[20..] ), Word( payload[24..] ), Word( payload[28..] ), Word( payload[32..] )];
				var bindings = new SynthBinding[bindingCount];
				for ( int i = 0; i < bindings.Length; i++ )
				{
					var entry = payload[(40 + i * 12)..];
					bindings[i] = new( Word( entry ), Word( entry[4..] ), BinaryPrimitives.ReadSingleLittleEndian( entry[8..] ) );
				}
				uint trackCount = Word( payload[16..] );
				modularSynths[name] = new( Word( payload ), Word( payload[4..] ), BinaryPrimitives.ReadSingleLittleEndian( payload[8..] ),
					unchecked((int)Word( payload[12..] )), trackCount, tracks, bindings );
				if ( payload.Length == 52 && trackCount == 2 )
					soundChildren[name] = (kind, tracks[..2]);
				break;
		}

		void ReadChildren( ReadOnlySpan<byte> table, int stride )
		{
			if ( table.Length == 0 || table[0] > (table.Length - 1) / stride ) return;
			var children = new uint[table[0]];
			for ( int i = 0; i < children.Length; i++ )
				children[i] = Word( table[(1 + i * stride)..] );
			soundChildren[name] = (kind, children);
		}
	}

	static GranularProfile ReadGranularProfile( ReadOnlySpan<byte> record, int channels )
	{
		const int channelCount = 6;
		int clockTable = channels + 120;
		if ( record.Length <= clockTable ) return null;
		int clockCount = record[clockTable++];
		int clock = record[channels + channelCount * 8 + 1];
		if ( clock >= clockCount || record.Length < clockTable + clockCount * 8 ) return null;
		var clockData = record[(clockTable + clock * 8)..];
		float min = BinaryPrimitives.ReadSingleLittleEndian( clockData );
		float max = BinaryPrimitives.ReadSingleLittleEndian( clockData[4..] );
		if ( !float.IsFinite( min ) || !float.IsFinite( max ) || min <= 0 || max <= min ) return null;
		var tracks = new GranularChannel[channelCount];
		const int channelGainOffset = 104;
		uint bank = Word( record[channels..] );
		for ( int i = 0; i < channelCount; i++ )
		{
			var entry = ReadChannel( record[(channels + i * 8)..] );
			if ( entry.Bank != bank || entry.Stream == 0 ) return null;
			if ( i < 4 && record[channels + channelCount * 8 + i * 8 + 1] != clock ) return null;
			short gain = BinaryPrimitives.ReadInt16LittleEndian( record[(channels + channelGainOffset + i * 2)..] );
			tracks[i] = new( entry.Stream, gain );
		}
		return new( tracks, min, max );
	}

	static Channel ReadChannel( ReadOnlySpan<byte> data ) => new( Word( data ), Word( data[4..] ) & 0x1fffffff );

	static int SoundHeaderEnd( ReadOnlySpan<byte> record )
	{
		ReadOnlySpan<byte> fieldWidths = [4, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 4, 2, 2, 2, 4,
			2, 2, 2, 2, 4, 2, 1, 1, 1, 4, 4, 2, 2, 2, 2, 2];
		int end = 5;
		for ( int group = 0; group < 4; group++ )
		{
			byte flags = record[1 + group];
			if ( flags == 0xaa ) continue;
			for ( int bit = 0; bit < 8; bit++ )
				if ( (flags & (1 << bit)) != 0 ) end += fieldWidths[group * 8 + bit];
		}
		return end;
	}

	static SoundMix ReadSoundMix( ReadOnlySpan<byte> header )
	{
		byte flags = header[1];
		if ( flags == 0xAA || (flags & 0x3C) == 0 ) return default;
		int offset = 5 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 2) != 0 ? 2 : 0);
		short volume = (flags & 4) != 0 ? BinaryPrimitives.ReadInt16LittleEndian( header[offset..] ) : (short)0;
		if ( (flags & 4) != 0 ) offset += 2;
		ushort volumeVariance = (flags & 8) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian( header[offset..] ) : (ushort)0;
		if ( (flags & 8) != 0 ) offset += 2;
		short pitch = (flags & 16) != 0 ? BinaryPrimitives.ReadInt16LittleEndian( header[offset..] ) : (short)0;
		if ( (flags & 16) != 0 ) offset += 2;
		ushort pitchVariance = (flags & 32) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian( header[offset..] ) : (ushort)0;
		return new( volume, volumeVariance, pitch, pitchVariance );
	}

	static uint Word( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadUInt32LittleEndian( data );
}
