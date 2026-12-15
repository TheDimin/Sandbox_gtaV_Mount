using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Microsoft.Win32;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal static class ArchetypePhysics
{
	internal const float ObjectHealth = 1000f;

	internal const uint ParkingHut2 = 0x122c438c;
}

public sealed partial class GtaMount : BaseGameMount, IGtaWorldSource
{
	public override string Ident => "gtav";
	public override string Title => "Grand Theft Auto V Enhanced";
	public override long? SteamAppId => 3240220;

	string directory;
	MountArchive archive;
	IReadOnlyDictionary<string, float> weatherRain;
	internal readonly Dictionary<uint, string> MapNames = new();
	readonly Dictionary<uint, string> archetypeNames = new();
	readonly Dictionary<uint, string> graphicsTextureNames = new();
	UnlistedCatalog unlistedCatalog;

#if !GTAV_STOCK_ENGINE
	protected override bool HasUnlistedResources => unlistedCatalog is not null;
#endif

	internal AssetLoader FindTextureAsset( string dictionary, string name ) =>
		GetByPath( $"mount://{Ident}/textures/{dictionary}/{name}.vtex" ) as AssetLoader;

	internal AssetLoader FindGraphicsTexture( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return null;
		if ( name.StartsWith( "hash_", StringComparison.Ordinal ) &&
			uint.TryParse( name.AsSpan( 5 ), System.Globalization.NumberStyles.HexNumber, null, out uint hash ) )
			name = graphicsTextureNames.GetValueOrDefault( hash );
		return string.IsNullOrWhiteSpace( name ) ? null : FindTextureAsset( "graphics", name );
	}

	internal string FindPrefabPath( uint hash ) => archetypeNames.TryGetValue( hash, out var name )
		? $"mount://{Ident}/archetypes/{name}.prefab" : null;

	protected override void Initialize( InitializeContext context )
	{
		if ( !OperatingSystem.IsWindows() ) return;
		var rockstar = Registry.GetValue( @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Rockstar Games\GTAV Enhanced", "InstallFolder", null ) as string;
		directory = new[] { Environment.GetEnvironmentVariable( "GTA_V_ENHANCED_DIR" ), context.GetFileSystem( 3240220 )?.GetFullPath( "/" ), rockstar }
			.FirstOrDefault( x => !string.IsNullOrWhiteSpace( x ) && File.Exists( Path.Combine( x, "GTA5_Enhanced.exe" ) ) && File.Exists( Path.Combine( x, "common.rpf" ) ) );
		IsInstalled = directory is not null;
	}

	protected override Task Mount( MountContext context )
	{
#if GTAV_BOREALIS_GEOMETRY
		archive = new MountArchive( directory, storedGeometry: Graphics.ProcessDraws || Application.IsDedicatedServer );
#else
		archive = new MountArchive( directory );
#endif
		Textures = new( archive );
		var unlisted = new UnlistedCatalog();
		var weapons = new List<(string Model, AssetLoader Asset)>();
		try
		{
			WarmVehicleAudio();
			using var catalog = archive.OpenCatalog( Application.IsDedicatedServer );
			var reader = archive;
			var vehicles = reader.VehicleArchetypes;
			var vehiclePrefabs = new Dictionary<string, VehiclePrefab>( StringComparer.OrdinalIgnoreCase );
			var shopImages = new Dictionary<string, (string Path, int Priority)>( StringComparer.OrdinalIgnoreCase );
			worldCatalog = Task.Run( () => WorldCatalog.Read( reader ) );
			while ( catalog.BaseStream.Position < catalog.BaseStream.Length )
			{
				var entry = new Entry( (Kind)catalog.ReadInt32(), catalog.ReadUInt32(), catalog.ReadUInt32(), catalog.Text() );
				if ( entry.Kind == Kind.Invalid )
				{
					MountDiagnostics.Fallback( $"Skipping GTA dictionary {entry.Name}" );
					continue;
				}
				var definition = entry.Kind == Kind.Fragment ? vehicles.FindFragment( entry.Name ) : null;
				bool isVehicle = definition is not null;
				if ( isVehicle )
				{
					string model = entry.Name["fragments/".Length..];
					var prefab = new VehiclePrefab( definition );
					vehiclePrefabs[model] = prefab;
					prefab.Tags.Add( "gta-vehicle" );
#if GTAV_STOCK_ENGINE
					prefab.Tags.Add( "vehicle" );
					prefab.Tags.Add( "item" );
					if ( definition.IsCar )
						context.Add( ResourceType.Model, $"models/vehicle-rigs/{model}", new VehiclePrefab.StockRig( prefab, model ) { Flags = ResourceFlags.DeveloperOnly } );
#endif
					string thumbnail = definition.IsCar || definition.IsTwoWheeler
						? $"mount://gtav/models/{entry.Name}/body.vmdl"
						: $"mount://gtav/models/{entry.Name}.vmdl";
					prefab.Tags.Add( $"thumbnail-model:{thumbnail}" );
					if ( definition.IsCar ) prefab.Tags.Add( "gta-car" );
					if ( definition.Type is { } type && type.StartsWith( "VEHICLE_TYPE_", StringComparison.Ordinal ) )
						prefab.Tags.Add( $"gta-vehicle-type-{type["VEHICLE_TYPE_".Length..].ToLowerInvariant().Replace( '_', '-' )}" );
					if ( definition.VehicleClass is { } vehicleClass && vehicleClass.StartsWith( "VC_", StringComparison.Ordinal ) )
						prefab.Tags.Add( $"gta-vehicle-class-{vehicleClass["VC_".Length..].ToLowerInvariant().Replace( '_', '-' )}" );
					context.Add( ResourceType.PrefabFile, $"vehicles/{model}", prefab );
					context.Add( ResourceType.GameResource, $"vehicle-options/{model}.vehicleoptions", new VehicleOptionsLoader( definition ) );
				}
				var distances = definition?.Data.Element( "lodDistances" )?.Value.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
				float vehicleFarDistance = distances is { Length: >= 4 }
					? System.Xml.XmlConvert.ToSingle( distances[^1] ) * PacketReader.UnitsPerMetre : 0;
				if ( definition?.IsCar == true )
				{
					foreach ( var (member, name) in new[] { (65u, "door_dside_f"), (66u, "door_pside_f"), (68u, "door_dside_r"), (72u, "door_pside_r"), (80u, "bonnet") } )
						unlisted.Add( entry with { Kind = Kind.VehicleBody, Member = member, Name = $"{entry.Name}/{name}" } );
				}
				if ( definition is { IsCar: true } or { IsTwoWheeler: true } )
				{
					RegisterVehicleModel( context, vehicleFarDistance, entry with { Kind = Kind.VehicleBody, Name = $"{entry.Name}/body" } );
					RegisterVehicleModel( context, vehicleFarDistance, entry with { Kind = Kind.VehicleWheel, Name = $"{entry.Name}/wheel" } );
					RegisterVehicleModel( context, vehicleFarDistance, entry with { Kind = Kind.VehicleWheel, Member = 1, Name = $"{entry.Name}/wheel_rear" } );
					continue;
				}

				AssetLoader RegisterVehicleModel( MountContext context, float farDistance, Entry part )
				{
					bool roadVehicle = definition.Type is "VEHICLE_TYPE_CAR" or "VEHICLE_TYPE_BIKE" or "VEHICLE_TYPE_BICYCLE"
						or "VEHICLE_TYPE_QUADBIKE" or "VEHICLE_TYPE_TRAILER";
					var asset = new AssetLoader( part )
					{
						VehicleFarDistance = farDistance,
						UsesWorldDistanceLods = roadVehicle && float.IsFinite( farDistance ) && farDistance > 0
					};
					context.Add( ResourceType.Model, $"models/{part.Name}", asset );
					return asset;
				}

				switch ( entry.Kind )
				{
					case Kind.Scene:
						MapNames[entry.File] = entry.Name;
						unlisted.Add( entry );
						break;
					case Kind.Prefab:
						archetypeNames[entry.Member] = entry.Name;
						unlisted.Add( entry );
						break;
					case Kind.Texture:
						IndexVehicleShopImage( entry.Name, shopImages );
						if ( entry.Name.StartsWith( "graphics/", StringComparison.OrdinalIgnoreCase ) )
						{
							var textureName = entry.Name["graphics/".Length..];
							graphicsTextureNames[entry.Member] = textureName;
						}
						unlisted.Add( entry );
						break;
					case Kind.Collision:
						unlisted.Add( entry );
						break;
					default:
						if ( isVehicle ||
							(entry.Kind is Kind.Model or Kind.Fragment && WeaponPrefab.IsWeaponModel( entry.Name )) )
						{
							var asset = isVehicle ? RegisterVehicleModel( context, vehicleFarDistance, entry ) : new AssetLoader( entry );
							if ( !isVehicle ) context.Add( ResourceType.Model, $"models/{entry.Name}", asset );
							weapons.Add( (entry.Name, asset) );
						}
						else
						{
							unlisted.Add( entry );
						}
						break;
				}
			}
			foreach ( var (model, prefab) in vehiclePrefabs )
			{
				if ( shopImages.TryGetValue( model, out var image ) || shopImages.TryGetValue( model + "_b", out image ) )
					prefab.Tags.Add( $"thumbnail-texture:mount://{Ident}/textures/{image.Path}.vtex" );
			}
			foreach ( var (model, asset) in weapons )
				WeaponPrefab.Register( this, context, model, asset, unlisted );
			foreach ( var ammo in reader.WeaponAmmo.Values )
				context.Add( ResourceType.GameResource, WeaponAmmoLoader.PathFor( ammo.Name ), new WeaponAmmoLoader( ammo ) );
			foreach ( var pickup in reader.WeaponAmmoPickups )
			{
				string model = $"models/{pickup.Model}.vmdl";
				if ( reader.WeaponAmmo.ContainsKey( pickup.Award.Ammo ) &&
					(GetByPath( $"mount://{Ident}/{model}" ) is not null || unlisted.TryFind( model, out _, out _ )) )
					context.Add( ResourceType.PrefabFile, $"weapon-ammo/pickups/{pickup.Name.ToLowerInvariant()}", new WeaponAmmoPickupPrefab( pickup ) );
			}
			context.Add( ResourceType.GameResource, CoronaLoader.PathName, new CoronaLoader() );
			var muzzleTimelines = WeaponMuzzlePrefab.Register( context, reader );
			context.Add( ResourceType.Material, WeaponTracerPrefab.MaterialPath, new WeaponTracerMaterial( tintable: false ) );
			context.Add( ResourceType.PrefabFile, WeaponTracerPrefab.PathName, new WeaponTracerPrefab( WeaponTracerPrefab.MaterialPath ) );
			context.Add( ResourceType.Material, WeaponTracerPrefab.TintableMaterialPath, new WeaponTracerMaterial( tintable: true ) );
			context.Add( ResourceType.PrefabFile, WeaponTracerPrefab.TintablePathName, new WeaponTracerPrefab( WeaponTracerPrefab.TintableMaterialPath, muzzleTimelines ) );
			foreach ( string casing in new[] { "ptfx_model_pistol_casing", "ptfx_model_pistol_casing_hi", "ptfx_model_rifle_casing_hi", "ptfx_model_shotgun_casing", "ptfx_model_shotgun_casing_hi" } )
			{
				var entry = new Entry( Kind.ParticleModel, ArchiveIndex.HashName( "core" ), ArchiveIndex.HashName( $"{casing}/{casing}" ), casing );
				context.Add( ResourceType.Model, $"weapon-effects/models/{casing}", new AssetLoader( entry ) );
			}
			if ( !Application.IsHeadless )
			{
				context.Add( ResourceType.GameResource, WeaponAudioLoader.RootPath, new WeaponAudioLoader() );
				context.Add( ResourceType.GameResource, "vehicle-audio", new VehicleAudioLoader() );
				context.Add( ResourceType.GameResource, "bike-audio", new VehicleAudioLoader( bikeCues: true ) );
				context.Add( ResourceType.GameResource, "marine-audio", new VehicleAudioLoader( marineCues: true ) );
			}
			context.Add( ResourceType.GameResource, "vehicle-horns", new VehicleAudioLoader( horns: true ) );
			context.Add( ResourceType.Scene, "gtaV", new WorldLoader() );
			if ( !Application.IsDedicatedServer )
				TrevorClothing.Register( context );
#if GTAV_STOCK_ENGINE
			unlisted.Register( context );
#endif
			unlistedCatalog = unlisted;
			return FinishMount( muzzleTimelines, Task.Run( reader.ReadWeatherRain ) );
		}
		catch
		{
			Shutdown();
			throw;
		}
	}

	async Task FinishMount( Task muzzleTimelines, Task<IReadOnlyDictionary<string, float>> rain )
	{
		await Task.WhenAll( muzzleTimelines, rain );
		weatherRain = await rain;
		IsMounted = true;
	}

#if !GTAV_STOCK_ENGINE
	protected override Sandbox.Mounting.ResourceLoader ResolveUnlistedResource( ReadOnlySpan<char> path, out ResourceType type, out string canonicalPath )
	{
		type = default;
		canonicalPath = null;
		if ( unlistedCatalog is null || !unlistedCatalog.TryFind( path, out var entry, out var folder ) ) return null;

		type = folder.Type;
		canonicalPath = $"{folder.Name}/{entry.Name}{folder.Extension}";
		return entry.Kind switch
		{
			Kind.Scene => new MapLoader( entry ),
			Kind.Prefab => new ArchetypeLoader( entry ),
			_ => new AssetLoader( entry )
		};
	}

#endif

	Task<WorldCatalog> worldCatalog, storyWorldCatalog;

	internal async Task<SoundEvent> LoadVehicleHornAsync( string name, string path )
	{
		var reader = archive;
		if ( reader is null ) return null;
		if ( Application.IsHeadless )
		{
			if ( !await Task.Run( () => reader.HasVehicleHorn( name ) ) ) return null;
			await GameTask.MainThread();
			return new SoundEvent();
		}

		var waves = await VehicleAudioDecoder.ReadHornAsync( reader, directory, name );
		if ( waves.Length == 0 ) return null;
		await GameTask.MainThread();
		return new SoundEvent
		{
			Sounds = waves.Select( (clip, index) => SoundFile.FromWav( $"{path}/horn_{index}.vsnd", clip.Wave,
				new SoundFile.LoadOptions { Loop = clip.Loop } ) ).ToList()
		};
	}

	public async Task<bool> HasLayeredDefaultHornAsync( string model )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return false;
		bool found = await Task.Run( () => reader.FindLayeredDefaultHorn( model ) is not null ).ConfigureAwait( false );
		return archive == reader && found;
	}

	internal bool HasEngineLayers( string model ) => archive?.HasEngineLayers( model ) == true;

	internal Task<SynthPcmVoice> ReadSynthPcmAsync( uint sound, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return Task.FromResult<SynthPcmVoice>( null );
		return Task.Run( () =>
		{
			var source = reader.FindSynthSource( sound );
			token.ThrowIfCancellationRequested();
			if ( source is null || archive != reader ) return null;
			return new SynthPcmVoice( source, 48_000 );
		}, token );
	}

	internal async Task<AutomationSamplePlayer> ReadRecordedAutomationAsync( uint sound,
		Func<AutomationTimeline.Note, VehicleAudioCatalog.SoundMix, VehicleAudioCatalog.SoundMix> resolveMix, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var player = await VehicleAudioDecoder.OpenRecordedAutomationAsync( reader, sound, 48_000, resolveMix, token ).ConfigureAwait( false );
		if ( archive == reader ) return player;
		if ( player is not null ) await player.DisposeAsync().ConfigureAwait( false );
		return null;
	}

	internal void WarmVehicleAudio()
	{
		if ( Application.IsHeadless || archive is not { } reader ) return;
		_ = reader.WarmVehicleAudioAsync();
	}

	internal async Task<StreamingSoundPcm> ReadStreamingSoundAsync( uint sound, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var source = await VehicleAudioDecoder.OpenStreamingSoundAsync( reader, sound, token ).ConfigureAwait( false );
		if ( source.Voice is not { } voice )
			throw new NotSupportedException( $"DAT54 stream {sound:x8} has no supported AWC channel layout." );
		try
		{
			if ( archive == reader )
				return StreamingSoundPcm.Create( voice, source.Definition.Mix, source.Channels, source.GainCurves );
		}
		catch
		{
			await voice.DisposeAsync().ConfigureAwait( false );
			throw;
		}
		await voice.DisposeAsync().ConfigureAwait( false );
		return null;
	}

	internal async Task<StreamingSoundPcm> ReadRecordingLoopAsync( uint sound, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var source = await VehicleAudioDecoder.OpenRecordingLoopAsync( reader, sound, token ).ConfigureAwait( false );
		if ( archive == reader ) return source;
		await source.DisposeAsync().ConfigureAwait( false );
		return null;
	}

	internal async Task<VehicleAudioDecoder.TwinLoopSource> ReadSurfaceTwinLoopAsync( string role, string material, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var source = await VehicleAudioDecoder.OpenSurfaceTwinLoopAsync( reader, role, material, token ).ConfigureAwait( false );
		if ( archive == reader ) return source;
		if ( source is not null ) await source.DisposeAsync().ConfigureAwait( false );
		return null;
	}

	internal async Task<SurfaceSkidPcm> ReadSurfaceSkidAsync( string material, bool exactMaterial, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var voice = await SurfaceSkidPcm.OpenAsync( reader, material, new Random(), token, exactMaterial ).ConfigureAwait( false );
		if ( archive == reader ) return voice;
		if ( voice is not null ) await voice.DisposeAsync().ConfigureAwait( false );
		return null;
	}

	internal async Task<(AwcCueVoice Voice, float Gain, float Pitch)> ReadHornPcmAsync( string cue, CancellationToken token, uint variantSeed )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return default;
		try
		{
			var voice = await VehicleAudioDecoder.OpenHornVoiceAsync( reader, cue, token, variantSeed ).ConfigureAwait( false );
			if ( archive == reader ) return (voice, 1f, 1f);
			if ( voice is not null ) await voice.DisposeAsync().ConfigureAwait( false );
		}
		catch ( Exception error ) when ( error is not OperationCanceledException || !token.IsCancellationRequested )
		{
			Log.Warning( error, $"Could not open GTA horn {cue}." );
		}
		return default;
	}

	internal async Task<(AwcCueVoice Voice, float Gain, float Pitch)> ReadVehicleRecordingAsync(
		string model, string cue, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return default;
		try
		{
			var (voice, mix) = await VehicleAudioDecoder.OpenVehicleRecordingAsync( reader, $"{model}__{cue}", token: token ).ConfigureAwait( false );
			if ( archive == reader ) return (voice, MathF.Pow( 10f, mix.Volume / 2000f ), MathF.Pow( 2f, mix.Pitch / 1200f ));
			if ( voice is not null ) await voice.DisposeAsync().ConfigureAwait( false );
		}
		catch ( Exception error ) when ( error is not OperationCanceledException || !token.IsCancellationRequested )
		{
			Log.Warning( error, $"Could not open GTA vehicle audio {cue} for {model}." );
		}
		return default;
	}

	public async Task<(bool HasRelease, bool HasStartup)> FindEngineStartStagesAsync( string model )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return default;
		try
		{
			var stages = await Task.Run( () => reader.FindEngineStartStages( model ) ).ConfigureAwait( false );
			return archive == reader ? stages : default;
		}
		catch ( ObjectDisposedException ) when ( archive != reader ) { return default; }
	}

	internal async Task<VehicleAudioDecoder.CueLayer[]> ReadVehicleCueLayersAsync( string model, string cue, CancellationToken token )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return default;
		try
		{
			var layers = cue == "default_horn"
				? await VehicleAudioDecoder.OpenLayeredDefaultHornAsync( reader, model, token ).ConfigureAwait( false )
				: await VehicleAudioDecoder.OpenVehicleCueLayersAsync( reader, model, cue, token ).ConfigureAwait( false );
			if ( archive == reader ) return layers;
			foreach ( var layer in layers ) await layer.DisposeAsync().ConfigureAwait( false );
			return null;
		}
		catch ( Exception error ) when ( error is not OperationCanceledException || !token.IsCancellationRequested )
		{
			Log.Warning( error, $"Could not load GTA vehicle cue {cue} for {model}." );
			return default;
		}
	}

	internal async Task<SoundEvent> LoadVehicleMarineCueAsync( string name, string path )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var wave = await VehicleAudioDecoder.ReadBikeCueAsync( reader, directory, name, marine: true );
		if ( wave is null ) return null;
		await GameTask.MainThread();
		var options = new SoundFile.LoadOptions { Loop = name.EndsWith( "_loop", StringComparison.Ordinal ) };
		return new SoundEvent { Sounds = [SoundFile.FromWav( $"{path}/sample.vsnd", wave, options )] };
	}

	internal async Task<SoundEvent> LoadVehicleBikeCueAsync( string name, string path )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		if ( name.EndsWith( "__backfire", StringComparison.Ordinal ) || name.EndsWith( "__limiter_pop", StringComparison.Ordinal ) )
		{
			var (waves, weights, silenceWeight) = await VehicleAudioDecoder.ReadRoadPopVariationsAsync( reader, directory, name );
			if ( waves.Length > 0 || silenceWeight > 0 )
			{
				await GameTask.MainThread();
				if ( archive != reader ) return null;
				return new SoundEvent
				{
					Sounds = waves.Select( (waveBytes, index) => SoundFile.FromWav( $"{path}/variation_{index}.vsnd", waveBytes ) ).ToList(),
#if !GTAV_STOCK_ENGINE
					MountedSoundWeights = weights,
					MountedSilenceWeight = silenceWeight
#endif
				};
			}
		}
		var (wave, mix) = await VehicleAudioDecoder.ReadBikeCueRecordingAsync( reader, directory, name );
		if ( wave is null && name.EndsWith( "__coast", StringComparison.Ordinal ) )
			wave = VehicleAudioDecoder.MakeFreewheelLoop();
		await GameTask.MainThread();
		if ( archive != reader ) return null;
		if ( wave is null ) return new SoundEvent { Sounds = [] };
		bool loop = name.Contains( "__surface_", StringComparison.Ordinal )
			|| name.EndsWith( "__chain" ) || name.EndsWith( "__coast" ) || name.EndsWith( "__road" )
			|| name.EndsWith( "__wind" ) || name.EndsWith( "__siren" );
		int shiftSeparator = name.IndexOf( "__", StringComparison.Ordinal );
		float gain = shiftSeparator > 0 && name.AsSpan( shiftSeparator + 2 ).StartsWith( "shift_", StringComparison.Ordinal )
			? reader.GetGearChangeGain( name[..shiftSeparator] ) : MathF.Pow( 10f, mix.Volume / 2000f );
		return new SoundEvent
		{
			Sounds = [SoundFile.FromWav( $"{path}/sample.vsnd", wave, new SoundFile.LoadOptions { Loop = loop } )],
			Volume = gain,
			Pitch = MathF.Pow( 2f, mix.Pitch / 1200f )
		};
	}

	internal async Task<object> LoadWeaponSampleAsync( uint cue, int layerIndex, string path )
	{
		if ( archive is not { } reader || Application.IsHeadless ) return null;
		var (waves, weights, silenceWeight, mix) = await VehicleAudioDecoder.ReadWeaponLayerAsync( reader, directory, cue, layerIndex );
		if ( waves.Length == 0 ) return null;
		await GameTask.MainThread();
		if ( archive != reader ) return null;
		return new SoundEvent
		{
			Sounds = waves.Select( ( wave, index ) => SoundFile.FromWav( $"{path}/{index}.vsnd", wave ) ).ToList(),
#if !GTAV_STOCK_ENGINE
			MountedSoundWeights = weights,
			MountedSilenceWeight = silenceWeight,
			MountedSoundMix = mix
#endif
		};
	}

	internal Task<byte[][]> ReadVehicleEngineAsync( string model )
	{
		var reader = archive;
		return reader is null ? Task.FromResult<byte[][]>( null ) : VehicleAudioDecoder.ReadEngineAsync( reader, directory, model );
	}

	internal Task<ManagedReader.GranularEngineMixer> ReadGranularAudioAsync( string model )
	{
		var reader = archive;
		return reader is null ? Task.FromResult<ManagedReader.GranularEngineMixer>( null )
			: LoadGranularAudioAsync( reader, model );
	}

	async Task<ManagedReader.GranularEngineMixer> LoadGranularAudioAsync( MountArchive reader, string model )
	{
		try
		{
			return await VehicleAudioDecoder.ReadGranularAsync( reader, model );
		}
		catch ( Exception exception )
		{
			Log.Warning( exception, $"Could not load granular engine audio for {model}." );
			return null;
		}
	}
	internal Task<ManagedReader.VehicleHandling> ReadVehicleHandlingAsync( string model )
		=> archive is { } reader ? Task.Run( () => reader.ReadVehicleHandling( model ) ) : Task.FromResult<ManagedReader.VehicleHandling>( null );

	internal Task<MountedVehicleOptions.Option[]> ReadVehicleOptionsAsync( string model )
	{
		var reader = archive;
		return reader is null ? Task.FromResult( Array.Empty<MountedVehicleOptions.Option>() )
			: Task.Run( () => reader.ReadVehicleOptions( model ) );
	}

	internal bool UsesFactoryPaint( string model ) => archive.VehicleArchetypes.FindFragment( $"fragments/{model}" )?.UsesFactoryPaint == true;
	internal bool HasVehicleLivery( string model ) => archive.VehicleArchetypes.FindFragment( $"fragments/{model}" )?.HasFlag( "FLAG_HAS_LIVERY" ) == true;
	internal ManagedReader.VehicleAppearance ReadVehicleAppearance() => archive.ReadVehicleAppearance();
	internal Transform? ReadWeaponAttachmentFrame( string path, string name )
		=> GetByPath( path ) is AssetLoader loader ? archive?.ReadAttachmentFrame( loader.SourceEntry, name ) : null;
	internal Vector3? ReadScopeLensCenter( string path )
		=> GetByPath( path ) is AssetLoader loader ? archive?.ReadScopeLensCenter( loader.SourceEntry ) : null;
	internal Vector3? ReadFrontSight( string path, bool separateSight )
		=> GetByPath( path ) is AssetLoader loader ? archive?.ReadFrontSight( loader.SourceEntry, separateSight ) : null;

	internal bool HasWeaponAmmo( string name ) => archive?.WeaponAmmo.ContainsKey( name ) == true;
	internal VehicleAudioCatalog.WeaponAudioLayer[] FindWeaponFireLayers( uint audioId, bool suppressed, bool player )
		=> archive?.FindWeaponFireLayers( audioId, suppressed, player ) ?? [];
	internal VehicleAudioCatalog.WeaponFireRetrigger? FindWeaponFireRetrigger( uint audioId, bool suppressed, bool player, bool automatic = false )
		=> archive?.FindWeaponFireRetrigger( audioId, suppressed, player, automatic );
	internal bool IsTracerAmmo( string name ) =>
		archive?.WeaponAmmo.TryGetValue( name, out var ammo ) == true && ammo.SpecialType == "Tracer";
	internal ManagedReader.WeaponDefinitions.ProjectileTuning ReadWeaponProjectile( string weaponId, string model )
	{
		if ( archive is not { } reader ||
			reader.FindWeaponDefinition( "WEAPON_" + weaponId, model )?.Combat.Ammo is not { Length: > 0 } ammo )
			return default;
		return reader.WeaponAmmo.TryGetValue( ammo, out var definition ) ? definition.Projectile : default;
	}
	internal byte[] ReadWeaponParticleTexture( string effect, string texture ) => archive?.ReadWeaponParticleTexture( effect, texture );
	internal ManagedReader.WeaponMeleeActions.HitDamage? FindWeaponMeleeDamage( string model, string weaponId, string action ) =>
		archive?.FindWeaponMeleeDamage( model, weaponId, action );

	internal ManagedReader.WeaponMeleeActions.TargetRange? FindMeleeTargetRange( string action ) => archive?.FindMeleeTargetRange( action );
	internal ManagedReader.WeaponMeleeActions.EntrySelection? FindMeleeEntrySelection( string action, bool npc = false ) =>
		archive?.FindMeleeEntrySelection( action, npc );

	internal ManagedReader.WeaponMeleeActions.EntryTargetConditions FindMeleeEntryTargetConditions( string action ) =>
		archive?.FindMeleeEntryTargetConditions( action ) ?? default;
	internal IEnumerable<ManagedReader.ManagedArchive.MeleeComboStep> ReadWeaponMeleeCombo( string model, string weaponId )
		=> archive?.ReadWeaponMeleeCombo( model, weaponId ) ?? [];
	internal ManagedReader.WeaponDefinitions.Definition? FindWeaponDefinition( string name, string model ) => archive?.FindWeaponDefinition( name, model );
	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponPumpAudio( string model, string weaponId, bool firstPerson )
		=> archive?.ReadWeaponPumpAudio( model, weaponId, firstPerson ) ?? [];

	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponReloadAudio( string model, string weaponId, string magazineComponent, bool firstPerson )
		=> archive?.ReadWeaponReloadAudio( model, weaponId, magazineComponent, firstPerson ) ?? [];
	internal IEnumerable<(string Sequence, float Phase, VehicleAudioCatalog.WeaponAudioLayer Layer)> ReadWeaponDrawAudio( string model, string weaponId )
		=> archive?.ReadWeaponDrawAudio( model, weaponId ) ?? [];
	internal IEnumerable<(string Sequence, float Release, float Create)> ReadWeaponMagazineVisibility( string model, string weaponId, string magazineComponent, bool firstPerson )
		=> archive?.ReadWeaponMagazineVisibility( model, weaponId, magazineComponent, firstPerson ) ?? [];
	internal float? FindSharedMagazineReloadDuration( string model, string weaponId, string magazineComponent, float animationRate, bool cover )
		=> archive?.FindSharedMagazineReloadDuration( model, weaponId, magazineComponent, animationRate, cover );
	internal (float Intro, float Loop, float Exit, float EmptyExit)? FindIncrementalReloadDurations(
		string model, string weaponId, string magazineComponent, float animationRate )
		=> archive?.FindIncrementalReloadDurations( model, weaponId, magazineComponent, animationRate );
	internal bool HasWeaponAnimationSet( string model, string weaponId )
	{
		var (fire, reload) = archive?.FindWeaponAnimations( model, weaponId ) ?? default;
		return !string.IsNullOrEmpty( fire ) || !string.IsNullOrEmpty( reload );
	}
	internal bool NeedsWeaponAnimationVariant( string model, string weaponId ) =>
		archive?.NeedsWeaponAnimationVariant( model, weaponId ) == true;
	internal Task<ManagedArchive.BikeRiderPose> ReadBikeRiderPoseAsync( string dictionary )
	{
		var reader = archive;
		return Task.Run( () => reader?.ReadBikeRiderPose( dictionary ) );
	}
	internal Task<WorldCatalog> GetWorldCatalog( MountArchive reader, GtaWorldMapMode mode ) => mode == GtaWorldMapMode.Story
		? storyWorldCatalog ??= Task.Run( () => WorldCatalog.Read( reader, mode ) )
		: worldCatalog ??= Task.Run( () => WorldCatalog.Read( reader ) );

	IGtaWorldSession IGtaWorldSource.StartStreaming( GameObject root ) => new WorldSession( this, archive, root );
	float? IGtaWorldSource.GetWeatherRain( string preset )
		=> weatherRain?.TryGetValue( preset, out float rain ) == true ? rain : null;

	internal IReadOnlyList<ArchetypeExtension> GetExtensions( Entry entry ) => archive.GetExtensions( entry.File, entry.Member );
	internal uint GetArchetypeFlags( uint hash ) => archive.GetArchetypeFlags( hash );
	internal BBox GetArchetypeBounds( uint hash ) => archive.GetArchetypeBounds( hash );

	internal BinaryReader ReadObjectCollision( Entry entry ) => archive.Read( -6, entry.File, entry.Member, entry.Name );

	internal TextureRequests Textures { get; private set; }
	internal StreamingIdleBudget IdleBudget { get; } = new();

	internal BinaryReader Read( Entry entry ) => archive.Read( entry );
	internal PreparedModelData ReadModel( Entry entry, bool highDetail = false, bool visualOnly = false ) => archive.ReadModel( entry, highDetail, visualOnly );
	internal void ReadTrevor( Kind kind, TrevorGarment garment, int variant, Action<ManagedReader.FragmentPose.BoneBinding[]> addSkeleton, Action<ManagedReader.DrawableAsset, ManagedReader.CitizenBoneMap, byte[], Func<string, byte[]>> addPart,
		Action<ManagedReader.FragmentPose.BoneBinding[], string, ManagedReader.AnimationDictionary.Segment, ManagedReader.AnimationFrames.Animation> addAnimation, string weaponModel, string weaponId, string magazineComponent )
		=> archive.ReadTrevor( kind, garment, variant, addSkeleton, addPart, addAnimation, weaponModel, weaponId, magazineComponent );
	internal void StartDictionaryModels( DictionaryModelRead request )
	{
		var reader = archive;
		if ( reader is not null )
		{
			_ = Task.Run( () => reader.ReadDictionaryModels( request ) );
			return;
		}

		var error = new ObjectDisposedException( nameof(GtaMount) );
		while ( request.Take() is { } member ) member.Completion.TrySetException( error );
	}

	Texture flatNormal;
	internal Texture FlatNormal => flatNormal.IsValid() ? flatNormal :
		flatNormal = Material.Load( "materials/default/white.vmat" ).GetTexture( "g_tNormal" );

	internal readonly System.Collections.Concurrent.ConcurrentDictionary<AssetLoader.MaterialKey, WeakReference<Material>> SharedMaterials = new();
	readonly record struct DecalTextureTarget( WeakReference<Material> Material, bool Color, bool Lettering, bool Surface, string Parameter, bool PreviewOnly );
	readonly Dictionary<AssetLoader, List<DecalTextureTarget>> decalBindings = new();
	readonly HashSet<AssetLoader> roadDecalBindings = new();
	bool readingDecals;
	static readonly Sandbox.Diagnostics.ProfileScope DecalPublishScope = new( "GtaV.Decals.Publish" );
	static readonly Sandbox.Diagnostics.ProfileScope DecalLetteringUploadScope = new( "GtaV.Decals.UploadLettering" );
	static readonly Sandbox.Diagnostics.ProfileScope DecalTextureUploadScope = new( "GtaV.Decals.UploadTexture" );
	static readonly Sandbox.Diagnostics.ProfileScope DecalBindScope = new( "GtaV.Decals.BindMaterials" );
	static readonly Sandbox.Diagnostics.ProfileScope RoadDecalBindScope = new( "GtaV.Decals.BindRoadMaterials" );

	readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetLoader, WeakReference<Texture>> letteringMasks = new();

	static (int Width, int Height, byte[] Pixels) PrepareLetteringMask( ReadOnlySpan<byte> dds )
	{
#if GTAV_STOCK_ENGINE
		return default;
#else
		var mask = TextureLoader.DecodeDdsTopMipRgba( StreamMeasurements.ExpandAlphaDds( dds ) );
		for ( int offset = 0; offset < mask.Pixels.Length; offset += 4 )
		{
			mask.Pixels[offset + 3] = (byte)Math.Clamp( (mask.Pixels[offset] - 124) * 32, 0, 255 );
			mask.Pixels[offset] = mask.Pixels[offset + 1] = mask.Pixels[offset + 2] = 255;
		}
		return mask;
#endif
	}

	static Texture CreateLetteringMask( (int Width, int Height, byte[] Pixels) mask ) =>
		Texture.Create( mask.Width, mask.Height ).WithData( mask.Pixels ).WithMips().Finish();

	Texture FindLetteringMask( AssetLoader asset ) =>
		letteringMasks.TryGetValue( asset, out var cached ) && cached.TryGetTarget( out var mask ) && mask.IsValid() ? mask : null;

	bool NeedsDecalRead( AssetLoader asset, List<DecalTextureTarget> users ) =>
		users.Any( target => (target.Lettering ? FindLetteringMask( asset ) is null : target.PreviewOnly ? !asset.HasStreamingTexture : !asset.TextureReady)
			&& target.Material.TryGetTarget( out var material ) && material.IsValid() );

	internal bool IsBindingTexture( AssetLoader asset ) => decalBindings.ContainsKey( asset );

	readonly record struct DeferredDecal( AssetLoader Texture, byte[] Embedded, string Path, bool Color, bool Lettering );
	sealed class DeferredDecals : List<DeferredDecal>
	{
		internal bool PreviewRequested;
		internal bool RoadPreviewRequested;
	}
	readonly System.Runtime.CompilerServices.ConditionalWeakTable<Material, DeferredDecals> deferredDecals = new();

	internal void DeferDecal( AssetLoader asset, Material material, bool color, bool lettering )
		=> deferredDecals.GetOrCreateValue( material ).Add( new( asset, null, null, color, lettering ) );

	internal void DeferEmbeddedDecal( byte[] embedded, string path, Material material, bool color, bool lettering )
		=> deferredDecals.GetOrCreateValue( material ).Add( new( null, embedded, path, color, lettering ) );

	internal bool HasDeferredDecals( Material material ) => deferredDecals.TryGetValue( material, out _ );

	internal void RequestDecals( Material material, bool previewOnly, bool roadPriority = false )
	{
		if ( !deferredDecals.TryGetValue( material, out var requests ) ) return;
		if ( previewOnly && requests.PreviewRequested && (!roadPriority || requests.RoadPreviewRequested) ) return;
		requests.PreviewRequested = true;
		requests.RoadPreviewRequested |= roadPriority;
		if ( !previewOnly ) deferredDecals.Remove( material );
		foreach ( var (asset, embedded, path, color, lettering) in requests )
		{
			if ( previewOnly && lettering && !roadPriority ) continue;
			if ( asset is not null ) BindTexture( asset, material, color, lettering, previewOnly: previewOnly, roadPriority: roadPriority );
			else BindEmbeddedTexture( embedded, path, material, color ? "g_tColor" : "g_tNormal",
				lettering ? null : color ? "g_flColorReady" : "g_flHasNormal", lettering, previewOnly );
		}
	}

	internal void BindTexture( AssetLoader asset, Material material, bool color, bool lettering = false, bool surface = false, string parameter = null, bool previewOnly = false, bool roadPriority = false )
	{
#if GTAV_STOCK_ENGINE
		lettering = false;
#endif
		if ( lettering && !MountRendering.ShouldDeferFrameOutput && FindLetteringMask( asset ) is { } mask )
		{
			using var profile = DecalPublishScope.Start();
			using var binding = DecalBindScope.Start();
			using var roadBinding = roadPriority ? RoadDecalBindScope.Start() : default;
			material.Set( "g_tColor", mask );
			return;
		}
		if ( !decalBindings.TryGetValue( asset, out var targets ) )
			decalBindings.Add( asset, targets = new() );
		targets.Add( new( new( material ), color, lettering, surface, parameter, previewOnly ) );
		if ( roadPriority ) roadDecalBindings.Add( asset );
		if ( !readingDecals ) _ = ReadDecalTextures( archive );
	}

	static async Task NextDecalFrame()
	{
		var frame = Application.FrameCount;
		do { await GameTask.Yield(); }
		while ( frame == Application.FrameCount );
	}

	internal static async Task WaitForRenderOutputAsync()
	{
		while ( MountRendering.ShouldDeferFrameOutput )
			await NextDecalFrame();
	}

	async Task ReadDecalTextures( MountArchive reader )
	{
		readingDecals = true;
		var batch = new Queue<(AssetLoader Asset, Task<BinaryReader> Read)>();
		var demand = new Queue<AssetLoader>();
		try
		{
			while ( reader == archive && decalBindings.Count > 0 )
			{
				await NextDecalFrame();
				if ( reader != archive ) return;
				var road = roadDecalBindings.FirstOrDefault();
				var first = road is not null ? new KeyValuePair<AssetLoader, List<DecalTextureTarget>>( road, decalBindings[road] ) : decalBindings.First();
				bool firstNeedsRead = NeedsDecalRead( first.Key, first.Value );
				if ( road is not null && firstNeedsRead && !batch.Any( read => read.Asset == road ) )
				demand.Enqueue( road );
				else if ( road is null && batch.Count == 0 && firstNeedsRead )
				{
					foreach ( var (candidate, users) in decalBindings.Take( 16 ) )
						if ( NeedsDecalRead( candidate, users ) )
							demand.Enqueue( candidate );
				}
				if ( demand.Count > 0 )
				{
					Textures.ReadMany( demand, batch, includeLoaded: true, roadPriority: road is not null );
					demand.Clear();
				}
				var hasRead = batch.Count != 0 && (road is null || firstNeedsRead || batch.Any( read => read.Asset == road ));
				(AssetLoader Asset, Task<BinaryReader> Read) item = default;
				if ( hasRead )
				{
					if ( !batch.Peek().Read.IsCompleted )
					{
						await Task.WhenAny( batch.Select( entry => entry.Read ) );
						await GameTask.MainThread();
						if ( reader != archive ) return;
					}

					var nextAsset = batch.FirstOrDefault( read => read.Read.IsCompleted && roadDecalBindings.Contains( read.Asset ) ).Asset;
					for ( int remaining = batch.Count; remaining > 0; remaining-- )
					{
						var next = batch.Dequeue();
						if ( item.Read is null && next.Read.IsCompleted && (nextAsset is null || next.Asset == nextAsset) ) item = next;
						else batch.Enqueue( next );
					}
				}
				var asset = hasRead ? item.Asset : first.Key;
				bool needsAnotherPass = false;
				try
				{
					using var data = hasRead ? await item.Read : null;
					await GameTask.MainThread();
					if ( reader != archive ) return;
					var targets = decalBindings[asset];
					if ( targets.Any( t => t.Material.TryGetTarget( out var m ) && m.IsValid() ) )
					{
						using var extra = data is null && NeedsDecalRead( asset, targets ) ? await asset.ReadDetail() : null;
						await GameTask.MainThread();
						if ( reader != archive ) return;
						var packet = data ?? extra;
						Texture mask = FindLetteringMask( asset );
						(int Width, int Height, byte[] Pixels) converted = default;
						bool prepareLettering = packet is not null && mask is null
							&& targets.Any( t => t.Lettering && t.Material.TryGetTarget( out var m ) && m.IsValid() );
						if ( prepareLettering )
						{
							try
							{
								converted = await Task.Run( () => PrepareLetteringMask( StreamMeasurements.ReadDdsPacket( packet ) ) );
								await GameTask.MainThread();
								if ( reader != archive ) return;
							}
							catch ( Exception ex ) when ( ex is InvalidDataException or NotSupportedException or OverflowException )
							{
								await GameTask.MainThread();
								if ( reader != archive ) return;
								Log.Warning( $"GTA lettering texture {asset.Path}: {ex.Message}" );
							}
						}
						(int Width, int Height, ImageFormat Format, int MipCount, byte[] Pixels) preparedTexture = default;
						bool WantsTexture( DecalTextureTarget target ) => !target.Lettering &&
							target.Material.TryGetTarget( out var material ) && material.IsValid();
						if ( packet is not null && !asset.HasStreamingTexture && targets.Any( WantsTexture ) &&
							!targets.Any( t => !t.PreviewOnly && WantsTexture( t ) ) )
						{
							await WaitForRenderOutputAsync();
							if ( reader != archive ) return;
							if ( targets.Any( WantsTexture ) )
								asset.TryUploadPreview( packet, 128 );
						}
						bool prepareColor = packet is not null && !asset.TextureReady && targets.Any( t =>
							WantsTexture( t ) && (!t.PreviewOnly || !asset.HasStreamingTexture) );
						if ( prepareColor )
						{
							try
							{
#if GTAV_STOCK_ENGINE
								preparedTexture.Pixels = StreamMeasurements.ExpandAlphaDds( StreamMeasurements.ReadDdsPacket( packet ) ).ToArray();
#else
								preparedTexture = await Task.Run( () => TextureLoader.PrepareDds(
									StreamMeasurements.ExpandAlphaDds( StreamMeasurements.ReadDdsPacket( packet ) ) ) );
#endif
							}
							catch ( Exception ex ) when ( ex is InvalidDataException or NotSupportedException or OverflowException )
							{
								await GameTask.MainThread();
								if ( reader != archive ) return;
								Log.Warning( $"GTA decal texture {asset.Path}: {ex.Message}" );
							}
							await GameTask.MainThread();
							if ( reader != archive ) return;
						}

						while ( MountRendering.ShouldDeferFrameOutput )
						{
							await NextDecalFrame();
							if ( reader != archive ) return;
						}
						if ( !targets.Any( t => t.Material.TryGetTarget( out var m ) && m.IsValid() ) )
						{
							decalBindings.Remove( asset );
							roadDecalBindings.Remove( asset );
							continue;
						}
						if ( converted.Pixels is not null && targets.Any( t => t.Lettering && t.Material.TryGetTarget( out var m ) && m.IsValid() ) )
						{
							using ( DecalPublishScope.Start() )
							{
								using var upload = DecalLetteringUploadScope.Start();
								mask = CreateLetteringMask( converted );
								if ( mask.IsValid() ) letteringMasks.AddOrUpdate( asset, new( mask ) );
							}
							if ( preparedTexture.Pixels is not null )
							{
								do
								{
									await NextDecalFrame();
									if ( reader != archive ) return;
								} while ( MountRendering.ShouldDeferFrameOutput );
							}
						}
						Texture texture = null;
						var uploadStarted = 0L;
						if ( targets.Any( t => !t.Lettering && t.Material.TryGetTarget( out var m ) && m.IsValid() ) )
						{
							texture = asset.FullTexture;
							if ( texture is null && preparedTexture.Pixels is not null )
							{
								uploadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
								using var publish = DecalPublishScope.Start();
								using var upload = DecalTextureUploadScope.Start();
#if GTAV_STOCK_ENGINE
								texture = asset.UploadPreparedDds( preparedTexture.Pixels );
#else
								texture = asset.UploadPreparedTexture( preparedTexture.Width, preparedTexture.Height, preparedTexture.Format,
									preparedTexture.MipCount, preparedTexture.Pixels );
#endif
							}
						}
						if ( uploadStarted != 0 && System.Diagnostics.Stopwatch.GetElapsedTime( uploadStarted ).TotalMilliseconds >= 0.5 )
						{
							do
							{
								await NextDecalFrame();
								if ( reader != archive ) return;
							} while ( MountRendering.ShouldDeferFrameOutput );
						}
						using var profile = DecalPublishScope.Start();
						using var binding = DecalBindScope.Start();
						bool roadPriority = roadDecalBindings.Contains( asset );
						bool boundSurfaces = uploadStarted != 0 && texture.IsValid();
						if ( boundSurfaces ) asset.BindPreparedTexture( texture );
						foreach ( var (target, color, lettering, surface, parameter, previewOnly) in targets )
						{
							if ( !target.TryGetTarget( out var mat ) || !mat.IsValid() ) continue;
							if ( lettering )
							{
								if ( mask.IsValid() )
								{
									using var roadBinding = roadPriority ? RoadDecalBindScope.Start() : default;
									mat.Set( "g_tColor", mask );
								}
								continue;
							}
							var readyTexture = previewOnly ? asset.StreamingTexture : texture;
							if ( !readyTexture.IsValid() || (surface && boundSurfaces) ) continue;
							using var roadTextureBinding = roadPriority ? RoadDecalBindScope.Start() : default;
							mat.Set( parameter ?? (color ? "g_tColor" : "g_tNormal"), readyTexture );
							if ( !surface ) mat.Set( color ? "g_flColorReady" : "g_flHasNormal", 1f );
						}
						targets.RemoveAll( t => !t.Material.TryGetTarget( out var m ) || !m.IsValid()
							|| (t.Lettering ? mask.IsValid() || prepareLettering :
								(t.PreviewOnly ? asset.HasStreamingTexture : texture.IsValid()) || prepareColor) );
						needsAnotherPass = targets.Count > 0;
					}
				}
				catch ( Exception ex ) when ( reader == archive ) { Log.Warning( $"GTA decal texture {asset.Path}: {ex.Message}" ); }
				if ( reader == archive && !needsAnotherPass )
				{
					decalBindings.Remove( asset );
					roadDecalBindings.Remove( asset );
				}
			}
		}
		catch ( ObjectDisposedException ) when ( reader != archive ) { }
		finally
		{
			if ( reader == archive ) readingDecals = false;
			while ( batch.TryDequeue( out var unused ) )
			{
				try { (await unused.Read.ConfigureAwait( false )).Dispose(); }
				catch ( Exception ) when ( reader != archive ) { }
			}
		}
	}

	protected override void Shutdown()
	{
		ClearEmbeddedTextures();
		IdleBudget.Clear();
		decalBindings.Clear();
		roadDecalBindings.Clear();
		deferredDecals.Clear();
		letteringMasks.Clear();
		SharedMaterials.Clear();
		flatNormal = null;
		readingDecals = false;
		worldCatalog = storyWorldCatalog = null;
		weatherRain = null;
		Textures?.Dispose();
		System.Threading.Interlocked.Exchange( ref archive, null )?.Dispose();
		MapNames.Clear();
		archetypeNames.Clear();
		graphicsTextureNames.Clear();
		unlistedCatalog = null;
	}
}
