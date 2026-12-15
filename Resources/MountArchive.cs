using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal sealed class MountArchive( string directory
#if GTAV_BOREALIS_GEOMETRY
	, bool storedGeometry
#endif
 ) : IDisposable
{
	readonly ManagedArchive archive = new( directory );
	readonly ConcurrentDictionary<uint, Lazy<Dictionary<uint, List<ArchetypeExtension>>>> extensions = new();
	readonly object audioWarmupGate = new();
	readonly ConcurrentDictionary<uint, byte> reportedSynthHorns = new();
	Task audioWarmup;

	internal ScenarioParking.Region[] ReadScenarioParking() => archive.ReadScenarioParking();
	internal IReadOnlyDictionary<string, float> ReadWeatherRain() => archive.ReadWeatherRain();
	internal VehicleHandling ReadVehicleHandling( string model ) => archive.ReadVehicleHandling( model );
	internal ManagedArchive.BikeRiderPose ReadBikeRiderPose( string dictionary ) => archive.ReadBikeRiderPose( dictionary );
	internal MountedVehicleOptions.Option[] ReadVehicleOptions( string model ) => archive.ReadVehicleOptions( model );
	internal bool HasVehicleHorn( string name ) => archive.HasVehicleHorn( name );
	[System.Diagnostics.Conditional( "DEBUG" )]
	internal void ReportUnsupportedHorn( string name )
	{
		const string prefix = "default_";
		if ( !name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) return;
		string model = name[prefix.Length..];
		uint hash = ArchiveIndex.HashName( model );
		if ( reportedSynthHorns.ContainsKey( hash ) ) return;
		var synths = archive.FindDefaultHornSynths( model );
		if ( synths.Length == 0 || !reportedSynthHorns.TryAdd( hash, 0 ) ) return;

		var programs = synths.DistinctBy( synth => (synth.Sound.Program, synth.Sound.TrackCount, synth.Sound.VirtualisationMode) ).Select( synth =>
		{
			string id = $"0x{synth.Sound.Program:x8}";
			if ( synth.Program is null ) return $"{id} missing program";
			var unsupported = SynthPcmVoice.UnsupportedOpcodes( synth.Program.DecodeInstructions() );
			string layout = SynthPcmVoice.UnsupportedSoundLayout( synth.Sound );
			if ( unsupported.Length != 0 ) id += $" needs {SynthPcmVoice.FormatOpcodes( unsupported )}";
			return layout is null ? id : $"{id} (DAT54 {layout})";
		} );
		MountDiagnostics.Fallback( $"The default horn for {model} requires an unsupported synth graph. DAT10 programs: {string.Join( "; ", programs )}." );
	}
	internal IEnumerable<(ArchiveIndex.FileEntry File, uint[] Streams, int[] Indices, bool[] Loops)> FindVehicleHornBanks( string name ) => archive.FindVehicleHornBanks( name );
	internal (ArchiveIndex.FileEntry Bank, uint Stream, float Weight)[] FindVehiclePopVariations( string name, out double silenceWeight )
		=> archive.FindVehiclePopVariations( name, out silenceWeight );
	internal AwcBankCache AudioBanks { get; } = new();
	internal GranularProfileCache GranularProfiles { get; } = new();
	internal (Stream Bank, uint Stream, ArchiveIndex.FileEntry File, VehicleAudioCatalog.SoundMix Mix)? OpenVehicleBikeCue( string name, bool marine = false )
		=> archive.OpenVehicleBikeCue( name, marine );
	internal (bool HasRelease, bool HasStartup) FindEngineStartStages( string model ) => archive.FindEngineStartStages( model );
	internal float GetGearChangeGain( string model ) => archive.GetGearChangeGain( model );
	internal VehicleAudioCatalog.ShiftRecording[] SelectShiftRecordings( string model, string cue, Random random )
		=> archive.SelectShiftRecordings( model, cue, random );
	internal VehicleAudioCatalog.ShiftRecording[] SelectRoadPopRecordings( string model, string cue, Random random )
		=> archive.SelectRoadPopRecordings( model, cue, random );
	internal VehicleAudioCatalog.WeaponSample[] FindWeaponAudioSamples( uint profile, int field )
		=> archive.FindWeaponAudioSamples( profile, field );

	internal VehicleAudioCatalog.WeaponSample? FindWeaponAudioSample( uint sound )
		=> archive.FindWeaponAudioSample( sound );

	internal (VehicleAudioCatalog.WeaponSample[] Samples, float Weight)[] FindWeightedWeaponSamples( uint sound )
		=> archive.FindWeightedWeaponSamples( sound );
	internal VehicleAudioCatalog.WeaponAudioLayer[] FindWeaponFireLayers( uint audioId, bool suppressed, bool player )
		=> archive.FindWeaponFireLayers( audioId, suppressed, player );
	internal VehicleAudioCatalog.WeaponFireRetrigger? FindWeaponFireRetrigger( uint audioId, bool suppressed, bool player, bool automatic = false )
		=> archive.FindWeaponFireRetrigger( audioId, suppressed, player, automatic );
	internal VehicleAudioCatalog.WeaponAudioLayer[] FindWeaponAudioLayers( uint root ) => archive.FindWeaponAudioLayers( root );

	internal Stream OpenAudioBank( ArchiveIndex.FileEntry bank ) => archive.OpenAudioBank( bank );
	internal AudioRelConfig.Configuration ReadAudioConfiguration() => archive.ReadAudioConfiguration();
	internal AudioMixRelations.ResolvedScene ReadAudioMixScene( uint id ) => archive.ReadAudioMixScene( id );
	internal IReadOnlyDictionary<uint, AudioCategoryRelations.Category> ReadAudioCategories() => archive.ReadAudioCategories();
	internal IReadOnlyDictionary<uint, AudioCurveRelations.Curve> ReadAudioCurves() => archive.ReadAudioCurves();
	internal VehicleAudioCatalog.SynthSource FindSynthSource( uint sound ) => archive.FindSynthSource( sound );
	internal SoundParameterRelation FindSoundParameterRelation( uint sound ) => archive.FindSoundParameterRelation( sound );
	internal VehicleAudioCatalog.SoundEnvelope? FindSoundEnvelope( uint sound ) => archive.FindSoundEnvelope( sound );
	internal (VehicleAudioCatalog.RandomizedSound Selection, VehicleAudioCatalog.SoundMix LoopMix,
		VehicleAudioCatalog.SoundMix SelectionMix, VehicleAudioCatalog.WeaponSample[] Samples)? FindRandomizedRecordingLoop( uint sound )
		=> archive.FindRandomizedRecordingLoop( sound );
	internal VehicleAudioCatalog.SurfaceSound FindSurfaceSound( string role, string material, bool exactMaterial )
		=> archive.FindSurfaceSound( role, material, exactMaterial );
	internal VehicleAudioCatalog.WeaponSample? FindWrappedAudioRecording( uint sound ) => archive.FindWrappedAudioRecording( sound );
	internal VehicleAudioCatalog.StreamingSound FindStreamingSound( uint sound ) => archive.FindStreamingSound( sound );
	internal VehicleAudioCatalog.WeaponSample[] FindLayeredDefaultHorn( string model ) => archive.FindLayeredDefaultHorn( model );
	internal (VehicleAudioCatalog.LoopingSound Loop, VehicleAudioCatalog.WeaponSample[] Channels, VehicleAudioCatalog.SoundMix Mix, StreamingGainCurve[][] GainCurves)?
		FindRecordingLoop( uint sound ) => archive.FindRecordingLoop( sound );
	internal VehicleAudioCatalog.WeaponSample[] ResolveStreamingChannels( VehicleAudioCatalog.StreamingSound stream, out StreamingGainCurve[][] gainCurves )
		=> archive.ResolveStreamingChannels( stream, out gainCurves );
	internal VehicleAudioCatalog.WeaponSoundNode[] ReadAudioSoundGraph( uint sound ) => archive.ReadAudioSoundGraph( sound );
	internal (VehicleAudioCatalog.TwinLoopSound Timing, AudioCurveRelations.Curve Curve,
		VehicleAudioCatalog.WeaponSample First, VehicleAudioCatalog.WeaponSample Second)? FindSurfaceTwinLoop( string role, string material )
		=> archive.FindSurfaceTwinLoop( role, material );
	internal (VehicleAudioCatalog.TwinLoopSound Timing, AudioCurveRelations.Curve Curve,
		VehicleAudioCatalog.WeaponSample First, VehicleAudioCatalog.WeaponSample Second)? FindTwinLoop( uint sound )
		=> archive.FindTwinLoop( sound );
	internal VehicleAudioCatalog.AutomationSource FindAutomationSource( uint sound ) => archive.FindAutomationSource( sound );
	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponPumpAudio( string model, string weaponId, bool firstPerson )
		=> archive.ReadWeaponPumpAudio( model, weaponId, firstPerson );

	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponReloadAudio( string model, string weaponId, string magazineComponent, bool firstPerson )
		=> archive.ReadWeaponReloadAudio( model, weaponId, magazineComponent, firstPerson );
	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponDrawAudio( string model, string weaponId )
		=> archive.ReadWeaponDrawAudio( model, weaponId );
	internal IEnumerable<(string Sequence, float Release, float Create)> ReadWeaponMagazineVisibility( string model, string weaponId, string magazineComponent, bool firstPerson )
		=> archive.ReadWeaponMagazineVisibility( model, weaponId, magazineComponent, firstPerson );
	internal float? FindSharedMagazineReloadDuration( string model, string weaponId, string magazineComponent, float animationRate, bool cover )
		=> archive.FindSharedMagazineReloadDuration( model, weaponId, magazineComponent, animationRate, cover );
	internal (float Intro, float Loop, float Exit, float EmptyExit)? FindIncrementalReloadDurations(
		string model, string weaponId, string magazineComponent, float animationRate )
		=> archive.FindIncrementalReloadDurations( model, weaponId, magazineComponent, animationRate );
	internal byte[] ReadWeaponParticleTexture( string effect, string texture ) => archive.ReadWeaponParticleTexture( effect, texture );
	internal Dictionary<string, WeaponParticleCatalog.Timeline> ReadWeaponParticleTimelines( IEnumerable<string> effects )
		=> archive.ReadWeaponParticleTimelines( effects );
	internal WeaponMeleeActions.HitDamage? FindWeaponMeleeDamage( string model, string weaponId, string action ) =>
		archive.FindWeaponMeleeDamage( model, weaponId, action );

	internal WeaponMeleeActions.TargetRange? FindMeleeTargetRange( string action ) => archive.FindMeleeTargetRange( action );
	internal WeaponMeleeActions.EntrySelection? FindMeleeEntrySelection( string action, bool npc = false ) =>
		archive.FindMeleeEntrySelection( action, npc );

	internal WeaponMeleeActions.EntryTargetConditions FindMeleeEntryTargetConditions( string action ) =>
		archive.FindMeleeEntryTargetConditions( action );
	internal IEnumerable<ManagedArchive.MeleeComboStep> ReadWeaponMeleeCombo( string model, string weaponId )
		=> archive.ReadWeaponMeleeCombo( model, weaponId );

	internal VehicleAppearance ReadVehicleAppearance() => archive.ReadVehicleAppearance();
	internal IReadOnlyDictionary<string, WeaponDefinitions.AmmoDefinition> WeaponAmmo => archive.WeaponAmmo;
	internal IReadOnlyList<WeaponDefinitions.AmmoPickup> WeaponAmmoPickups => archive.WeaponAmmoPickups;
	internal WeaponDefinitions.Definition? FindWeaponDefinition( string name, string model ) => archive.FindWeaponDefinition( name, model );
	internal (string Fire, string Reload) FindWeaponAnimations( string model, string weaponId = null )
	{
		if ( !WeaponPrefab.IsWeaponModel( model ) || model.StartsWith( "fragments/", StringComparison.OrdinalIgnoreCase ) )
			return default;

		var explicitSet = WeaponPrefab.AnimationDictionaries( model );
		var set = archive.FindWeaponAnimationSet( model, weaponId: weaponId );
		var firstPerson = archive.FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId );
		return (PreferDefault( set.Fire, firstPerson.Fire ) ?? explicitSet.Fire,
			PreferDefault( set.Reload, firstPerson.Reload ) ?? explicitSet.Reload);

		static string PreferDefault( string authored, string firstPerson ) => string.IsNullOrEmpty( authored ) ? firstPerson : authored;
	}

	internal bool NeedsWeaponAnimationVariant( string model, string weaponId ) =>
		archive.FindWeaponAnimationSet( model, weaponId: weaponId ) != archive.FindWeaponAnimationSet( model ) ||
		archive.FindWeaponAnimationSet( model, firstPerson: true, weaponId: weaponId ) != archive.FindWeaponAnimationSet( model, firstPerson: true ) ||
		(archive.FindWeaponDefinition( null, model ) is null &&
			archive.FindWeaponDefinition( "WEAPON_" + weaponId, model ) is { ReloadClips.Count: > 0 });
	internal bool HasVehicleHighDetail( string model ) => archive.HasVehicleHighDetail( model );
	internal VehicleArchetypes VehicleArchetypes => archive.VehicleArchetypes;
	internal VehiclePopulation ReadVehiclePopulation() => archive.ReadVehiclePopulation();
	internal WorldZone[] ReadWorldZones() => archive.ReadWorldZones();
	internal VehicleGenerator[] ReadVehicleGenerators( uint file ) => archive.ReadVehicleGenerators( file );

	internal BinaryReader OpenCatalog( bool physicsOnly ) => archive.OpenCatalog( physicsOnly );
	internal GateMotion GetGateMotion( uint hash )
	{
		if ( archive.FindArchetype( hash ) is not { } archetype ||
			(archetype.Flags & (uint)ArchetypeFlags.DoorPhysics) == 0 ) return GateMotion.None;

		return GtaSlidingGate.Classify( archetype.SpecialAttribute, (Vector3)archetype.Min, (Vector3)archetype.Max );
	}

	internal uint GetArchetypeFlags( uint hash ) => archive.FindArchetype( hash )?.Flags ?? 0;

	internal BBox GetArchetypeBounds( uint hash )
	{
		var archetype = archive.FindArchetype( hash ) ?? throw new InvalidDataException( $"Missing archetype {hash:X8}." );
		return new BBox( (Vector3)archetype.Min * PacketReader.UnitsPerMetre, (Vector3)archetype.Max * PacketReader.UnitsPerMetre );
	}
	internal bool HasEngineLayers( string model ) => archive.HasEngineLayers( model );
	internal Task WarmVehicleAudioAsync()
	{
		lock ( audioWarmupGate ) return audioWarmup ??= WarmVehicleBanksAsync();
	}

	async Task WarmVehicleBanksAsync()
	{
		await archive.WarmVehicleAudioAsync().ConfigureAwait( false );
		try
		{
			await using var skid = await VehicleAudioDecoder.OpenSurfaceTwinLoopAsync( this, "skid", "asphalt" ).ConfigureAwait( false );
		}
		catch ( ObjectDisposedException ) { }
		catch ( Exception error ) when ( error is not OutOfMemoryException )
		{
			new Sandbox.Diagnostics.Logger( "GTA audio" ).Warning( error, "Could not preload the GTA road skid bank." );
		}
	}
	internal VehicleAudioCatalog.Wave? FindVehicleEngine( string model ) => archive.FindVehicleEngine( model );

	internal PackedNavMesh ReadNavigation( int x, int y ) => archive.ReadNavigation( x, y );
	internal PackedRoadRegion ReadRoadRegion( int id ) => archive.ReadRoadRegion( id );
	internal void ReadTrevor( Kind kind, TrevorGarment garment, int variant, Action<FragmentPose.BoneBinding[]> addSkeleton, Action<DrawableAsset, CitizenBoneMap, byte[], Func<string, byte[]>> addPart,
		Action<FragmentPose.BoneBinding[], string, AnimationDictionary.Segment, AnimationFrames.Animation> addAnimation, string weaponModel, string weaponId, string magazineComponent )
		=> archive.ReadTrevor( kind, garment, variant, addSkeleton, addPart, addAnimation, weaponModel, weaponId, magazineComponent );
	internal string CollisionDigest( uint file ) => archive.CollisionDigest( file );
	internal void ReadCollisionTriangles( uint file, Action<System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3> triangle, Action endLeaf )
		=> archive.ReadCollisionTriangles( file, triangle, endLeaf );
	internal void ReadCollisionTriangles( uint file,
		Action<System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, byte> triangle, Action endLeaf )
		=> archive.ReadCollisionTriangles( file, triangle, endLeaf );
	internal System.Collections.Generic.IReadOnlyList<string> CollisionMaterialNames => archive.CollisionMaterialNames;

	internal BinaryReader Read( int kind, uint file, uint member, string path = null )
	{
		bool measure = StreamMeasurements.Archive.Enabled && ThreadSafe.IsMainThread;
		long start = measure ? Stopwatch.GetTimestamp() : 0;
		using var stage = new StreamMeasurements.Stage( "archive_access" );
		try { return archive.Read( kind, file, member ); }
		finally
		{
			if ( measure ) StreamMeasurements.RecordArchiveRead( kind, file, member, path, start );
		}
	}

	internal BinaryReader Read( Entry entry ) => Read( (int)entry.Kind, entry.File, entry.Member, entry.Name );

	internal Vector3? ReadScopeLensCenter( Entry entry )
	{
		using var drawable = archive.ReadDrawable( entry, visualOnly: true );
		return ModelRenderPacket.ReadScopeLensCenter( drawable.Geometry ) is { } center
			? (Vector3)center * PacketReader.UnitsPerMetre : null;
	}

	internal Vector3? ReadFrontSight( Entry entry, bool separateSight )
	{
		var muzzle = separateSight ? Transform.Zero : ReadAttachmentFrame( entry, "Gun_Muzzle" );
		if ( muzzle is null ) return null;
		using var drawable = archive.ReadDrawable( entry, visualOnly: true );
		return ModelRenderPacket.ReadFrontSight( drawable.Geometry, (System.Numerics.Vector3)(muzzle.Value.Position / PacketReader.UnitsPerMetre), separateSight ) is { } point
			? (Vector3)point * PacketReader.UnitsPerMetre : null;
	}

	internal Transform? ReadAttachmentFrame( Entry entry, string name )
	{
		using var drawable = archive.ReadDrawable( entry );
		var bones = drawable.Geometry.ReadDrawableBones();
		if ( bones is null ) return null;
		int index = Array.FindIndex( bones, bone => bone.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) );
		if ( index < 0 ) return null;

		var frame = Transform.Zero;
		while ( index >= 0 )
		{
			var bone = bones[index];
			if ( bone.Parent >= index || bone.Parent < -1 ) return null;
			var local = new Transform( (Vector3)bone.Position * PacketReader.UnitsPerMetre, (Rotation)bone.Rotation );
			frame = local.ToWorld( frame );
			index = bone.Parent;
		}
		return frame;
	}

	internal PreparedModelData ReadModel( Entry entry, bool highDetail = false, bool visualOnly = false )
	{
		if ( entry.Kind == Kind.Collision ) return new( Read( entry ) );
		using var stage = new StreamMeasurements.Stage( "model_decode" );
		bool vehicleRig = entry.Kind == Kind.VehicleBody || (entry.Kind == Kind.Fragment && VehicleArchetypes.FindFragment( entry.Name ) is not null);
		var drawable = archive.ReadDrawable( entry, highDetail || (!visualOnly && (vehicleRig || entry.Kind == Kind.VehicleWheel)), visualOnly );
		if ( visualOnly )
		{
			using ( drawable )
				return new( ModelRenderPacket.Read( drawable, visualOnly: true ) );
		}
		string animationModel = entry.WeaponAnimationModel ?? entry.Name;
		var (fireDictionary, reloadDictionary) = entry.Kind == Kind.Model ? FindWeaponAnimations( animationModel, entry.WeaponId ) : default;
		bool weaponRig = !string.IsNullOrEmpty( fireDictionary ) || !string.IsNullOrEmpty( reloadDictionary );
		bool weaponModel = entry.Kind is Kind.Model or Kind.Fragment && WeaponPrefab.IsWeaponModel( animationModel );
#if GTAV_BOREALIS_GEOMETRY
		if ( storedGeometry && !vehicleRig && !weaponRig && entry.Kind != Kind.VehicleWheel &&
			!drawable.Geometry.IsVehicleCustomization && !drawable.UsesTerrain ) return new( drawable );
#endif
		using ( drawable )
		{
			var attachments = vehicleRig ? drawable.Geometry.ReadVehicleAttachments() : null;
			if ( entry.Kind == Kind.VehicleWheel && drawable.Geometry.ReadVehicleTireDimensions( entry.Member ) is { X: > 0 } tire )
				attachments = [(DrawableAsset.TireDimensionsAttachment, tire)];
			var bones = entry.Kind == Kind.VehicleBody ? drawable.Geometry.ReadVehicleBones() : null;
			var weaponBones = weaponModel ? drawable.Geometry.ReadDrawableBones() : null;
			if ( weaponRig ) bones = weaponBones;
			if ( highDetail && drawable.HighDetail is not { Sections.Count: > 0 } ) return default;
			var doors = entry.Kind == Kind.VehicleBody && entry.Member == 0 && !highDetail
				? VehicleDoors.Read( drawable.Geometry.Resource, new FragmentPhysics( drawable.Geometry.Resource ) ) : null;
			int interiorTriangles = 0;
			if ( entry.Kind == Kind.VehicleBody )
			{
				var source = highDetail ? drawable.HighDetail : drawable.Geometry;
				foreach ( var section in source.Sections )
					if ( (!highDetail || section.Lod == 0) && ModelRenderPacket.IsVehicleInterior( section.Material.Name ) )
						interiorTriangles += section.Geometry.IndexCount / 3;
			}
			var animations = weaponRig && bones is { Length: > 0 } ? ReadWeaponAnimations( entry, bones ) : null;
			if ( weaponRig && animations is not { Length: > 0 } ) bones = null;
			return new PreparedModelData( ModelRenderPacket.Read( drawable, bones, highOnly: highDetail ), attachments, bones, doors, interiorTriangles )
			{
				WeaponAnimations = animations,
				Lights = entry.Kind == Kind.Model ? drawable.Geometry.ReadLights() : null,
				StaticWeaponBones = bones is null ? weaponBones : null,
				IsVehicleCustomization = drawable.Geometry.IsVehicleCustomization
			};
		}
	}

	static readonly HashSet<string> WeaponFireClips = new( StringComparer.Ordinal ) { "w_fire", "w_fire_looped", "w_dryfire" };
	static readonly Dictionary<string, string> JerryCanClips = new( StringComparer.Ordinal ) { ["action_jerrycan"] = "w_fire" };
	static readonly HashSet<string> WeaponReloadClips = new( StringComparer.Ordinal )
	{
		"w_reload_aim", "w_reload_aim_empty", "w_reload_start", "w_reload_loop", "w_reload_end",
		"w_reload_aim_in", "w_reload_aim_loop", "w_reload_aim_out"
	};

	PreparedModelData.WeaponAnimation[] ReadWeaponAnimations( Entry entry, FragmentPose.BoneBinding[] bones )
	{
		string model = entry.WeaponAnimationModel ?? entry.Name;
		var animations = new List<PreparedModelData.WeaponAnimation>();
		var boneTags = new HashSet<ushort>();
		var accepted = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var bone in bones ) boneTags.Add( bone.Tag );
		if ( model is "w_am_jerrycan" or "w_ch_jerrycan" or "w_am_jerrycan_sf" )
			archive.ReadWeaponAnimationClips( "anim@scripted@player@freemode@ig4_chem_pour@male@", WeaponFireClips, accepted, Add, JerryCanClips );
		var firstPerson = archive.FindWeaponAnimationSet( model, firstPerson: true, weaponId: entry.WeaponId );
		var authored = archive.FindWeaponAnimationSet( model, weaponId: entry.WeaponId );
		var fallback = WeaponPrefab.AnimationDictionaries( model );
		ReadClips( WeaponFireClips, firstPerson.Fire, authored.Fire, fallback.Fire, accepted, Add );
		ReadFireProfile( archive.FindAimedWeaponAnimationSet( model, entry.WeaponId, scoped: false ).Fire, "aim_", firstPerson.Fire );
		ReadFireProfile( archive.FindAimedWeaponAnimationSet( model, entry.WeaponId, scoped: true ).Fire, "scope_", firstPerson.Fire );
		ReadFireProfile( firstPerson.Injured, "view_injured_", firstPerson.Fire );
		ReadFireProfile( firstPerson.Cover, "view_cover_", firstPerson.Fire );
		ReadFireProfile( archive.FindOneHandedNpcWeaponAnimationSet( model, entry.WeaponId ).Fire, "gang1h_", authored.Fire );
		ReadFireProfile( authored.Injured, "injured_", authored.Fire );
		ReadFireProfile( authored.Cover, "cover_", authored.Fire );
		var worldClips = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var action in archive.WeaponReloadActions( model, entry.WeaponId, entry.MagazineComponent ) )
		{
			if ( archive.FindWeaponReloadPair( model, entry.WeaponId, action, entry.MagazineComponent ) is { } pair )
				Add( "w_" + action, pair.Weapon.Segment, pair.Weapon.Frames );
			bool separateCover = action.StartsWith( "reload_cover_", StringComparison.Ordinal ) && authored.Cover != firstPerson.Cover;
			if ( (authored.Reload != firstPerson.Reload || separateCover) &&
				archive.FindWeaponReloadPair( model, entry.WeaponId, action, entry.MagazineComponent, firstPerson: false ) is { } worldPair )
				AddWorld( "w_" + action, worldPair.Weapon.Segment, worldPair.Weapon.Frames );
		}
		ReadClips( WeaponReloadClips, firstPerson.Reload, authored.Reload, fallback.Reload, accepted, Add );
		if ( authored.Fire != firstPerson.Fire )
			ReadClips( WeaponFireClips, authored.Fire, null, null, worldClips, AddWorld );
		if ( authored.Reload != firstPerson.Reload )
			ReadClips( WeaponReloadClips, authored.Reload, null, null, worldClips, AddWorld );
		if ( model == "w_me_switchblade" )
		{
			if ( archive.FindAnimationSegment( WeaponPrefab.SwitchbladeViewDraw, "w_unholster", 0 ) is { } viewDraw )
				Add( "w_unholster", viewDraw.Segment, viewDraw.Animation );
			if ( archive.FindAnimationSegment( WeaponPrefab.SwitchbladeWorldDraw, "w_unholster", 0 ) is { } worldDraw )
				AddWorld( "w_unholster", worldDraw.Segment, worldDraw.Animation );
		}
		return animations.ToArray();

		void ReadFireProfile( string profile, string prefix, string defaultProfile )
		{
			if ( profile == defaultProfile ) return;
			var imported = new HashSet<string>( StringComparer.Ordinal );
			ReadClips( WeaponFireClips, profile, null, null, imported,
				( name, segment, frames ) => AddSequence( name, segment, frames, imported, prefix ) );
		}

		void ReadClips( HashSet<string> names, string firstPersonSet, string defaultSet, string fallbackDictionary,
			HashSet<string> imported, Action<string, AnimationDictionary.Segment, AnimationFrames.Animation> add )
		{
			Read( firstPersonSet, true );
			if ( !string.Equals( firstPersonSet, defaultSet, StringComparison.OrdinalIgnoreCase ) ) Read( defaultSet, true );
			Read( fallbackDictionary, false );

			void Read( string id, bool authoredSet )
			{
				if ( !string.IsNullOrWhiteSpace( id ) && !names.IsSubsetOf( imported ) )
					archive.ReadWeaponAnimationClips( id, names, imported, add, authoredSet: authoredSet );
			}
		}

		void Add( string name, AnimationDictionary.Segment segment, AnimationFrames.Animation frames )
			=> AddSequence( name, segment, frames, accepted, "" );

		void AddWorld( string name, AnimationDictionary.Segment segment, AnimationFrames.Animation frames )
			=> AddSequence( name, segment, frames, worldClips, "world_" );

		void AddSequence( string name, AnimationDictionary.Segment segment, AnimationFrames.Animation frames,
			HashSet<string> imported, string prefix )
		{
			foreach ( var track in frames.Tracks )
			{
				if ( track.Kind is not (0 or 1) || !boneTags.Contains( track.Bone ) ) continue;
				animations.Add( new( prefix + name, segment, frames ) );
				imported.Add( name );
				return;
			}
		}
	}

	internal void ReadDictionaryModels( DictionaryModelRead request )
	{
		using var stage = new StreamMeasurements.Stage( "model_dictionary_batch" );
		archive.ReadDictionaryModels( request
#if GTAV_BOREALIS_GEOMETRY
			, storedGeometry
#endif
		);
	}

	internal Dictionary<uint, ArraySegment<byte>> ReadTextures( uint file, uint[] members, out long inflated )
	{
		using var stage = new StreamMeasurements.Stage( "texture.total" );
		return archive.ReadTextures( file, members, out inflated );
	}

	internal IReadOnlyList<ArchetypeExtension> GetExtensions( uint file, uint archetype )
	{
		if ( file == uint.MaxValue ) return [];
		if ( !extensions.TryGetValue( file, out var entry ) )
			entry = extensions.GetOrAdd( file, key => new( () => ReadExtensions( key ) ) );
		try
		{
			return entry.Value.TryGetValue( archetype, out var items ) ? items : [];
		}
		catch
		{
			extensions.TryRemove( new( file, entry ) );
			throw;
		}
	}

	Dictionary<uint, List<ArchetypeExtension>> ReadExtensions( uint file )
	{
		using var data = Read( -5, file, 0 );
		return ArchetypeExtension.ReadDictionary( data );
	}

	public void Dispose() => archive.Dispose();
}
