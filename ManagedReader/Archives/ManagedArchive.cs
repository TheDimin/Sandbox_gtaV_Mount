using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed partial class ManagedArchive : IDisposable
{
	readonly ArchiveIndex index;
	internal YtypCatalog.Archetype? FindArchetype( uint hash ) => index.FindArchetype( hash )?.Data;
	readonly ArchiveContent content;
	readonly MountCatalog catalog;
	readonly WorldMetadata world;
	readonly TextureDictionaryReader textures;
	readonly CollisionReader collision;
	internal VehicleArchetypes VehicleArchetypes { get; }
	readonly Lazy<Dictionary<string, VehicleHandling.Record>> vehicleHandling;
	readonly Lazy<VehicleAudioCatalog> vehicleAudio;
	readonly Lazy<AudioRelConfig.Configuration> audioConfiguration;
	readonly Lazy<AudioMixRelations> audioMix;
	readonly Lazy<AudioCategoryRelations> audioCategories;
	readonly Lazy<AudioCurveRelations> audioCurves;
	readonly Lazy<Task> vehicleAudioWarmup;
	readonly Lazy<WorldZone[]> worldZones;
	readonly Lazy<VehiclePopulation> vehiclePopulation;
	readonly Lazy<VehicleAppearance> vehicleAppearance;
	readonly Lazy<WeaponDefinitions.Catalog> weaponDefinitions;
	readonly Lazy<Dictionary<string, WeaponDefinitions.AnimationSet>> weaponAnimationSets;
	readonly Lazy<Dictionary<string, WeaponDefinitions.AnimationSet>> firstPersonWeaponAnimationSets;
	readonly Lazy<Dictionary<string, WeaponDefinitions.AnimationSet>> idleWeaponAnimationSets;
	readonly Lazy<Dictionary<string, WeaponDefinitions.AnimationSet>> aimedWeaponAnimationSets;
	readonly Lazy<Dictionary<string, WeaponDefinitions.AnimationSet>> scopedWeaponAnimationSets;
	readonly Lazy<Dictionary<string, WeaponDefinitions.AnimationSet>> gangOneHandedWeaponAnimationSets;
	readonly Lazy<WeaponClipSets> weaponClipSets;
	readonly Lazy<WeaponMeleeActions> weaponMeleeActions;
	readonly Lazy<Dictionary<uint, WeaponParticleCatalog.Effect>> weaponParticles;
	readonly Lazy<ScenarioParking.Region[]> scenarioParking;
	int disposed;

	internal ManagedArchive( string directory, string cacheDirectory = null )
	{
		index = ArchiveIndex.Open( directory, cacheDirectory: cacheDirectory );
		content = new ArchiveContent( directory, index );
		weaponDefinitions = new( () => WeaponDefinitions.Read( index, content ) );
		weaponAnimationSets = new( () => WeaponDefinitions.ReadAnimationSets( index, content ) );
		firstPersonWeaponAnimationSets = new( () => WeaponDefinitions.ReadAnimationSets( index, content, "FirstPersonRNG" ) );
		idleWeaponAnimationSets = new( () => WeaponDefinitions.ReadAnimationSets( index, content, "FirstPerson" ) );
		aimedWeaponAnimationSets = new( () => WeaponDefinitions.ReadAnimationSets( index, content, "FirstPersonAiming" ) );
		scopedWeaponAnimationSets = new( () => WeaponDefinitions.ReadAnimationSets( index, content, "FirstPersonScope" ) );
		gangOneHandedWeaponAnimationSets = new( () => WeaponDefinitions.ReadAnimationSets( index, content, "Gang1H" ) );
		weaponClipSets = new( () => WeaponClipSets.Read( index, content ) );
		weaponMeleeActions = new( () => WeaponMeleeActions.Read( index, content ) );
		weaponParticles = new( () => WeaponParticleCatalog.Read( index, content ) );
		catalog = new MountCatalog( index, content );
		world = new WorldMetadata( index, content );
		textures = new TextureDictionaryReader( content );
		collision = new CollisionReader( index, content );
		VehicleArchetypes = VehicleArchetypes.Read( index, content );
		vehicleHandling = new( ReadVehicleHandlingCatalog );
		vehicleAudio = new( () => new VehicleAudioCatalog( index, content, VehicleArchetypes ) );
		audioConfiguration = new( () => AudioRelConfig.ReadActive( index, content ) );
		audioMix = new( () => new AudioMixRelations( index, content ) );
		audioCategories = new( () => new AudioCategoryRelations( index, content ) );
		audioCurves = new( () => new AudioCurveRelations( index, content ) );
		vehicleAudioWarmup = new( () => Task.Run( () =>
		{
			try
			{
				CheckOpen();
				_ = vehicleAudio.Value;
				_ = audioCurves.Value;
			}
			catch ( ObjectDisposedException ) when ( Volatile.Read( ref disposed ) != 0 ) { }
			catch ( Exception error ) when ( error is not OutOfMemoryException )
			{
				new Sandbox.Diagnostics.Logger( "GTA audio" ).Warning( error, "Could not preload GTA vehicle audio metadata." );
			}
		} ) );
		worldZones = new( () => WorldZone.Read( index, content ) );
		vehiclePopulation = new( () => VehiclePopulation.Read( index, content, worldZones.Value ) );
		scenarioParking = new( () => ScenarioParking.Read( index, content, message => WorldSession.StreamingLog.Warning( message ) ) );
		vehicleAppearance = new( () => VehicleAppearance.Read( index, content, message => WorldSession.StreamingLog.Warning( message ) ) );
	}

	internal ScenarioParking.Region[] ReadScenarioParking() => scenarioParking.Value;

	internal IReadOnlyDictionary<string, float> ReadWeatherRain()
	{
		CheckOpen();
		var result = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		if ( index.Find( ArchiveIndex.HashName( "weather" ), ".xml" ) is not { } file ) return result;
		try
		{
			var types = ArchiveXml.Read( content.Extract( file ) ).Root?.Element( "WeatherTypes" );
			if ( types is null ) return result;
			foreach ( var row in types.Elements() )
			{
				string name = row.Element( "Name" )?.Value.Trim();
				string rain = row.Element( "Rain" )?.Attribute( "value" )?.Value;
				if ( !string.IsNullOrEmpty( name ) && float.TryParse( rain, System.Globalization.NumberStyles.Float,
					System.Globalization.CultureInfo.InvariantCulture, out float amount ) && float.IsFinite( amount ) )
					result[name] = Math.Clamp( amount, 0f, 1f );
			}
		}
		catch ( Exception e ) when ( e is IOException or InvalidDataException or System.Xml.XmlException )
		{
			WorldSession.StreamingLog.Warning( $"Could not read GTA weather presets: {e.Message}" );
		}
		return result;
	}

	internal bool HasEngineLayers( string model ) => vehicleAudio.IsValueCreated && vehicleAudio.Value.FindEngine( model ) is not null;

	internal Task WarmVehicleAudioAsync() => vehicleAudioWarmup.Value;

	internal AudioRelConfig.Configuration ReadAudioConfiguration()
	{
		CheckOpen();
		return audioConfiguration.Value;
	}

	internal AudioMixRelations.ResolvedScene ReadAudioMixScene( uint id )
	{
		CheckOpen();
		return audioMix.Value.ResolveScene( id );
	}

	internal IReadOnlyDictionary<uint, AudioCategoryRelations.Category> ReadAudioCategories()
	{
		CheckOpen();
		return audioCategories.Value.Categories;
	}

	internal IReadOnlyDictionary<uint, AudioCurveRelations.Curve> ReadAudioCurves()
	{
		CheckOpen();
		return audioCurves.Value.Curves;
	}

	internal (VehicleAudioCatalog.TwinLoopSound Timing, AudioCurveRelations.Curve Curve,
		VehicleAudioCatalog.WeaponSample First, VehicleAudioCatalog.WeaponSample Second)? FindSurfaceTwinLoop( string role, string material )
	{
		CheckOpen();
		return vehicleAudio.Value.FindSurfaceSound( role, material ) is { } surface ? FindTwinLoop( surface.Root ) : null;
	}

	internal (VehicleAudioCatalog.TwinLoopSound Timing, AudioCurveRelations.Curve Curve,
		VehicleAudioCatalog.WeaponSample First, VehicleAudioCatalog.WeaponSample Second)? FindTwinLoop( uint sound )
	{
		CheckOpen();
		var audio = vehicleAudio.Value;
		if ( audio.ReadWeaponSoundGraph( sound ) is not [var root, var first, var second]
			|| root.Kind != 3 || root.Children is not [var firstId, var secondId]
			|| first.Id != firstId || second.Id != secondId || first.Sample is not { } a || second.Sample is not { } b
			|| audio.FindTwinLoop( root.Id ) is not { } timing
			|| !audioCurves.Value.Curves.TryGetValue( timing.CrossfadeCurve, out var curve ) )
			return null;

		return (timing, curve, a, b);
	}

	internal VehicleAudioCatalog.Wave? FindVehicleEngine( string model )
	{
		CheckOpen();
		return vehicleAudio.Value.FindEngine( model );
	}

	internal (VehicleAudioCatalog.RandomizedSound Selection, VehicleAudioCatalog.SoundMix LoopMix,
		VehicleAudioCatalog.SoundMix SelectionMix, VehicleAudioCatalog.WeaponSample[] Samples)? FindRandomizedRecordingLoop( uint sound )
	{
		CheckOpen();
		return vehicleAudio.Value.FindRandomizedRecordingLoop( sound );
	}

	internal VehicleAudioCatalog.SurfaceSound FindSurfaceSound( string role, string material, bool exactMaterial )
	{
		CheckOpen();
		return vehicleAudio.Value.FindSurfaceSound( role, material, exactMaterial );
	}

	Dictionary<string, VehicleHandling.Record> ReadVehicleHandlingCatalog()
	{
		var documents = index.Files.ToArray()
			.Where( file => file.Stem == "handling" && file.Extension == ".meta" && index.Ranks[file.Rank].Active )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder )
			.Select( file => ArchiveXml.Read( content.Extract( file ) ) );
		return VehicleHandling.ReadRecords( documents );
	}

	internal VehicleHandling ReadVehicleHandling( string model ) => VehicleArchetypes.HandlingId( model ) is { Length: > 0 } id
		? vehicleHandling.Value.GetValueOrDefault( id )?.Road : null;

	internal sealed record VehicleCoverage( string Model, string Type, string Pack, string Layout, string Handling,
		string[] SubHandling, string Flags, int LayoutSeats, int Seats, string[] SeatsWithoutDirectEntry, string[] Wheels, int Sections, bool Collision,
		string CollisionSource, uint AudioHash, bool GranularEngineAudio, string Controller, string[] PendingAbilities, string Error )
	{
		public VehicleHandling.BikeHandling BikeHandling { get; init; }
	}

	internal IEnumerable<VehicleCoverage> ReadVehicleCoverage()
	{
		foreach ( var v in VehicleArchetypes.Definitions.OrderBy( vehicle => vehicle.Model, StringComparer.Ordinal ) )
		{
			var handling = vehicleHandling.Value.GetValueOrDefault( v.HandlingId ?? "" );
			string[] wheels = [];
			int sections = 0;
			int seatCount = 0;
			string[] seatsWithoutDirectEntry = [];
			bool hasCollision = false;
			string collisionSource = "None";
			string error = null;
			string controller = "Family controller pending";
			if ( index.FindId( ArchiveIndex.HashName( v.Model ), ".yft" ) is int id )
			{
				try
				{
					using var fragment = ReadDrawable( new( Kind.Fragment, (uint)id, 0, "fragments/" + v.Model ) );
					sections = fragment.Geometry.Sections.Count;
					hasCollision = fragment.Metadata.ReadInt32() != 0;
					collisionSource = hasCollision ? "Fragment" : "None";
					var sockets = fragment.Geometry.ReadVehicleAttachments();
					var bones = sockets.Select( socket => socket.Name ).ToHashSet( StringComparer.OrdinalIgnoreCase );
					var fittedSeats = v.Seats.Where( seat => bones.Contains( seat.Bone ) ).ToArray();
					seatCount = fittedSeats.Length;
					seatsWithoutDirectEntry = fittedSeats.Where( seat => !seat.Doors.Any( door => door.ViaSeat is null ) ).Select( seat => seat.Bone ).ToArray();
					wheels = sockets.Select( socket => socket.Name ).Where( name => name.StartsWith( "wheel_", StringComparison.Ordinal ) ).ToArray();
					if ( v.IsTwoWheeler )
					{
						if ( wheels.Length != 2 || !bones.Contains( "wheel_lf" ) || !bones.Contains( "wheel_lr" ) )
							controller = "Complete fragment: unsupported two-wheel layout";
						else if ( handling?.Road?.Bike is null )
							controller = "Complete fragment: bike handling unavailable";
						else if ( !fittedSeats.Any( seat => seat.Driver ) )
							controller = "Complete fragment: missing rider seat";
						else if ( !HasVehicleMesh( Kind.VehicleBody, (uint)id, v.Model, out bool bodyCollision )
							|| !HasVehicleMesh( Kind.VehicleWheel, (uint)id, v.Model, out _ )
							|| !HasVehicleMesh( Kind.VehicleWheel, (uint)id, v.Model, out _, member: 1 ) )
							controller = "Complete fragment: missing separate body or wheel geometry";
						else if ( !bodyCollision )
							controller = "Complete fragment: chassis collision unavailable";
						else
						{
							collisionSource = "Body collision";
							controller = "Two-wheel rig candidate";
						}
					}
					else if ( v.IsCar )
					{
						var roadWheels = VehicleRigLayout.RoadWheelSockets( wheels );
						bool hasBody = HasVehicleMesh( Kind.VehicleBody, (uint)id, v.Model, out bool bodyCollision );
						if ( !hasBody || !HasVehicleMesh( Kind.VehicleWheel, (uint)id, v.Model, out _ ) )
							controller = "Complete fragment: missing separate body or wheel geometry";
						else if ( handling?.Road is null )
							controller = "Complete fragment: road handling unavailable";
						else if ( !bodyCollision )
							controller = "Complete fragment: chassis collision unavailable";
						else if ( roadWheels.Length == 0 || handling.Road.HasTracks )
						{
							collisionSource = "Body collision";
							controller = "Fixed-wheel chassis candidate";
						}
						else if ( !fittedSeats.Any( seat => seat.Driver ) )
							controller = "Complete fragment: missing driver seat";
						else
						{
							var centers = roadWheels.Select( name => sockets.First( socket => socket.Name == name ).Position ).ToArray();
							if ( VehicleRigLayout.HasRoadWheelLayout( centers ) )
							{
								collisionSource = "Body collision";
								controller = roadWheels.Length == 4 ? "Four-wheel controller candidate" : "Multi-axle controller candidate";
							}
							else controller = "Complete fragment: invalid axle positions";
						}
					}
				}
				catch ( Exception exception ) when ( exception is not OutOfMemoryException )
				{
					error = exception.Message;
				}
			}
			else error = "Missing fragment";
			yield return new( v.Model, v.Type, v.SourcePack, v.Layout, v.HandlingId,
				handling?.SubHandling.Select( record => record.Type ).ToArray() ?? [], v.Flags, v.Seats.Length, seatCount, seatsWithoutDirectEntry,
				wheels, sections, hasCollision, collisionSource, v.AudioHash, vehicleAudio.Value.FindEngine( v.Model ) is not null, controller,
				PendingAbilities( v, handling ).ToArray(), error )
			{
				BikeHandling = v.IsTwoWheeler ? handling?.Road?.Bike : null
			};
		}
	}

	static IEnumerable<string> PendingAbilities( VehicleArchetypes.Definition vehicle, VehicleHandling.Record handling )
	{
		foreach ( var flag in (vehicle.Flags ?? "").Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) )
		{
			switch ( flag )
			{
				case "FLAG_HAS_PARACHUTE": yield return "Parachute"; break;
				case "FLAG_JUMPING_CAR": yield return "Jump"; break;
				case "FLAG_HAS_ROCKET_BOOST": yield return "Rocket boost"; break;
			}
		}
		foreach ( var type in handling?.SubHandling.Select( sub => sub.Type ).Distinct() ?? [] )
		{
			if ( type == "CSpecialFlightHandlingData" && vehicle.IsCar )
				yield return "TODO: car flight after planes and helicopters";
			else if ( type != "CCarHandlingData" )
				yield return type;
		}
	}

	bool HasVehicleMesh( Kind kind, uint file, string model, out bool hasBodyCollision, uint member = 0 )
	{
		using var drawable = ReadDrawable( new( kind, file, member, "fragments/" + model ) );
		hasBodyCollision = kind == Kind.VehicleBody && drawable.Metadata.ReadInt32() < 0;
		return drawable.Geometry.Sections.Count > 0;
	}

	internal MountedVehicleOptions.Option[] ReadVehicleOptions( string model )
	{
		CheckOpen();
		var definition = VehicleArchetypes.FindFragment( $"fragments/{model}" );
		if ( definition is null ) return [];
		var options = new List<MountedVehicleOptions.Option>( VehicleOptions.Read( index, content, definition ) );
		if ( options.Count == 0 ) return [];
		bool windows = false, plates = false, headlights = false, primaryPaint = false;
		if ( index.FindId( ArchiveIndex.HashName( model ), ".yft" ) is int file )
		{
			using var body = ReadDrawable( new Entry( Kind.VehicleBody, (uint)file, 0, $"fragments/{model}/body" ) );
			windows = body.Geometry.Sections.Any( section => section.Material.Name == 0x7C98D207 );
			plates = body.Geometry.Sections.Any( section => section.Material.Name == 0x8A7A2BEF );
			headlights = body.Geometry.ReadVehicleBones().Any( bone => bone.Name is "headlight_l" or "headlight_r" );
			primaryPaint = body.Geometry.Sections.Any( section => section.Material is { VehiclePaint: true, PrimaryPaint: true } );
		}

		bool hasWheels = options.Any( option => option.Category == "Wheels" && option.ModelPath is not null );
		options.RemoveAll( option => option.Category switch
		{
			"Window tint" => !windows,
			"Plates" => !plates,
			"Xenon lights" => !headlights,
			"Primary paint" => !primaryPaint,
			"Wheels" => option.ModelPath is null,
			"Wheel color" => !hasWheels,
			_ => false
		} );
		var hornSamples = new HashSet<(ArchiveIndex.FileEntry Bank, uint Stream)>();
		for ( int i = 0; i < options.Count; i++ )
		{
			var option = options[i];
			if ( option.Category == "Horns" && vehicleAudio.Value.FindHorn( option.Id ) is { } sample && hornSamples.Add( sample ) )
				options[i] = option with { SoundPath = $"mount://gtav/vehicle-horns/{option.Id}.sound" };
		}
		options.RemoveAll( option => option.Category == "Horns" && option.SoundPath is null );
		return options.ToArray();
	}

	internal bool HasVehicleHorn( string name ) => vehicleAudio.Value.FindHorn( name ) is not null;
	internal VehicleAudioCatalog.SynthSource[] FindDefaultHornSynths( string model )
	{
		CheckOpen();
		return vehicleAudio.Value.FindDefaultHornSynths( model );
	}

	internal float GetGearChangeGain( string model ) => vehicleAudio.Value.GetGearChangeGain( model );
	internal VehicleAudioCatalog.ShiftRecording[] SelectShiftRecordings( string model, string cue, Random random )
		=> vehicleAudio.Value.SelectShiftRecordings( model, cue, random );
	internal VehicleAudioCatalog.ShiftRecording[] SelectRoadPopRecordings( string model, string cue, Random random )
		=> vehicleAudio.Value.SelectRoadPopRecordings( model, cue, random );

	internal (Stream Bank, uint Stream, ArchiveIndex.FileEntry File, VehicleAudioCatalog.SoundMix Mix)? OpenVehicleBikeCue( string name, bool marine = false )
	{
		CheckOpen();
		int separator = name.IndexOf( "__", StringComparison.Ordinal );
		if ( separator <= 0 ) return null;
		string model = name[..separator], cueName = name[(separator + 2)..];
		if ( !marine && cueName is "ignition" or "ignition_stop" &&
			vehicleAudio.Value.FindIgnitionRecordingForVehicle( model, cueName == "ignition_stop" ) is { } ignition )
			return (content.OpenBinaryStream( ignition.Bank ), ignition.Stream, ignition.Bank, ignition.Mix);
		return (marine ? vehicleAudio.Value.FindMarineCue( model, cueName ) : vehicleAudio.Value.FindBikeCue( model, cueName )) is { } cue
			? (content.OpenBinaryStream( cue.Bank ), cue.Stream, cue.Bank, default) : null;
	}

	internal (bool HasRelease, bool HasStartup) FindEngineStartStages( string model )
	{
		CheckOpen();
		var audio = vehicleAudio.Value;
		return (audio.FindBikeCue( model, "ignition_stop" ) is not null, audio.FindBikeCue( model, "startup" ) is not null);
	}

	internal IEnumerable<(ArchiveIndex.FileEntry File, uint[] Streams, int[] Indices, bool[] Loops)> FindVehicleHornBanks( string name )
	{
		CheckOpen();
		var choices = vehicleAudio.Value.FindHornChoices( name );
		foreach ( var group in choices.Select( (sample, index) => (sample, index) ).GroupBy( choice => choice.sample.Bank ) )
			yield return (group.Key, group.Select( choice => choice.sample.Stream ).ToArray(),
				group.Select( choice => choice.index ).ToArray(), group.Select( choice => choice.sample.ContinuousLoop ).ToArray());
	}

	internal (ArchiveIndex.FileEntry Bank, uint Stream, float Weight)[] FindVehiclePopVariations( string name, out double silenceWeight )
	{
		CheckOpen();
		int separator = name.IndexOf( "__", StringComparison.Ordinal );
		silenceWeight = 0;
		return separator <= 0 ? [] : vehicleAudio.Value.FindRoadPopVariations( name[..separator], name[(separator + 2)..], out silenceWeight );
	}

	internal VehicleAudioCatalog.WeaponAudioSettings? FindWeaponAudioSettings( string name, string model )
		=> FindWeaponDefinition( name, model ) is { AudioId: > 0 } weapon ? vehicleAudio.Value.FindWeaponSettings( weapon.AudioId ) : null;

	internal VehicleAudioCatalog.WeaponAudioLayer[] FindWeaponFireLayers( uint audioId, bool suppressed, bool player )
		=> audioId == 0 ? [] : vehicleAudio.Value.FindFireLayers( audioId, suppressed, player );
	internal VehicleAudioCatalog.WeaponFireRetrigger? FindWeaponFireRetrigger( uint audioId, bool suppressed, bool player, bool automatic = false )
		=> audioId == 0 ? null : vehicleAudio.Value.FindFireRetrigger( audioId, suppressed, player, automatic );
	internal VehicleAudioCatalog.WeaponAudioLayer[] FindWeaponAudioLayers( uint root )
		=> vehicleAudio.Value.FindWeaponPlaybackLayers( root );

	internal VehicleAudioCatalog.WeaponSoundProfile[] FindWeaponSoundProfiles( string name, string model )
		=> FindWeaponDefinition( name, model ) is { AudioId: > 0 } weapon ? vehicleAudio.Value.FindWeaponSoundProfiles( weapon.AudioId ) : [];

	internal VehicleAudioCatalog.WeaponSample[] FindWeaponAudioSamples( uint profile, int offset )
		=> vehicleAudio.Value.FindWeaponSamples( profile, offset );

	internal VehicleAudioCatalog.WeaponSample? FindWeaponAudioSample( uint sound )
		=> vehicleAudio.Value.FindWeaponSample( sound );

	internal VehicleAudioCatalog.WeaponSample? FindWrappedAudioRecording( uint sound )
	{
		CheckOpen();
		return vehicleAudio.Value.FindWrappedRecording( sound );
	}

	internal VehicleAudioCatalog.StreamingSound FindStreamingSound( uint sound )
	{
		CheckOpen();
		return vehicleAudio.Value.FindStreamingSound( sound );
	}

	internal VehicleAudioCatalog.WeaponSample[] FindLayeredDefaultHorn( string model )
	{
		CheckOpen();
		return vehicleAudio.Value.FindLayeredDefaultHorn( model );
	}

	internal (VehicleAudioCatalog.LoopingSound Loop, VehicleAudioCatalog.WeaponSample[] Channels, VehicleAudioCatalog.SoundMix Mix, StreamingGainCurve[][] GainCurves)?
		FindRecordingLoop( uint sound )
	{
		CheckOpen();
		return vehicleAudio.Value.FindRecordingLoop( sound );
	}

	internal VehicleAudioCatalog.WeaponSample[] ResolveStreamingChannels( VehicleAudioCatalog.StreamingSound stream, out StreamingGainCurve[][] gainCurves )
	{
		CheckOpen();
		return vehicleAudio.Value.ResolveStreamingChannels( stream, out gainCurves );
	}

	internal (VehicleAudioCatalog.WeaponSample[] Samples, float Weight)[] FindWeightedWeaponSamples( uint sound )
		=> vehicleAudio.Value.FindWeightedWeaponSamples( sound );

	internal Stream OpenAudioBank( ArchiveIndex.FileEntry bank ) => content.OpenBinaryStream( bank );
	internal VehicleAudioCatalog.AutomationSource FindAutomationSource( uint sound ) => vehicleAudio.Value.FindAutomationSource( sound );

	internal VehicleAudioCatalog.SynthSource FindSynthSource( uint sound )
	{
		CheckOpen();
		return vehicleAudio.Value.FindSynthSource( sound );
	}

	internal SoundParameterRelation FindSoundParameterRelation( uint sound ) => vehicleAudio.Value.FindParameterRelation( sound );
	internal VehicleAudioCatalog.SoundEnvelope? FindSoundEnvelope( uint sound ) => vehicleAudio.Value.FindSoundEnvelope( sound );

	internal VehicleAudioCatalog.WeaponSoundNode[] ReadAudioSoundGraph( uint sound )
	{
		CheckOpen();
		return vehicleAudio.Value.ReadWeaponSoundGraph( sound );
	}

	internal VehicleAppearance ReadVehicleAppearance() => vehicleAppearance.Value;
	internal WeaponDefinitions.AnimationSet FindWeaponAnimationSet( string model, bool firstPerson = false, string weaponId = null )
		=> FindWeaponAnimationSet( model, weaponId, firstPerson ? firstPersonWeaponAnimationSets.Value : weaponAnimationSets.Value );

	internal WeaponDefinitions.AnimationSet FindAimedWeaponAnimationSet( string model, string weaponId, bool scoped )
		=> FindWeaponAnimationSet( model, weaponId, scoped ? scopedWeaponAnimationSets.Value : aimedWeaponAnimationSets.Value );

	internal WeaponDefinitions.AnimationSet FindOneHandedNpcWeaponAnimationSet( string model, string weaponId )
		=> FindWeaponAnimationSet( model, weaponId, gangOneHandedWeaponAnimationSets.Value );

	WeaponDefinitions.AnimationSet FindWeaponAnimationSet( string model, string weaponId, Dictionary<string, WeaponDefinitions.AnimationSet> sets )
	{
		if ( weaponId is not null && FindWeaponDefinition( "WEAPON_" + weaponId, model ) is { } exact )
			return sets.GetValueOrDefault( exact.Name );

		WeaponDefinitions.AnimationSet? match = null;
		foreach ( var definition in weaponDefinitions.Value.Weapons.Values )
		{
			if ( !string.Equals( definition.Model, model, StringComparison.OrdinalIgnoreCase ) ||
				!sets.TryGetValue( definition.Name, out var set ) ) continue;
			if ( match.HasValue && match.Value != set ) return default;
			match = set;
		}
		return match.GetValueOrDefault();
	}
	internal WeaponDefinitions.Definition? FindWeaponDefinition( string name, string model )
	{
		var definitions = weaponDefinitions.Value.Weapons;
		string retailName = name?.ToUpperInvariant() switch
		{
			"WEAPON_BASEBALL_BAT" => "WEAPON_BAT",
			"WEAPON_COMBAT_PISTOL" => "WEAPON_COMBATPISTOL",
			"WEAPON_ASSAULT_RIFLE" => "WEAPON_ASSAULTRIFLE",
			"WEAPON_CARBINE_RIFLE" => "WEAPON_CARBINERIFLE",
			"WEAPON_PUMP_SHOTGUN" => "WEAPON_PUMPSHOTGUN",
			"WEAPON_SNIPER_RIFLE" => "WEAPON_SNIPERRIFLE",
			"WEAPON_SNS_PISTOL" => "WEAPON_SNSPISTOL",
			"WEAPON_HEAVY_PISTOL" => "WEAPON_HEAVYPISTOL",
			"WEAPON_BULLPUP_RIFLE_MK2" => "WEAPON_BULLPUPRIFLE_MK2",
			"WEAPON_SPECIAL_CARBINE_MK2" => "WEAPON_SPECIALCARBINE_MK2",
			"WEAPON_HEAVY_REVOLVER" => "WEAPON_REVOLVER",
			"WEAPON_CARBINE_RIFLE_MK2" => "WEAPON_CARBINERIFLE_MK2",
			"WEAPON_ASSAULT_RIFLE_MK2" => "WEAPON_ASSAULTRIFLE_MK2",
			"WEAPON_HEAVY_SNIPER_MK2" => "WEAPON_HEAVYSNIPER_MK2",
			_ => name
		};
		if ( retailName is not null && definitions.TryGetValue( retailName, out var exact ) && string.Equals( exact.Model, model, StringComparison.OrdinalIgnoreCase ) )
			return exact;

		WeaponDefinitions.Definition? unique = null;
		foreach ( var definition in definitions.Values )
		{
			if ( !string.Equals( definition.Model, model, StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( unique.HasValue ) return null;
			unique = definition;
		}
		return unique;
	}
	internal IReadOnlyDictionary<string, WeaponDefinitions.AmmoDefinition> WeaponAmmo => weaponDefinitions.Value.Ammunition;
	internal IReadOnlyList<WeaponDefinitions.AmmoPickup> WeaponAmmoPickups => weaponDefinitions.Value.AmmoPickups;
	internal WeaponParticleCatalog.Effect? FindWeaponParticle( string name ) =>
		weaponParticles.Value.TryGetValue( WeaponClipSets.Id( name ), out var effect ) ? effect : null;

	internal WeaponParticleCatalog.Event[] ReadWeaponParticleEvents( string name ) =>
		FindWeaponParticle( name ) is { } effect ? WeaponParticleCatalog.ReadEvents( content, effect ) : [];

	internal Dictionary<string, WeaponParticleCatalog.Timeline> ReadWeaponParticleTimelines( IEnumerable<string> names )
		=> WeaponParticleCatalog.ReadTimelines( content, names.Select( FindWeaponParticle ).OfType<WeaponParticleCatalog.Effect>() );

	internal byte[] ReadWeaponParticleTexture( string effectName, string textureName ) =>
		FindWeaponParticle( effectName ) is { } effect ? WeaponParticleCatalog.ReadTexture( content, effect, textureName ) : null;

	internal VehiclePopulation ReadVehiclePopulation() => vehiclePopulation.Value;
	internal WorldZone[] ReadWorldZones() => worldZones.Value;
	internal VehicleGenerator[] ReadVehicleGenerators( uint file ) => world.ReadVehicleGenerators( FileAt( file ) );

	internal BinaryReader OpenCatalog( bool physicsOnly )
	{
		CheckOpen();
		return catalog.Read( physicsOnly );
	}

	internal PackedNavMesh ReadNavigation( int x, int y )
	{
		CheckOpen();
		string name = FormattableString.Invariant( $"navmesh[{x * 3}][{y * 3}]" );
		var file = index.Find( ArchiveIndex.HashName( name, true ), ".ynv" );
		if ( file is null || file.Value.Stem != name ) return null;
		using var resource = new RscResource( content, file.Value, pooled: false );
		var mesh = new PackedNavMesh( resource.DetachSystemBuffer(), resource.Version );
		if ( mesh.Id != x + y * 100 ) throw new InvalidDataException( $"Unexpected GTA navigation region ID for {name}." );
		return mesh;
	}

	internal PackedRoadRegion ReadRoadRegion( int id )
	{
		CheckOpen();
		string name = FormattableString.Invariant( $"nodes{id}" );
		var file = index.Find( ArchiveIndex.HashName( name, true ), ".ynd" );
		if ( file is null || file.Value.Stem != name ) return null;
		using var resource = new RscResource( content, file.Value, pooled: false );
		return new PackedRoadRegion( resource.DetachSystemBuffer(), resource.Version, id );
	}

	internal void ReadTrevor( Kind kind, TrevorGarment garment, int variant, Action<FragmentPose.BoneBinding[]> addSkeleton, Action<DrawableAsset, CitizenBoneMap, byte[], Func<string, byte[]>> addPart,
		Action<FragmentPose.BoneBinding[], string, AnimationDictionary.Segment, AnimationFrames.Animation> addAnimation, string weaponModel, string weaponId, string magazineComponent )
	{
		CheckOpen();
		const string actor = "player_two";
		var fragmentFile = index.Find( ArchiveIndex.HashName( actor ), ".yft" )
			?? throw new InvalidDataException( "Trevor's fragment is missing." );
		using var fragmentResource = new RscResource( content, fragmentFile );
		var rig = new FragmentPose( fragmentResource, new FragmentPhysics( fragmentResource ).Drawable, readFragmentTransforms: false );
		var map = new CitizenBoneMap( rig );
		var sourceBones = new FragmentPose.BoneBinding[rig.BoneCount];
		for ( int i = 0; i < sourceBones.Length; i++ )
			sourceBones[i] = rig.ReadBinding( i );
		addSkeleton( sourceBones );

		if ( kind == Kind.WeaponHands )
		{
			LoadPart( "hand_000_r", "hand_diff_000_a_whi" );
			var set = FindWeaponAnimationSet( weaponModel, firstPerson: true, weaponId: weaponId );
			var authored = FindWeaponAnimationSet( weaponModel, weaponId: weaponId );
			var explicitSet = WeaponPrefab.AnimationDictionaries( weaponModel );
			if ( FindWeaponDefinition( "WEAPON_" + weaponId, weaponModel ) is { FireType: "VOLUMETRIC_PARTICLE" } )
			{
				foreach ( string action in new[] { "aim_med_loop", "fire_intro_med", "fire_med", "fire_outro_med" } )
					if ( !ReadSetHandsClip( set.Fire, action ) )
						ReadHandsClip( set.Fire, action );
			}
			if ( weaponId is "briefcase" or "briefcase_02" or "briefcase_03" )
			{
				const string briefcaseHands = "weapons@first_person@aim_rng@generic@misc@briefcase@";
				foreach ( string action in new[] { "aim_low_loop", "aim_med_loop", "aim_high_loop", "settle_low", "settle_med", "settle_high" } )
					ReadHandsClip( briefcaseHands, action );
			}
			string sharedReload = weaponModel == "w_pi_combatpistol" ? "weapons@first_person@aim_rng@generic@pistol@pistol_str" : null;
			string reloadHands = weaponModel == "w_sl_battlerifle_m32" ? authored.Reload : set.Reload;
			ReadActionHandsClip( "reload_aim", reloadHands, explicitSet.Reload, authored.Reload, sharedReload );
			ReadActionHandsClip( "reload_aim_empty", set.Reload, explicitSet.Reload, authored.Reload, sharedReload );
			ReadActionHandsClip( "reload_aim_in", set.Reload, explicitSet.Reload, authored.Reload );
			ReadActionHandsClip( "reload_aim_loop", set.Reload, explicitSet.Reload, authored.Reload );
			ReadActionHandsClip( "reload_aim_out", set.Reload, explicitSet.Reload, authored.Reload );
			foreach ( var action in WeaponReloadActions( weaponModel, weaponId, magazineComponent ) )
			{
				if ( action is "reload_aim" or "reload_aim_empty" or "reload_aim_in" or "reload_aim_loop" or "reload_aim_out" ) continue;
				if ( FindWeaponReloadPair( weaponModel, weaponId, action, magazineComponent ) is { } pair )
					addAnimation( sourceBones, action, pair.Ped.Segment, pair.Ped.Frames );
			}

			const string firstPersonAim = "weapons@first_person@aim_rng@generic@";
			string sharedRecoil = set.Fire switch
			{
				{ } fire when fire.Contains( "@pistol@", StringComparison.Ordinal ) => firstPersonAim + "pistol@shared@core",
				{ } fire when fire.Contains( "@submachine_gun@", StringComparison.Ordinal ) => firstPersonAim + "submachine_gun@shared@core",
				{ } fire when fire.Contains( "@shotgun@", StringComparison.Ordinal ) => firstPersonAim + "shotgun@shared@core",
				_ => null
			};
			ReadRecoil( "fire_recoil" );
			ReadRecoil( "dryfire_recoil" );
			var aimed = FindAimedWeaponAnimationSet( weaponModel, weaponId, scoped: false );
			var scoped = FindAimedWeaponAnimationSet( weaponModel, weaponId, scoped: true );
			var idle = FindWeaponAnimationSet( weaponModel, weaponId, idleWeaponAnimationSets.Value );
			ReadScopeTransition( scoped.FromIdle, "scope_enter" );
			ReadScopeTransition( idle.FromScope, "scope_exit" );

			void ReadScopeTransition( string dictionary, string sequence )
			{
				if ( dictionary is not null &&
					FindWeaponAction( dictionary, "aim_trans_med", -1, out _, readAudio: false,
						out _, readTags: false, allowDirectDictionary: true ) is { } transition )
					addAnimation( sourceBones, sequence, transition.Segment, transition.Animation );
			}

			ReadProfileRecoil( aimed.Fire, "aim_" );
			ReadProfileRecoil( scoped.Fire, "scope_" );
			ReadProfileRecoil( set.Injured, "view_injured_" );
			ReadProfileRecoil( set.Cover, "view_cover_" );
			string rotaryFire = weaponModel switch
			{
				"w_mg_minigun" => "weapons@heavy@minigun",
				"w_mg_sminigun" => "anim@weapons@heavy@space_cannon",
				_ => null
			};
			if ( rotaryFire is not null )
			{
				if ( !ReadSetHandsClip( set.Fire, "fire_med" ) && !ReadSetHandsClip( authored.Fire, "fire_med" ) )
					ReadHandsClip( rotaryFire, "fire_med" );
				if ( aimed.Fire != set.Fire )
					ReadSetHandsClip( aimed.Fire, "fire_med", "aim_fire_med" );
				if ( scoped.Fire != set.Fire )
					ReadSetHandsClip( scoped.Fire, "fire_med", "scope_fire_med" );
			}
			if ( FindWeaponDraw( weaponModel, weaponId, out _, readAudio: false ) is { } draw )
				addAnimation( sourceBones, "unholster", draw.Segment, draw.Animation );
			if ( weaponModel.StartsWith( "w_me_", StringComparison.Ordinal ) )
			{
				foreach ( var step in ReadWeaponMeleeCombo( weaponModel, weaponId ) )
					if ( FindWeaponMeleeAction( weaponModel, weaponId, step.Action ) is { } punch )
						addAnimation( sourceBones, step.Sequence, punch.Segment, punch.Animation );

				var stationary = FindWeaponMeleeAction( weaponModel, weaponId, "ACT_forward_short_no_target" );
				var targeted = FindWeaponMeleeAction( weaponModel, weaponId, "ACT_forward_short_armed" );
				var close = FindWeaponMeleeAction( weaponModel, weaponId, "ACT_forward_close_mid" );
				var medium = FindWeaponMeleeAction( weaponModel, weaponId, "ACT_forward_medium_armed" );
				var running = FindWeaponMeleeAction( weaponModel, weaponId, "ACT_forward_long_mid_running" );
				var (group, clip) = weaponModel switch
				{
					"w_me_knife_01" or "w_me_dagger" or "w_me_switchblade" or "w_me_bottle" => ("knife", "plyr_walking_attack_a"),
					"w_me_bat" or "w_me_gclub" or "w_me_poolcue" or "w_me_battleaxe" => ("large_wpn", "short_0_attack"),
					"w_me_knuckle" => ("unarmed", "heavy_punch_a"),
					_ => ("small_wpn", "plyr_walking_attack_a")
				};
				if ( FindAnimationSegment( $"melee@{group}@streamed_core_fps", clip, 0 ) is { } swing )
				{
					var animation = swing.Animation;
					const string firstPersonMelee = "weapons@first_person@aim_idle@generic@melee@";
					string gripDictionary = weaponModel switch
					{
						"w_me_bat" or "w_me_battleaxe" => firstPersonMelee + "large_wpn@bat@",
						"w_me_crowbar" or "w_me_candy_xm3" or "w_me_machette_lr" => firstPersonMelee + "small_wpn@crowbar@",
						"w_me_gclub" => firstPersonMelee + "large_wpn@gclub@",
						"w_me_hammer" or "w_me_hatchet" or "w_me_stonehatchet" or "w_me_wrench" => firstPersonMelee + "small_wpn@hammer@",
						"w_me_knife_01" or "w_me_dagger" or "w_me_bottle" => firstPersonMelee + "knife@shared@core",
						"w_me_knuckle" => firstPersonMelee + "unarmed@",
						"w_me_nightstick" or "w_me_flashlight" or "w_me_rod_m41" => firstPersonMelee + "small_wpn@nightstick@",
						"w_me_poolcue" => "anim@" + firstPersonMelee + "large_wpn@pool_cue@",
						"w_me_switchblade" => "anim@" + firstPersonMelee + "switchblade@shared@core",
						_ => null
					};
					if ( gripDictionary is not null && FindAnimationSegment( gripDictionary, "aim_med_loop", 0 ) is { } grip )
					{
						animation = CharacterAnimation.FillMissingFingerRotations( sourceBones, animation, grip.Segment.StartTime, grip.Animation );
						if ( stationary is { } action )
							stationary = (action.Segment, CharacterAnimation.FillMissingFingerRotations( sourceBones, action.Animation, grip.Segment.StartTime, grip.Animation ));
						if ( targeted is { } targetAction )
							targeted = (targetAction.Segment, CharacterAnimation.FillMissingFingerRotations( sourceBones, targetAction.Animation, grip.Segment.StartTime, grip.Animation ));
						if ( close is { } closeAction )
							close = (closeAction.Segment, CharacterAnimation.FillMissingFingerRotations( sourceBones, closeAction.Animation, grip.Segment.StartTime, grip.Animation ));
						if ( medium is { } mediumAction )
							medium = (mediumAction.Segment, CharacterAnimation.FillMissingFingerRotations( sourceBones, mediumAction.Animation, grip.Segment.StartTime, grip.Animation ));
						if ( running is { } runningAction )
							running = (runningAction.Segment, CharacterAnimation.FillMissingFingerRotations( sourceBones, runningAction.Animation, grip.Segment.StartTime, grip.Animation ));
					}
					addAnimation( sourceBones, "melee_swing", swing.Segment, animation );
					stationary ??= (swing.Segment, animation);
				}
				if ( stationary is { } stand )
					addAnimation( sourceBones, "melee_swing_stationary", stand.Segment, stand.Animation );
				if ( targeted is { } strike )
					addAnimation( sourceBones, "melee_swing_targeted", strike.Segment, strike.Animation );
				if ( close is { } closeStrike )
					addAnimation( sourceBones, "melee_swing_close", closeStrike.Segment, closeStrike.Animation );
				if ( medium is { } mediumStrike )
					addAnimation( sourceBones, "melee_swing_medium", mediumStrike.Segment, mediumStrike.Animation );
				if ( running is { } runningStrike )
					addAnimation( sourceBones, "melee_swing_running", runningStrike.Segment, runningStrike.Animation );
			}
			if ( WeaponPrefab.IsThrowableModel( weaponModel ) )
			{
				ReadThrowHandsClip( set.Reload, "throw_m_fb_forward", "grenade_str" );
				ReadThrowHandsClip( set.Reload, "throw_h_fb_forward", "grenade_str" );
				ReadThrowHandsClip( set.Fire, "throw_l_fb_stand", "shared@core" );
			}
			return;

			void ReadRecoil( string name )
			{
				if ( ReadSetHandsClip( set.Fire, name ) || ReadSetHandsClip( authored.Fire, name ) ) return;
				if ( ReadHandsClip( explicitSet.Fire, name ) ) return;
				ReadHandsClip( sharedRecoil, name );
			}

			void ReadProfileRecoil( string profile, string prefix )
			{
				if ( profile == set.Fire ) return;
				ReadSetHandsClip( profile, "fire_recoil", prefix + "fire_recoil" );
				ReadSetHandsClip( profile, "dryfire_recoil", prefix + "dryfire_recoil" );
			}

			void ReadActionHandsClip( string name, string firstPerson, string explicitDictionary, string defaultDictionary, string sharedDictionary = null )
			{
				if ( FindWeaponReloadPair( weaponModel, weaponId, name, magazineComponent ) is { } pair )
				{
					addAnimation( sourceBones, name, pair.Ped.Segment, pair.Ped.Frames );
					return;
				}
				if ( ReadSetHandsClip( firstPerson, name ) ) return;
				if ( defaultDictionary != firstPerson && ReadSetHandsClip( defaultDictionary, name ) ) return;
				if ( ReadHandsClip( explicitDictionary, name ) ) return;
				ReadHandsClip( sharedDictionary, name );
			}

			void ReadThrowHandsClip( string dictionary, string name, string sharedDictionary )
			{
				string fallback = "weapons@first_person@aim_rng@generic@projectile@" + sharedDictionary;
				if ( !ReadSetHandsClip( dictionary, name ) ) ReadHandsClip( fallback, name );
			}

			bool ReadSetHandsClip( string setId, string name, string outputName = null )
			{
				if ( string.IsNullOrEmpty( setId ) || FindWeaponAction( setId, name ) is not { } clip ) return false;
				addAnimation( sourceBones, outputName ?? name, clip.Segment, clip.Animation );
				return true;
			}

			bool ReadHandsClip( string dictionary, string name )
			{
				if ( string.IsNullOrEmpty( dictionary ) ) return false;
				(AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? result;
				try
				{
					result = FindAnimationSegment( dictionary, name, -1 );
				}
				catch ( InvalidDataException error )
				{
					WorldSession.StreamingLog.Warning( $"Could not combine GTA hand animation {dictionary}/{name}: {error.Message}" );
					result = FindAnimationSegment( dictionary, name, 0 );
				}
				if ( result is not { } clip ) return false;
				addAnimation( sourceBones, name, clip.Segment, clip.Animation );
				return true;
			}
		}

		if ( kind != Kind.CharacterGarment )
		{
			LoadPart( "head_000_r", "head_diff_000_a_whi" );
			LoadPart( "hand_000_r", "hand_diff_000_a_whi" );
		}
		if ( kind != Kind.CharacterBody )
		{
			foreach ( var (piece, part, prefix) in new[]
			{
				(TrevorGarment.Shirt, "uppr_000_u", "uppr"),
				(TrevorGarment.Pants, "lowr_000_u", "lowr"),
				(TrevorGarment.Shoes, "feet_000_u", "feet")
			} )
				if ( kind == Kind.Character || garment == piece )
					LoadPart( part, $"{prefix}_diff_000_{(char)('a' + variant)}_uni" );
		}
		if ( kind != Kind.CharacterGarment )
		{
			ReadBodyAnimation( "move_characters@trevor@cough_run", "cough_run", sourceBones, addAnimation );
			ReadBodyAnimation( "switch@trevor@funeral_home", "trvs_ig_11_loop", sourceBones, addAnimation );
		}

		void LoadPart( string part, string diffuse )
		{
			var partFile = FindCharacterFile( actor, part, ".ydd" );
			var textureFile = FindCharacterFile( actor, diffuse, ".ytd" );
			uint textureHash = ArchiveIndex.HashName( diffuse );
			var pixels = textures.ReadTextures( textureFile, [textureHash], out _ )[textureHash].ToArray();
			ReadCharacterPart( partFile, map, pixels, ResolveTexture, addPart );

			byte[] ResolveTexture( string name )
			{
				var file = FindOptionalCharacterFile( actor, name, ".ytd" );
				if ( file is null ) return null;
				uint hash = ArchiveIndex.HashName( name );
				return textures.ReadTextures( file.Value, [hash], out _ )[hash].ToArray();
			}
		}
	}

	ArchiveIndex.FileEntry FindCharacterFile( string actor, string name, string extension )
		=> FindOptionalCharacterFile( actor, name, extension )
			?? throw new InvalidDataException( $"GTA character file {actor}/{name}{extension} is missing." );

	ArchiveIndex.FileEntry? FindOptionalCharacterFile( string actor, string name, string extension )
	{
		ArchiveIndex.FileEntry? selected = null;
		foreach ( ref readonly var file in index.Files )
		{
			if ( file.Extension != extension || !file.Stem.Equals( name, StringComparison.OrdinalIgnoreCase ) || !index.Ranks[file.Rank].Active ||
				!file.Directory.Equals( actor, StringComparison.OrdinalIgnoreCase ) &&
				!file.Directory.EndsWith( "/" + actor, StringComparison.OrdinalIgnoreCase ) ) continue;
			selected = file;
		}
		return selected;
	}

	void ReadBodyAnimation( string dictionary, string name, FragmentPose.BoneBinding[] bones,
		Action<FragmentPose.BoneBinding[], string, AnimationDictionary.Segment, AnimationFrames.Animation> addAnimation )
	{
		var (segment, animation) = FindAnimationSegment( dictionary, name, 0 )
			?? throw new InvalidDataException( $"Missing GTA character animation {dictionary}/{name}." );
		addAnimation( bones, name, segment, animation );
	}

	internal (AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? FindAnimationSegment(
		string dictionary, string name, int segmentIndex )
	{
		if ( index.Find( ArchiveIndex.HashName( dictionary ), ".ycd" ) is not { } file ) return null;
		using var resource = new RscResource( content, file );
		foreach ( var clip in AnimationDictionary.ReadClips( resource ) )
		{
			if ( clip.Name != $"pack:/{name}.clip" ) continue;
			if ( segmentIndex < 0 ) return WeaponClipTracks.Read( resource, clip );
			var segments = AnimationDictionary.ReadSegments( resource, clip );
			if ( (uint)segmentIndex >= (uint)segments.Length )
				throw new InvalidDataException( $"Missing segment {segmentIndex} in GTA animation {dictionary}/{name}." );
			var segment = segments[segmentIndex];
			return (segment, AnimationFrames.Read( resource, segment.Animation ));
		}
		return null;
	}

	internal (AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? FindWeaponAction(
		string set, string action, int segmentIndex = -1 )
		=> FindWeaponAction( set, action, segmentIndex, out _, readAudio: false );

	internal (AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? FindWeaponAction(
		string set, string action, int segmentIndex, out AnimationDictionary.AudioCue[] audio, bool readAudio = true )
		=> FindWeaponAction( set, action, segmentIndex, out audio, readAudio, out _, readTags: false );

	(AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? FindWeaponAction(
		string set, string action, int segmentIndex, out AnimationDictionary.AudioCue[] audio, bool readAudio,
		out AnimationDictionary.Tag[] tags, bool readTags, bool allowDirectDictionary = false )
	{
		audio = [];
		tags = [];
		uint clipId = WeaponClipSets.Id( action );
		uint setId = WeaponClipSets.Id( set );
		var dictionaries = weaponClipSets.Value.Dictionaries( setId, clipId );
		if ( allowDirectDictionary ) dictionaries = dictionaries.Append( setId ).Distinct();
		foreach ( uint dictionary in dictionaries )
		{
			if ( index.Find( dictionary, ".ycd" ) is not { } file ) continue;
			try
			{
				using var resource = new RscResource( content, file );
				foreach ( var clip in AnimationDictionary.ReadClips( resource ) )
				{
					if ( clip.Hash != clipId ) continue;
					var resolved = WeaponClipTracks.Read( resource, clip, segmentIndex );
					if ( readAudio ) audio = AnimationDictionary.ReadAudioCues( resource, clip );
					if ( readTags ) tags = AnimationDictionary.ReadTags( resource, clip );
					return resolved;
				}
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( $"Could not resolve GTA weapon action {set}/{action}: {error.Message}" );
			}
		}
		return null;
	}

	internal IEnumerable<string> WeaponReloadActions( string model, string weaponId, string magazineComponent )
	{
		var definition = FindWeaponDefinition( weaponId is null ? null : "WEAPON_" + weaponId, model );
		if ( magazineComponent is null ) return definition?.ReloadClips?.Keys ?? [];
		return definition?.Magazines?.TryGetValue( magazineComponent, out var magazine ) == true
			? magazine.ReloadClips?.Keys ?? [] : [];
	}

	internal (AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? FindWeaponDraw(
		string model, string weaponId, out AnimationDictionary.AudioCue[] audio, bool readAudio )
	{
		string set = model == "w_me_switchblade" ? WeaponPrefab.SwitchbladeViewDraw
			: FindWeaponAnimationSet( model, weaponId, idleWeaponAnimationSets.Value ).Draw
				?? FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId ).Draw;
		audio = [];
		if ( set is null ) return null;
		return FindWeaponAction( set, "aim_trans_med", -1, out audio, readAudio, out _, readTags: false, allowDirectDictionary: true );
	}

	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponDrawAudio( string model, string weaponId )
	{
		if ( FindWeaponDraw( model, weaponId, out var cues, readAudio: true ) is null ) yield break;
		if ( model == "w_me_switchblade" &&
			FindWeaponAction( WeaponPrefab.SwitchbladeViewDraw, "w_unholster", -1, out var weaponCues, true,
				out _, readTags: false, allowDirectDictionary: true ) is not null )
			cues = cues.Concat( weaponCues ).Distinct().ToArray();
		foreach ( var cue in cues )
			foreach ( var layer in vehicleAudio.Value.FindWeaponAudioLayers( cue.Sound ) )
				yield return ("unholster", cue.Phase, layer);
	}

	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponPumpAudio( string model, string weaponId, bool firstPerson )
	{
		if ( FindWeaponDefinition( "WEAPON_" + weaponId, model ) is not { AudioId: > 0 } definition ) yield break;
		if ( definition.FireType is not ("INSTANT_HIT" or "DELAYED_HIT" or "PROJECTILE") ) yield break;
		const uint pumpCue = 0xEC423F2Du;
		var soundSet = vehicleAudio.Value.FindPlayerReloadSoundSet( definition.AudioId );
		if ( soundSet?.TryGetValue( pumpCue, out uint sound ) != true ) yield break;

		var world = FindWeaponAnimationSet( model, weaponId: weaponId );
		var standard = world.Fire;
		var view = FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId ).Fire;
		if ( firstPerson )
		{
			foreach ( var cue in Read( view, "w_fire", standard ) ) yield return cue;
			var viewSet = FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId );
			foreach ( var (prefix, set) in new[] { ("view_cover_", viewSet.Cover), ("view_injured_", viewSet.Injured) } )
			{
				if ( set == view ) continue;
				foreach ( var cue in Read( set, prefix + "w_fire" ) ) yield return cue;
			}
			foreach ( var (prefix, scoped) in new[] { ("aim_", false), ("scope_", true) } )
			{
				string set = FindAimedWeaponAnimationSet( model, weaponId, scoped ).Fire;
				if ( set == view ) continue;
				foreach ( var cue in Read( set, prefix + "w_fire" ) ) yield return cue;
			}
		}
		else
		{
			if ( standard != view )
				foreach ( var cue in Read( standard, "world_w_fire" ) ) yield return cue;
			foreach ( var (prefix, set) in new[] { ("cover_", world.Cover), ("injured_", world.Injured),
				("gang1h_", FindOneHandedNpcWeaponAnimationSet( model, weaponId ).Fire) } )
			{
				if ( set == standard ) continue;
				foreach ( var cue in Read( set, prefix + "w_fire" ) ) yield return cue;
			}
		}

		IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> Read( string set, string sequence, string fallback = null )
		{
			AnimationDictionary.AudioCue[] cues = [];
			if ( (string.IsNullOrEmpty( set ) || FindWeaponAction( set, "w_fire", -1, out cues ) is null) &&
				(string.IsNullOrEmpty( fallback ) || FindWeaponAction( fallback, "w_fire", -1, out cues ) is null) )
				yield break;

			foreach ( var cue in cues )
			{
				if ( cue.Sound != pumpCue ) continue;
				foreach ( var layer in vehicleAudio.Value.FindWeaponAudioLayers( sound ) )
					yield return (sequence, cue.Phase, layer);
			}
		}
	}

	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponReloadAudio(
		string model, string weaponId, string magazineComponent, bool firstPerson = true )
	{
		uint audioId = FindWeaponDefinition( "WEAPON_" + weaponId, model )?.AudioId ?? 0;
		IReadOnlyDictionary<uint, uint> reloadSet = null;
		foreach ( string action in WeaponReloadActions( model, weaponId, magazineComponent ) )
		{
			if ( FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson, out var cues ) is null || cues.Length == 0 )
				continue;
			reloadSet ??= vehicleAudio.Value.FindPlayerReloadSoundSet( audioId );
			string sequence = (firstPerson ? "w_" : "world_w_") + action;
			var layers = cues.Select( Resolve ).ToArray();
			if ( layers.Any( cue => cue.Layers is null ) ) continue;
			foreach ( var cue in layers )
			{
				foreach ( var layer in cue.Layers )
					yield return (sequence, cue.Phase, layer);
			}
		}

		(float Phase, VehicleAudioCatalog.WeaponAudioLayer[] Layers) Resolve( AnimationDictionary.AudioCue cue )
		{
			uint sound = cue.Sound;
			if ( reloadSet?.TryGetValue( sound, out uint mapped ) == true )
			{
				const uint silentSound = 0xE38FCF16;
				if ( mapped == silentSound ) return (cue.Phase, []);
				sound = mapped;
			}
			var layers = vehicleAudio.Value.FindWeaponAudioLayers( sound );
			return (cue.Phase, layers.Length == 0 ? null : layers);
		}
	}

	internal float? FindSharedMagazineReloadDuration( string model, string weaponId, string magazineComponent, float animationRate, bool cover )
	{
		float? duration = null;
		foreach ( string action in WeaponReloadActions( model, weaponId, magazineComponent ) )
		{
			if ( action.StartsWith( "reload_cover_", StringComparison.Ordinal ) != cover ) continue;
			if ( action.EndsWith( "_in", StringComparison.Ordinal ) ||
				action.EndsWith( "_loop", StringComparison.Ordinal ) || action.EndsWith( "_out", StringComparison.Ordinal ) )
				return null;
			var firstPerson = FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson: true );
			var thirdPerson = FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson: false );
			if ( firstPerson is null && thirdPerson is null && cover )
				continue;
			if ( !CheckReloadPairDuration( firstPerson, ref duration ) || !CheckReloadPairDuration( thirdPerson, ref duration ) )
				return null;
		}
		return duration / animationRate;
	}

	internal (float Intro, float Loop, float Exit, float EmptyExit)? FindIncrementalReloadDurations(
		string model, string weaponId, string magazineComponent, float animationRate )
	{
		float? intro = null, loop = null, exit = null, emptyExit = null;
		foreach ( string action in WeaponReloadActions( model, weaponId, magazineComponent ) )
		{
			bool isIntro = action.EndsWith( "_in", StringComparison.Ordinal );
			bool isLoop = action.EndsWith( "_loop", StringComparison.Ordinal );
			bool isExit = action.EndsWith( "_out", StringComparison.Ordinal );
			if ( !isIntro && !isLoop && !isExit ) continue;
			ref float? duration = ref exit;
			if ( isIntro ) duration = ref intro;
			else if ( isLoop ) duration = ref loop;
			else if ( action.EndsWith( "_empty_out", StringComparison.Ordinal ) ) duration = ref emptyExit;
			if ( !CheckReloadPairDuration( FindWeaponReloadPair( model, weaponId, action, magazineComponent ), ref duration ) ||
				!CheckReloadPairDuration( FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson: false ), ref duration ) )
				return null;
		}
		if ( intro is not { } enter || loop is not { } insert || exit is not { } leave || emptyExit is not { } leaveEmpty )
			return null;
		return (enter / animationRate, insert / animationRate, leave / animationRate, leaveEmpty / animationRate);
	}

	static bool CheckReloadPairDuration( ((AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Ped,
		(AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Weapon)? pair, ref float? duration )
	{
		if ( pair is not { } value ) return false;
		float ped = PlaybackLength( value.Ped.Segment );
		float weapon = PlaybackLength( value.Weapon.Segment );
		duration ??= ped;
		const float tolerance = 0.001f;
		return MathF.Abs( duration.Value - ped ) <= tolerance && MathF.Abs( duration.Value - weapon ) <= tolerance;

		static float PlaybackLength( AnimationDictionary.Segment segment ) => (segment.EndTime - segment.StartTime) / segment.Rate;
	}

	internal ((AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Ped,
		(AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Weapon)? FindWeaponReloadPair(
		string model, string weaponId, string action, string magazineComponent = null, bool firstPerson = true )
		=> FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson, out _, readAudio: false );

	internal ((AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Ped,
		(AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Weapon)? FindWeaponReloadPair(
		string model, string weaponId, string action, string magazineComponent, bool firstPerson,
		out AnimationDictionary.AudioCue[] audio, bool readAudio = true )
		=> FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson, out audio, readAudio,
			out _, readTags: false );

	internal IEnumerable<(string Sequence, float Release, float Create)> ReadWeaponMagazineVisibility( string model, string weaponId,
		string magazineComponent, bool firstPerson )
	{
		const uint moveEvent = 0x7EA9DFC4;
		const uint releaseClip = 0x2EDADD93;
		const uint createClip = 0x2DDC39F4;
		var view = FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId );
		var world = FindWeaponAnimationSet( model, weaponId: weaponId );
		foreach ( string action in WeaponReloadActions( model, weaponId, magazineComponent ) )
		{
			bool separateCover = action.StartsWith( "reload_cover_", StringComparison.Ordinal ) && world.Cover != view.Cover;
			if ( !firstPerson && view.Reload == world.Reload && !separateCover )
				continue;
			if ( FindWeaponReloadPair( model, weaponId, action, magazineComponent, firstPerson,
				out _, readAudio: false, out var tags, readTags: true ) is null )
				continue;
			var releases = ReadPhases( tags, releaseClip );
			var creates = ReadPhases( tags, createClip );
			if ( releases is [var release] && creates is [var create] && release < create )
				yield return ((firstPerson ? "w_" : "world_w_") + action, release, create);
		}

		static float[] ReadPhases( AnimationDictionary.Tag[] tags, uint value ) => tags
			.Where( tag => tag.Name == moveEvent && tag.StartPhase == tag.EndPhase && tag.StartPhase is >= 0f and <= 1f &&
				tag.Attributes.Any( attribute => attribute.Name == moveEvent && attribute.Value == value ) )
			.Select( tag => tag.StartPhase ).Distinct().ToArray();
	}

	((AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Ped,
		(AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Weapon)? FindWeaponReloadPair(
		string model, string weaponId, string action, string magazineComponent, bool firstPerson,
		out AnimationDictionary.AudioCue[] audio, bool readAudio, out AnimationDictionary.Tag[] tags, bool readTags )
	{
		audio = [];
		tags = [];
		if ( FindWeaponDefinition( weaponId is null ? null : "WEAPON_" + weaponId, model ) is not { } definition )
			return null;

		var pairs = definition.ReloadClips;
		if ( magazineComponent is not null )
		{
			if ( definition.Magazines?.TryGetValue( magazineComponent, out var magazine ) != true ) return null;
			pairs = magazine.ReloadClips;
		}
		if ( pairs is null || !pairs.TryGetValue( action, out var pair ) ) return null;

		var standard = FindWeaponAnimationSet( model, weaponId: weaponId );
		var first = firstPerson ? FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId ) : default;
		if ( action.StartsWith( "reload_cover_", StringComparison.Ordinal ) )
		{
			var cover = Resolve( first.Cover, out audio, out tags ) ?? (standard.Cover != first.Cover ? Resolve( standard.Cover, out audio, out tags ) : null);
			if ( cover.HasValue ) return cover;
		}
		return Resolve( first.Reload, out audio, out tags ) ?? (first.Reload != standard.Reload ? Resolve( standard.Reload, out audio, out tags ) : null);

		((AnimationDictionary.Segment, AnimationFrames.Animation), (AnimationDictionary.Segment, AnimationFrames.Animation))? Resolve(
			string set, out AnimationDictionary.AudioCue[] cues, out AnimationDictionary.Tag[] clipTags )
		{
			cues = [];
			clipTags = [];
			if ( string.IsNullOrEmpty( set ) || FindWeaponAction( set, pair.Ped, -1, out var pedAudio, readAudio, out var pedTags, readTags ) is not { } ped ||
				FindWeaponAction( set, pair.Weapon, -1, out var weaponAudio, readAudio ) is not { } weapon ) return null;
			if ( readAudio )
				cues = pedAudio.Concat( weaponAudio ).Distinct().OrderBy( cue => cue.Phase ).ToArray();
			clipTags = pedTags;
			return (ped, weapon);
		}
	}

	internal (AnimationDictionary.Segment Segment, AnimationFrames.Animation Animation)? FindWeaponMeleeAction(
		string model, string weaponId, string action )
	{
		if ( FindMeleeActionResult( model, weaponId, action ) is not { } result ) return null;

		return FindWeaponAction( result.FirstPersonSet, result.Clip ) ?? FindWeaponAction( result.Set, result.Clip );
	}

	internal WeaponMeleeActions.HitDamage? FindWeaponMeleeDamage( string model, string weaponId, string action ) =>
		FindMeleeActionResult( model, weaponId, action ) is { } result ? weaponMeleeActions.Value.FindHitDamage( result ) : null;

	internal VehicleAudioCatalog.WeaponAudioSettings? FindWeaponMeleeAudioSettings( string model, string weaponId, string action ) =>
		FindMeleeActionResult( model, weaponId, action ) is { Sound: > 0 } result ? vehicleAudio.Value.FindMeleeAudioSettings( result.Sound ) : null;

	internal IEnumerable<string> FindWeaponMeleeBranches( string model, string weaponId, string action, string participant )
	{
		if ( FindMeleeActionResult( model, weaponId, action ) is not { } result ) yield break;
		foreach ( string branch in weaponMeleeActions.Value.FindBranches( result, participant ) )
		{
			if ( FindMeleeActionResult( model, weaponId, branch ).HasValue ) yield return branch;
		}
	}

	WeaponMeleeActions.Result? FindMeleeActionResult( string model, string weaponId, string action )
	{
		return FindWeaponDefinition( weaponId is null ? null : "WEAPON_" + weaponId, model )?.MeleeTypes is { } types
			? weaponMeleeActions.Value.Find( action, types ) : null;
	}

	internal WeaponMeleeActions.TargetRange? FindMeleeTargetRange( string action ) =>
		weaponMeleeActions.Value.FindTargetRange( action );

	internal WeaponMeleeActions.EntrySelection? FindMeleeEntrySelection( string action, bool npc = false ) =>
		weaponMeleeActions.Value.FindEntrySelection( action, npc: npc );

	internal WeaponMeleeActions.EntryTargetConditions FindMeleeEntryTargetConditions( string action ) =>
		weaponMeleeActions.Value.FindEntryTargetConditions( action );

	internal WeaponMeleeActions.ActionInput? FindMeleeActionInput( string action ) =>
		weaponMeleeActions.Value.FindActionInput( action );

	internal readonly record struct MeleeComboStep( string Action, string Sequence, int Stage, float Window,
		WeaponMeleeActions.TargetRange Range, WeaponMeleeActions.EntrySelection Selection,
		WeaponMeleeActions.ComboConditions Conditions, string[] Next );

	internal IEnumerable<MeleeComboStep> ReadWeaponMeleeCombo( string model, string weaponId )
	{
		if ( weaponId != "knuckle" ) yield break;
		var actions = weaponMeleeActions.Value;
		var pending = new Queue<(string Action, int Stage)>();
		pending.Enqueue( ("ACT_heavy_1a", 1) );
		pending.Enqueue( ("ACT_heavy_1b", 1) );
		var visited = new HashSet<string>( StringComparer.Ordinal );
		while ( pending.TryDequeue( out var step ) )
		{
			if ( !visited.Add( step.Action ) || actions.FindEntrySelection( step.Action, step.Stage == 1 ) is not { } selection ||
				actions.FindTargetRange( step.Action ) is not { } range || actions.FindActionInput( step.Action ) is not { } input )
				continue;
			string state = step.Stage == 1 ? "IS_PRESSED" : $"IS_COMBO_{step.Stage}";
			float window = input.Impulses.FirstOrDefault( impulse => impulse.Input == "I_ATTACK_LIGHT" && impulse.State == state ).Duration;
			if ( window <= 0f ) continue;
			var next = step.Stage >= 3 ? [] : FindWeaponMeleeBranches( model, weaponId, step.Action, "PAFT_PLAYER_MP" )
				.Where( action => actions.FindActionInput( action )?.Impulses.Any(
					impulse => impulse.Input == "I_ATTACK_LIGHT" && impulse.State == $"IS_COMBO_{step.Stage + 1}" ) == true &&
					FindWeaponMeleeAction( model, weaponId, action ).HasValue ).ToArray();
			foreach ( string action in next ) pending.Enqueue( (action, step.Stage + 1) );
			if ( FindWeaponMeleeAction( model, weaponId, step.Action ).HasValue )
				yield return new( step.Action, $"melee_swing_{step.Action.ToLowerInvariant()}", step.Stage, window, range, selection,
					actions.FindComboConditions( step.Action ), next );
		}
	}

	internal void ReadWeaponAnimationClips( string dictionary, IReadOnlySet<string> names,
		IReadOnlySet<string> accepted, Action<string, AnimationDictionary.Segment, AnimationFrames.Animation> add,
		IReadOnlyDictionary<string, string> aliases = null, bool authoredSet = false )
	{
		var decoded = new Dictionary<uint, Dictionary<uint, (AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames)>>();
		var actions = (aliases is not null ? aliases.Keys : names).Select( WeaponClipSets.Id ).ToHashSet();
		if ( aliases is not null )
		{
			foreach ( var (source, target) in aliases )
				if ( names.Contains( target ) && !accepted.Contains( target ) ) Read( source, target );
			return;
		}

		foreach ( var name in names )
			if ( !accepted.Contains( name ) ) Read( name, name );

		void Read( string action, string name )
		{
			uint clipId = WeaponClipSets.Id( action );
			uint setId = WeaponClipSets.Id( dictionary );
			IEnumerable<uint> dictionaries = authoredSet ? weaponClipSets.Value.Dictionaries( setId, clipId ) : [setId];
			foreach ( uint id in dictionaries )
			{
				try
				{
					if ( !decoded.TryGetValue( id, out var clips ) )
						decoded[id] = clips = Decode( id );
					if ( !clips.TryGetValue( clipId, out var clip ) ) continue;
					add( name, clip.Segment, clip.Frames );
					if ( accepted.Contains( name ) ) break;
				}
				catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
				{
					WorldSession.StreamingLog.Warning( $"Could not read GTA weapon clip {dictionary}/{name}: {error.Message}" );
				}
			}
		}

		Dictionary<uint, (AnimationDictionary.Segment, AnimationFrames.Animation)> Decode( uint id )
		{
			var clips = new Dictionary<uint, (AnimationDictionary.Segment, AnimationFrames.Animation)>();
			if ( index.Find( id, ".ycd" ) is not { } file ) return clips;
			using var resource = new RscResource( content, file );
			foreach ( var clip in AnimationDictionary.ReadClips( resource ) )
			{
				if ( !actions.Contains( clip.Hash ) ) continue;
				try
				{
					clips.TryAdd( clip.Hash, WeaponClipTracks.Read( resource, clip ) );
				}
				catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
				{
					WorldSession.StreamingLog.Warning( $"Could not decode GTA weapon clip {file.Stem}/{clip.Hash:X8}: {error.Message}" );
				}
			}
			return clips;
		}
	}

	void ReadCharacterPart( ArchiveIndex.FileEntry file, CitizenBoneMap map, byte[] diffuse, Func<string, byte[]> resolveTexture, Action<DrawableAsset, CitizenBoneMap, byte[], Func<string, byte[]>> addPart )
	{
		using var resource = new RscResource( content, file );
		var header = resource.At( RscResource.SystemBase, 0x3A );
		if ( MetaResource.Short( header, 0x28 ) != 1 )
			throw new InvalidDataException( $"GTA character drawable {file.Stem} has an unexpected member count." );
		uint member = MetaResource.Word( resource.At( MetaResource.Pointer( header, 0x20 ), sizeof(uint) ), 0 );
		using var drawable = new DrawableAsset( index, content, file, member, Kind.DictionaryModel, resource, resource.Dispose, preserveLodSlots: true );
		addPart( drawable, map, diffuse, resolveTexture );
	}

	internal string CollisionDigest( uint file )
	{
		CheckOpen();
		using var data = content.OpenResourceStream( FileAt( file ), out var header );
		return $"{header.Version:x}-{header.System:x}-{header.Graphics:x}-{Convert.ToHexStringLower( System.Security.Cryptography.SHA256.HashData( data ) )}";
	}

	internal void ReadCollisionTriangles( uint file, Action<System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3> triangle, Action endLeaf )
	{
		CheckOpen();
		collision.ReadTriangles( FileAt( file ), triangle, endLeaf );
	}

	internal void ReadCollisionTriangles( uint file,
		Action<System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, byte> triangle, Action endLeaf )
	{
		CheckOpen();
		collision.ReadTriangles( FileAt( file ), triangle, endLeaf, includeMaterial: true );
	}

	internal IReadOnlyList<string> CollisionMaterialNames => collision.MaterialNames;

	internal BinaryReader Read( int kind, uint file, uint member )
	{
		CheckOpen();
		return kind switch
		{
			-3 => world.ReadWorldCatalog( storyMode: file != 0 ),
			-4 => world.ReadPlacements( FileAt( file ) ),
			-5 => world.ReadExtensions( FileAt( file ) ),
			-6 => collision.ReadObject( FileAt( file ), member ),
			(int)Kind.Scene => world.ReadScene( FileAt( file ) ),
			(int)Kind.Prefab => world.ReadPrefab( member ),
			(int)Kind.Texture => ReadTexture( file, member ),
			(int)Kind.Collision => collision.Read( FileAt( file ) ),
			(int)Kind.VehicleRoadCollision => collision.ReadVehicleRoadCollision( FileAt( file ) ),
			(int)Kind.VehicleDoorCollision => ReadVehicleDoorCollision( FileAt( file ), member ),
			_ => throw new InvalidDataException( "Use the drawable reader for a model." ),
		};
	}

	BinaryReader ReadVehicleDoorCollision( in ArchiveIndex.FileEntry file, uint member ) =>
		collision.ReadVehicleDoorCollision( file, member, VehicleArchetypes.FindFragment( "fragments/" + file.Stem ) );

	BinaryReader ReadTexture( uint file, uint member )
	{
		Span<uint> ids = stackalloc uint[1] { member };
		var data = ReadTextures( file, ids, out _ )[member];
		return new BinaryReader( new MemoryStream( data.Array, data.Offset, data.Count, writable: false, publiclyVisible: true ) );
	}

	internal Dictionary<uint, ArraySegment<byte>> ReadTextures( uint file, ReadOnlySpan<uint> members, out long inflated )
	{
		CheckOpen();
		return textures.ReadTextures( FileAt( file ), members, out inflated );
	}

	internal bool HasVehicleHighDetail( string model ) => index.Find( ArchiveIndex.HashName( model + "_hi" ), ".yft" ) is not null;

	internal MountedDrawable ReadDrawable( Entry entry, bool highDetail = false, bool visualOnly = false )
	{
		CheckOpen();
		var file = entry.Kind == Kind.ParticleModel
			? index.Find( entry.File, ".ypt" ) ?? throw new InvalidDataException( "Particle model bank is missing." )
			: FileAt( entry.File );
		var vehicle = entry.Kind is Kind.VehicleBody or Kind.VehicleWheel or Kind.Fragment ? VehicleArchetypes.FindFragment( "fragments/" + file.Stem ) : null;
		var drawable = new MountedDrawable( index, content, collision, file, entry, vehicle: vehicle, visualOnly: visualOnly,
			vehicleTextureOwner: entry.Kind == Kind.Fragment ? FindCustomizationOwner( file ) : null );
		try
		{
			if ( vehicle is not null )
			{
				var values = vehicle.Data.Element( "lodDistances" )?.Value.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
				if ( values is { Length: >= 4 } )
				{
					drawable.VehicleDistances = Array.ConvertAll( values, System.Xml.XmlConvert.ToSingle );
					if ( highDetail && index.Find( ArchiveIndex.HashName( file.Stem + "_hi" ), ".yft" ) is { } high )
					{
						drawable.HighDetail = new DrawableAsset( index, content, high, entry.Member, entry.Kind, vehicleTextures: true );
						if ( drawable.Geometry.VehicleExtraChoices.Length > 1 )
							drawable.HighDetail.ApplyVehicleExtraChoices( drawable.Geometry.VehicleExtraGroup, drawable.Geometry.VehicleExtraChoices );
						else
							drawable.HighDetail.ApplyVehicleExtras( drawable.Geometry.HiddenVehicleExtras );
						if ( vehicle.IsCar && entry is { Kind: Kind.VehicleBody, Member: 0 } ) drawable.HighDetail.SplitDetachablePanels();
					}
				}
			}
			return drawable;
		}
		catch
		{
			drawable.Dispose();
			throw;
		}
	}

	uint? FindCustomizationOwner( in ArchiveIndex.FileEntry file )
	{
		const string suffix = "_mods.rpf";
		string path = index.Archives[file.Archive].Path;
		if ( !path.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) ) return null;
		string model = path[(path.LastIndexOf( '/' ) + 1)..^suffix.Length];
		var vehicle = VehicleArchetypes.FindFragment( "fragments/" + model );
		return vehicle?.Type is "VEHICLE_TYPE_CAR" or "VEHICLE_TYPE_BIKE" or "VEHICLE_TYPE_BICYCLE" or "VEHICLE_TYPE_QUADBIKE" or "VEHICLE_TYPE_TRAILER"
			? ArchiveIndex.HashName( model ) : null;
	}

	internal void ReadDictionaryModels( DictionaryModelRead request
#if GTAV_BOREALIS_GEOMETRY
		, bool storedGeometry
#endif
	)
	{
#if GTAV_BOREALIS_GEOMETRY
		var upload = storedGeometry ? new Borealis.Backend.StoredGeometryUpload() : null;
		List<(DrawableGeometry Geometry, Borealis.Backend.StoredGeometryUpload.Slice Slice)> slices = storedGeometry ? new() : null;
#endif
		try
		{
			CheckOpen();
			var file = FileAt( request.File );
			using var shared = new SharedDictionary( content, file );
			while ( request.Take() is { } member )
			{
				MountedDrawable drawable = null;
				try
				{
					shared.Retain();
#pragma warning disable CA2000
					drawable = new MountedDrawable( index, content, collision, file, member.Entry, shared.Resource, shared.Dispose );
#pragma warning restore CA2000
#if GTAV_BOREALIS_GEOMETRY
					if ( storedGeometry && !drawable.UsesTerrain )
					{
						drawable.StageGeometry( upload, slices );
						member.Completion.SetResult( new( drawable ) );
						drawable = null;
					}
					else
#endif
						member.Completion.SetResult( new( ModelRenderPacket.Read( drawable ) ) );
				}
				catch ( Exception error ) { member.Completion.TrySetException( error ); }
				finally { drawable?.Dispose(); }
			}
#if GTAV_BOREALIS_GEOMETRY
			if ( upload is not null )
			{
				upload.Allocate();
				foreach ( var (geometry, slice) in slices ) upload.Write( slice, geometry.Vertices, geometry.Indices );
				upload.Seal();
			}
#endif
		}
		catch ( Exception error )
		{
#if GTAV_BOREALIS_GEOMETRY
			upload?.Abandon();
#endif
			while ( request.Take() is { } member ) member.Completion.TrySetException( error );
		}
	}

	sealed class SharedDictionary( ArchiveContent source, ArchiveIndex.FileEntry file ) : IDisposable
	{
		internal readonly RscResource Resource = new( source, file );
		int references = 1;

		internal void Retain() => Interlocked.Increment( ref references );

		public void Dispose()
		{
			if ( Interlocked.Decrement( ref references ) == 0 ) Resource.Dispose();
		}
	}

	ArchiveIndex.FileEntry FileAt( uint file ) =>
		file < (uint)index.Files.Length ? index.Files[(int)file] : throw new InvalidDataException( "Mounted file ID is out of range." );

	void CheckOpen() => ObjectDisposedException.ThrowIf( Volatile.Read( ref disposed ) != 0, this );

	public void Dispose()
	{
		if ( Interlocked.Exchange( ref disposed, 1 ) != 0 ) return;
		textures.Dispose();
		content.Dispose();
	}
}

internal sealed class MountedDrawable : IDisposable
{
	internal bool UsesTerrain => Geometry.Sections.Any( section => section.Material.Terrain is not null );
	internal DrawableAsset Geometry { get; }
	internal BinaryReader Metadata { get; }
	internal DrawableAsset HighDetail { get; set; }
	internal float[] VehicleDistances { get; set; }
#if GTAV_BOREALIS_GEOMETRY
	internal Borealis.Backend.StoredGeometryUpload.Slice[] UploadSlices { get; private set; }

	internal void StageGeometry( Borealis.Backend.StoredGeometryUpload upload,
		List<(DrawableGeometry Geometry, Borealis.Backend.StoredGeometryUpload.Slice Slice)> batch )
	{
		var sections = Geometry.Sections;
		UploadSlices = new Borealis.Backend.StoredGeometryUpload.Slice[sections.Count];
		for ( int i = 0; i < sections.Count; i++ )
		{
			var geometry = sections[i].Geometry;
			var slice = upload.Reserve( geometry.Vertices.Length, geometry.Indices.Length );
			UploadSlices[i] = slice;
			batch.Add( (geometry, slice) );
		}
	}

#endif

	internal MountedDrawable( ArchiveIndex index, ArchiveContent content, CollisionReader collision, in ArchiveIndex.FileEntry file, Entry entry,
		RscResource shared = null, Action releaseShared = null, VehicleArchetypes.Definition vehicle = null, bool visualOnly = false, uint? vehicleTextureOwner = null )
	{
		try
		{
			Geometry = new DrawableAsset( index, content, file, entry.Member, entry.Kind, shared, releaseShared,
				preserveLodSlots: vehicle is not null, vehicleTextures: vehicle is not null, vehicleTextureOwner: vehicleTextureOwner );
		}
		catch
		{
			releaseShared?.Invoke();
			throw;
		}
		try
		{
			if ( vehicle is not null && entry.Kind is Kind.Fragment or Kind.VehicleBody )
				Geometry.ApplyVehicleExtras( vehicle, entry.Kind == Kind.VehicleBody );
			if ( vehicle?.IsCar == true && entry is { Kind: Kind.VehicleBody, Member: 0 } ) Geometry.SplitDetachablePanels();
			if ( entry.Name == "hei_ch3_12_casinonew_emmisive" )
				Geometry.RemoveCasinoWindowLighting();
			if ( !visualOnly ) Metadata = collision.ModelMetadata( Geometry, file, entry, vehicle );
		}
		catch
		{
			Geometry.Dispose();
			throw;
		}
	}

	public void Dispose()
	{
		HighDetail?.Dispose();
		Metadata?.Dispose();
		Geometry.Dispose();
	}
}
