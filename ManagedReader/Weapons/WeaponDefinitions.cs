using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace GtaV.ManagedReader;

internal static class WeaponDefinitions
{
	internal readonly record struct Definition( string Name, string Model, string Group, string FireType, int ClipSize,
		float TimeBetweenShots, float ReloadTime, int Pellets, float Damage, string MagazineModel = null, Recoil? Accuracy = null,
		IReadOnlyDictionary<string, ReloadPair> ReloadClips = null, IReadOnlySet<string> MeleeTypes = null,
		SourceRecord Source = default, IReadOnlyList<AttachmentOption> Attachments = null,
		IReadOnlyDictionary<string, Magazine> Magazines = null, uint AudioId = 0, CombatTuning Combat = default, OpticTuning Optics = default,
		OpticComponent? DefaultOptic = null, IReadOnlyList<MountedComponent> DefaultMountedComponents = null,
		uint VehicleDataId = 0, EffectTuning Effects = default, IReadOnlyList<MountedComponent> OptionalGrips = null,
		IReadOnlyList<OpticComponent> OptionalOptics = null, IReadOnlyList<MountedComponent> OptionalLights = null,
		IReadOnlyList<MountedComponent> OptionalSuppressors = null, WeaponIdentity Identity = default, float ReloadAnimationRate = 1f,
		string TintSpecReference = null, TintSpecTable TintSpecs = null, HitDamageTuning HitDamage = default, IReadOnlyList<MountedComponent> OptionalBarrels = null,
		PickupAmmo? Pickup = null, IReadOnlyList<BodyVariant> OptionalBodyVariants = null,
		IReadOnlyList<MountedComponent> OptionalRailCovers = null );
	internal readonly record struct BodyVariant( string Id, string Model, int TintIndex, IReadOnlyDictionary<string, string> ComponentModels );
	internal readonly record struct PickupAmmo( string Ammo, int Amount );
	internal readonly record struct AmmoPickup( string Name, string Model, float Scale, PickupAmmo Award );
	internal readonly record struct MountedComponent( string Id, string Model, string WeaponBone, string ComponentBone,
		float? AccuracyModifier = null, WeaponLight? Light = null, string MuzzleBone = null, string MuzzleEffect = null, ComponentFalloff? Falloff = null, bool ApplyWeaponTint = false );
	internal readonly record struct ComponentFalloff( float RangeMultiplier, float DamageMultiplier );
	internal readonly record struct WeaponLight( string EmitterBone, LightBeam Main, LightBeam Secondary, float? AimDistance,
		float? CoronaIntensity, float? CoronaSize );
	internal readonly record struct LightBeam( uint Color, float Intensity, float Range, float InnerAngle, float OuterAngle );
	internal readonly record struct OpticComponent( string Id, string Model, string WeaponBone, string ComponentBone, uint Camera, uint Reticle,
		float? MinimumFov, float? MaximumFov );
	internal readonly record struct OpticTuning( float? ScopeFov, float? AttachmentFov,
		System.Numerics.Vector3? ScopeOffset, System.Numerics.Vector3? ScopeRotation,
		System.Numerics.Vector3? AttachmentOffset, System.Numerics.Vector3? AttachmentRotation );
	internal readonly record struct AmmoDefinition( string Name, int Capacity, ProjectileTuning Projectile = default, string SpecialType = null, int? NetworkCapacity = null );
	internal readonly record struct ProjectileTuning( float? LaunchSpeed, float? LifeTime, float? GravityFactor,
		float? SeparationTime, float? HomingDelay, float? PitchChangeRate, float? YawChangeRate, bool HasFuse,
		float? ImpactDamage, bool? AlignWithTrajectory, BlastTuning? Blast, IReadOnlyDictionary<string, BlastTuning> VehicleBlasts );
	internal readonly record struct BlastTuning( float Radius, float CentreDamage, float EdgeDamage );
	internal sealed record Catalog( Dictionary<string, Definition> Weapons, Dictionary<string, AmmoDefinition> Ammunition,
		Dictionary<string, Definition> VehicleWeapons, Dictionary<string, MetadataIdentity> AmmoRecords,
		Dictionary<string, MetadataIdentity> ComponentRecords, IReadOnlyList<AmmoPickup> AmmoPickups );
	internal readonly record struct WeaponIdentity( string Slot, string DamageType, string Flags );
	internal readonly record struct MetadataIdentity( string Type, SourceRecord Source );
	internal sealed record TintSpecTable( string Name, SourceRecord Source, IReadOnlyList<TintSpec?> Rows );
	internal readonly record struct TintSpec( float Fresnel, float FalloffMultiplier, float IntensityMultiplier,
		float SecondaryFactor, float SecondaryIntensity, uint SecondaryRgb );
	internal readonly record struct Magazine( string Model, IReadOnlyDictionary<string, ReloadPair> ReloadClips, int Capacity, string AmmoOverride,
		string TracerEffect, int TracerSpacing, int TracerForceLast );
	internal readonly record struct CombatTuning( float? Range, float? FalloffStart, float? FalloffEnd,
		float? FalloffModifier, string Ammo, bool? Automatic, bool SuppressDryFireAnimation, float? BulletSpeed );
	internal readonly record struct HeadshotTuning( float? RecoilLimit, float? MinDistance, float? MaxDistance, float? DamageMultiplier );
	internal readonly record struct HitDamageTuning( HeadshotTuning Player, HeadshotTuning AI, float? LimbMultiplier,
		float? NetworkLimbMultiplier, float? LightArmourMultiplier, float? NetworkPlayerMultiplier, float? NetworkPedMultiplier,
		float? NetworkHeadshotPlayerMultiplier, float? VehicleHeadshotDamageTime );
	internal readonly record struct EffectTuning( string Flash, string FirstPersonFlash, string Shell, string FirstPersonShell,
		string Tracer, float? FlashScale, float? TracerChanceSp, float? TracerChanceMp, float? FlashChanceSp, float? FlashChanceMp );
	internal readonly record struct SourceRecord( string Archive, string Member, int Rank );
	internal readonly record struct AttachmentOption( string Bone, string Component, bool IsDefault );
	internal readonly record struct ReloadPair( string Ped, string Weapon );
	internal readonly record struct Recoil( float AccuracySpread, float RecoilAccuracyMax, float RecoilErrorTime,
		float RecoilRecoveryRate, float BatchSpread, bool ResponsiveRecovery, float? ShakeAmplitude, float ShakeInterval, float? AccurateModeModifier,
		float? RunAndGunModifier, float? RunAndGunMinimum );
	internal readonly record struct AnimationSet( string Fire, string Reload, string Injured = null, string Cover = null, string Draw = null,
		string FromIdle = null, string FromScope = null );

	internal static Dictionary<string, AnimationSet> ReadAnimationSets( ArchiveIndex index, ArchiveContent content, string setName = "Default" )
	{
		var profiles = new Dictionary<uint, Dictionary<string, AnimationSet>>();
		var fallbacks = new Dictionary<uint, uint>();
		var result = new Dictionary<string, AnimationSet>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in ActiveMetadata( index ).Where( file => file.Stem == "weaponanimations" ) )
		{
			var sets = ReadXml( content, file )?.Element( "WeaponAnimationsSets" );
			foreach ( var set in sets?.Elements( "Item" ) ?? [] )
			{
				uint profileId = WeaponClipSets.Id( (string)set.Attribute( "key" ) );
				if ( profileId == 0 ) continue;
				if ( !profiles.TryGetValue( profileId, out var entries ) )
					profiles[profileId] = entries = new( StringComparer.OrdinalIgnoreCase );
				if ( set.Element( "Fallback" ) is { } fallback ) fallbacks[profileId] = WeaponClipSets.Id( (string)fallback );
				foreach ( var row in set.Elements( "WeaponAnimations" ).Elements( "Item" ) )
				{
					string id = (string)row.Attribute( "key" );
					if ( string.IsNullOrEmpty( id ) ) continue;
					string fire = (string)row.Element( "WeaponClipSetHash" );
					string reload = (string)row.Element( "WeaponClipSetStreamedHash" );
					string injured = (string)row.Element( "WeaponClipSetHashInjured" );
					string cover = (string)row.Element( "CoverWeaponClipSetHash" );
					entries[id] = new( ValidClipSet( fire ), ValidClipSet( reload ), ValidClipSet( injured ), ValidClipSet( cover ),
						ValidClipSet( (string)row.Element( "FPSTransitionFromUnholsterHash" ) ),
						ValidClipSet( (string)row.Element( "FPSTransitionFromIdleHash" ) ),
						ValidClipSet( (string)row.Element( "FPSTransitionFromScopeHash" ) ) );
				}
			}
		}
		var visited = new HashSet<uint>();
		for ( uint profileId = WeaponClipSets.Id( setName ); profileId != 0 && visited.Add( profileId );
			profileId = fallbacks.GetValueOrDefault( profileId ) )
		{
			if ( !profiles.TryGetValue( profileId, out var entries ) ) continue;
			foreach ( var (id, entry) in entries )
			{
				var current = result.GetValueOrDefault( id );
				result[id] = new( current.Fire ?? entry.Fire, current.Reload ?? entry.Reload,
					current.Injured ?? entry.Injured, current.Cover ?? entry.Cover, current.Draw ?? entry.Draw,
					current.FromIdle ?? entry.FromIdle, current.FromScope ?? entry.FromScope );
			}
		}
		return result;

		static string ValidClipSet( string name ) => WeaponClipSets.Id( name ) == 0 ? null : name;
	}

	internal static Catalog Read( ArchiveIndex index, ArchiveContent content )
	{
		var pickups = ReadPickupAmmo( index, content, out var ammoPickups );
		var blastRecords = ReadBlastTuning( index, content );
		var definitions = new Dictionary<string, Definition>( StringComparer.OrdinalIgnoreCase );
		var vehicleWeapons = new Dictionary<string, Definition>( StringComparer.OrdinalIgnoreCase );
		var ammunition = new Dictionary<string, AmmoDefinition>( StringComparer.OrdinalIgnoreCase );
		var ammoRecords = new Dictionary<string, MetadataIdentity>( StringComparer.OrdinalIgnoreCase );
		var componentRecords = new Dictionary<string, MetadataIdentity>( StringComparer.OrdinalIgnoreCase );
		var tintTables = new Dictionary<string, TintSpecTable>( StringComparer.OrdinalIgnoreCase );
		var opticComponents = new Dictionary<string, (string Model, string Bone, uint Camera, uint Reticle)>( StringComparer.OrdinalIgnoreCase );
		var rigidComponents = new Dictionary<string, MountedComponent>( StringComparer.OrdinalIgnoreCase );
		var bodyVariants = new Dictionary<string, BodyVariant>( StringComparer.OrdinalIgnoreCase );
		var magazineComponents = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var magazineCapacity = new Dictionary<string, (int Capacity, string Ammo, string Tracer, int Spacing, int ForceLast)>( StringComparer.OrdinalIgnoreCase );
		var magazineReloads = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var reloadDefinitions = new Dictionary<string, Dictionary<string, ReloadPair>>( StringComparer.OrdinalIgnoreCase );
		var defaultMagazines = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var scopeFovs = new Lazy<Dictionary<uint, WeaponScopeCameras.ZoomRange>>( () => WeaponScopeCameras.ReadZoomRanges( index, content ) );
		var candidates = ActiveMetadata( index, includeVehicleWeapons: true );
		foreach ( var file in candidates )
		{
			bool vehicleFile = IsVehicleMetadata( file );
			var root = ReadXml( content, file );
			var source = new SourceRecord( index.Archives[file.Archive].Path, $"{file.Directory}/{file.Stem}{file.Extension}", file.Rank );
			if ( file.Stem.StartsWith( "weaponcomponents", StringComparison.Ordinal ) )
			{
				foreach ( var row in root?.Descendants( "Item" ) ?? [] )
				{
					if ( (string)row.Element( "Name" ) is not { Length: > 0 } component ) continue;
					string type = (string)row.Attribute( "type" );
					if ( !string.IsNullOrEmpty( type ) ) componentRecords[component] = new( type, source );
					if ( type == "CWeaponComponentVariantModelInfo" )
					{
						if ( (string)row.Element( "Model" ) is { Length: > 0 } body &&
							(string)row.Element( "AttachBone" ) is null or "" &&
							(int?)row.Element( "TintIndexOverride" )?.Attribute( "value" ) is null or >= -1 and < 32 )
						{
							var replacements = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
							foreach ( var extra in row.Element( "ExtraComponents" )?.Elements( "Item" ) ?? [] )
							{
								if ( (string)extra.Element( "ComponentName" ) is { Length: > 0 } original &&
									(string)extra.Element( "ComponentModel" ) is { Length: > 0 } replacement )
									replacements[original] = replacement.ToLowerInvariant();
							}
							bodyVariants[component] = new( component, body.ToLowerInvariant(),
								(int?)row.Element( "TintIndexOverride" )?.Attribute( "value" ) ?? -1, replacements );
						}
						else
							bodyVariants.Remove( component );
					}
					if ( type == "CWeaponComponentScopeInfo" )
					{
						if ( (string)row.Element( "Model" ) is { Length: > 0 } scopeModel &&
							(string)row.Element( "AttachBone" ) is { Length: > 0 } scopeBone )
							opticComponents[component] = (scopeModel.ToLowerInvariant(), ResolveScopeBone( component, scopeBone ),
								WeaponClipSets.Id( (string)row.Element( "CameraHash" ) ),
								WeaponClipSets.Id( (string)row.Element( "ReticuleHash" ) ));
						else
							opticComponents.Remove( component );
					}
					else if ( type is "CWeaponComponentFlashLightInfo" or "CWeaponComponentSuppressorInfo" ||
						(type == "CWeaponComponentInfo" && (string)row.Element( "AttachBone" ) is "AAPBarrel" or "AAPGrip" or "AAPCover") )
					{
						if ( (string)row.Element( "Model" ) is { Length: > 0 } model &&
							(string)row.Element( "AttachBone" ) is { Length: > 0 } bone )
							rigidComponents[component] = new( component, model.ToLowerInvariant(), null, bone,
								ReadNonNegative( row.Element( "AccuracyModifier" ), "AccuracyModifier" ),
								type == "CWeaponComponentFlashLightInfo" ? ReadWeaponLight( row ) : null,
								(string)row.Element( "MuzzleBone" ), (string)row.Element( "FlashFx" ),
								ReadComponentFalloff( row.Element( "FallOffModifier" ) ),
								(bool?)row.Element( "ApplyWeaponTint" )?.Attribute( "value" ) == true );
						else
							rigidComponents.Remove( component );
					}
					else if ( type == "CWeaponComponentClipInfo" && (string)row.Element( "AttachBone" ) == "AAPClip" )
					{
						int.TryParse( (string)row.Element( "ClipSize" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out int capacity );
						magazineCapacity[component] = (capacity, (string)row.Element( "AmmoInfo" ), (string)row.Element( "TracerFx" ),
							(int?)row.Element( "TracerFxSpacing" )?.Attribute( "value" ) ?? -1,
							(int?)row.Element( "TracerFxForceLast" )?.Attribute( "value" ) ?? -1);
						if ( (string)row.Element( "Model" ) is { Length: > 0 } model )
							magazineComponents[component] = model.ToLowerInvariant();
						if ( (string)row.Element( "ReloadData" )?.Attribute( "ref" ) is { Length: > 0 } reference )
							magazineReloads[component] = reference;
						else
							magazineReloads.Remove( component );
					}
					else if ( type is "CWeaponComponentReloadData" or "CWeaponComponentReloadLoopedData" )
					{
						var pairs = new Dictionary<string, ReloadPair>( StringComparer.Ordinal );
						if ( type == "CWeaponComponentReloadData" )
						{
							AddPhase( pairs, row, "" );
						}
						else
						{
							var sections = row.Element( "Sections" )?.Elements( "Item" ).ToArray() ?? [];
							string[] phases = ["_in", "_loop", "_out"];
							for ( int i = 0; i < Math.Min( sections.Length, phases.Length ); i++ )
								AddPhase( pairs, sections[i], phases[i] );
						}
						reloadDefinitions[component] = pairs;
					}
				}
				continue;
			}
			if ( root?.Name.LocalName != "CWeaponInfoBlob" ) continue;
			foreach ( var row in root.Element( "TintSpecValues" )?.Elements( "Item" ) ?? [] )
			{
				if ( (string)row.Element( "Name" ) is not { Length: > 0 } name ) continue;
				var tints = row.Element( "Tints" )?.Elements( "Item" ).Select( ReadTintSpec ).ToArray();
				if ( tints is { Length: > 0 } )
					tintTables[name] = new( name, source, Array.AsReadOnly( tints ) );
			}
			foreach ( var row in root.Element( "Infos" )?.Descendants( "Item" ) ?? [] )
			{
				if ( (string)row.Element( "Name" ) is not { Length: > 0 } name ) continue;
				if ( name.StartsWith( "AMMO_", StringComparison.OrdinalIgnoreCase ) )
				{
					if ( (string)row.Attribute( "type" ) is { Length: > 0 } ammoType )
						ammoRecords[name] = new( ammoType, source );
					if ( vehicleFile ) continue;
					var flags = ((string)row.Element( "AmmoFlags" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
					var projectileFlags = ((string)row.Element( "ProjectileFlags" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
					if ( flags?.Contains( "InfiniteAmmo", StringComparer.Ordinal ) != true &&
						int.TryParse( (string)row.Element( "AmmoMax" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out int capacity ) && capacity > 0 )
						ammunition[name] = new( name, capacity, new( ReadNonNegative( row, "LaunchSpeed" ),
							ReadNonNegative( row, "LifeTime" ), ReadNonNegative( row, "GravityFactor" ),
							ReadNonNegative( row, "SeparationTime" ), ReadNonNegative( row, "TimeBeforeHoming" ),
							ReadNonNegative( row, "PitchChangeRate" ), ReadNonNegative( row, "YawChangeRate" ),
							flags?.Contains( "Fuse", StringComparer.Ordinal ) == true,
							projectileFlags?.Contains( "ApplyDamageOnImpact", StringComparer.Ordinal ) == true ? ReadNonNegative( row, "Damage" ) : null,
							projectileFlags?.Contains( "AlignWithTrajectory", StringComparer.Ordinal ),
							FindBlast( row.Element( "Explosion" ), "Default", blastRecords ),
							ReadVehicleBlasts( row.Element( "Explosion" ), blastRecords ) ), (string)row.Element( "AmmoSpecialType" ),
							int.TryParse( (string)row.Element( "AmmoMaxMP" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out int networkCapacity ) &&
								networkCapacity > 0 ? networkCapacity : null );
					else if ( row.Element( "AmmoMax" ) is not null )
						ammunition.Remove( name );
					continue;
				}
				if ( (string)row.Attribute( "type" ) != "CWeaponInfo" ) continue;
				int.TryParse( (string)row.Element( "ClipSize" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out int clipSize );
				float.TryParse( (string)row.Element( "TimeBetweenShots" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out float interval );
				float.TryParse( (string)row.Element( "ReloadTimeSP" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out float reloadTime );
				int.TryParse( (string)row.Element( "BulletsInBatch" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out int pellets );
				float.TryParse( (string)row.Element( "Damage" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out float damage );
				var attachments = ReadAttachments( row );
				var definition = new Definition( name, (string)row.Element( "Model" ), (string)row.Element( "Group" ),
					(string)row.Element( "FireType" ), clipSize, interval, reloadTime, pellets, damage, Accuracy: ReadRecoil( row ),
					MeleeTypes: ReadMeleeTypes( row ),
					Source: source,
					Attachments: attachments, AudioId: WeaponClipSets.Id( (string)row.Element( "Audio" ) ),
					Combat: ReadCombatTuning( row ), Optics: ReadOpticTuning( row ), HitDamage: ReadHitDamageTuning( row ),
					VehicleDataId: WeaponClipSets.Id( (string)row.Element( "VehicleWeaponHash" ) ),
					Effects: ReadEffectTuning( row.Element( "Fx" ) ),
					Identity: new( (string)row.Element( "Slot" ), (string)row.Element( "DamageType" ),
						string.Join( ' ', ((string)row.Element( "WeaponFlags" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) ?? [] ) ),
					ReloadAnimationRate: ReadNonNegative( row, "AnimReloadRate" ) is > 0f and { } reloadRate ? reloadRate : 1f,
					TintSpecReference: (string)row.Element( "TintSpecValues" )?.Attribute( "ref" ),
					Pickup: pickups.TryGetValue( name, out var pickup ) ? pickup : null );
				if ( name.StartsWith( "VEHICLE_WEAPON_", StringComparison.OrdinalIgnoreCase ) )
					vehicleWeapons[name] = definition;
				if ( vehicleFile ) continue;
				definitions[name] = definition;
				var clip = attachments.FirstOrDefault( option => option.Bone == "WAPClip" && option.IsDefault );
				if ( clip.Component is { Length: > 0 } defaultMagazine ) defaultMagazines[name] = defaultMagazine;
				else defaultMagazines.Remove( name );
			}
		}
		foreach ( var name in definitions.Keys.ToArray() )
		{
			var definition = definitions[name];
			if ( definition.TintSpecReference is { } tint && tintTables.TryGetValue( tint, out var tintTable ) )
				definition = definition with { TintSpecs = tintTable };
			var magazines = new Dictionary<string, Magazine>( StringComparer.OrdinalIgnoreCase );
			foreach ( var option in definition.Attachments )
			{
				if ( option.Bone != "WAPClip" ) continue;
				magazineComponents.TryGetValue( option.Component, out var model );
				Dictionary<string, ReloadPair> pairs = null;
				if ( magazineReloads.TryGetValue( option.Component, out var reload ) )
					reloadDefinitions.TryGetValue( reload, out pairs );
				if ( model is not null || pairs is not null )
				{
					var tuning = magazineCapacity.GetValueOrDefault( option.Component );
					magazines[option.Component] = new( model, pairs, tuning.Capacity, tuning.Ammo, tuning.Tracer, tuning.Spacing, tuning.ForceLast );
				}
			}

			var defaultOptic = definition.Attachments.FirstOrDefault( option => option.IsDefault &&
				option.Bone.StartsWith( "WAPScop", StringComparison.OrdinalIgnoreCase ) && opticComponents.ContainsKey( option.Component ) );
			if ( defaultOptic.Component is not null && opticComponents.TryGetValue( defaultOptic.Component, out var scope ) )
			{
				WeaponScopeCameras.ZoomRange? zoom = scopeFovs.Value.TryGetValue( scope.Camera, out var range ) ? range : null;
				definition = definition with { DefaultOptic = new( defaultOptic.Component, scope.Model, defaultOptic.Bone, scope.Bone,
					scope.Camera, scope.Reticle, zoom?.Minimum, zoom?.Maximum ) };
			}
			var defaultMountedComponents = new List<MountedComponent>();
			var optionalGrips = new List<MountedComponent>();
			var optionalOptics = new List<OpticComponent>();
			var optionalLights = new List<MountedComponent>();
			var optionalSuppressors = new List<MountedComponent>();
			var optionalBarrels = new List<MountedComponent>();
			var optionalRailCovers = new List<MountedComponent>();
			foreach ( var option in definition.Attachments )
			{
				if ( !option.IsDefault )
				{
					if ( rigidComponents.TryGetValue( option.Component, out var optionalPart ) )
					{
						optionalPart = optionalPart with { WeaponBone = option.Bone };
						if ( optionalPart.ComponentBone == "AAPGrip" ) optionalGrips.Add( optionalPart );
						if ( optionalPart.ComponentBone == "AAPBarrel" ) optionalBarrels.Add( optionalPart );
						if ( optionalPart.ComponentBone == "AAPCover" ) optionalRailCovers.Add( optionalPart );
						if ( optionalPart.Light.HasValue ) optionalLights.Add( optionalPart );
						if ( optionalPart.MuzzleEffect == "muz_pistol_silencer" && !string.IsNullOrWhiteSpace( optionalPart.MuzzleBone ) )
							optionalSuppressors.Add( optionalPart );
					}
					if ( option.Bone.StartsWith( "WAPScop", StringComparison.OrdinalIgnoreCase ) &&
						opticComponents.TryGetValue( option.Component, out var optic ) )
					{
						WeaponScopeCameras.ZoomRange? zoom = scopeFovs.Value.TryGetValue( optic.Camera, out var range ) ? range : null;
						optionalOptics.Add( new( option.Component, optic.Model, option.Bone, optic.Bone, optic.Camera,
							optic.Reticle, zoom?.Minimum, zoom?.Maximum ) );
					}
					continue;
				}
				if ( opticComponents.TryGetValue( option.Component, out var part ) )
					defaultMountedComponents.Add( new( option.Component, part.Model, option.Bone, part.Bone ) );
				else if ( rigidComponents.TryGetValue( option.Component, out var rigid ) )
					defaultMountedComponents.Add( rigid with { WeaponBone = option.Bone } );
			}
			if ( defaultMountedComponents.Count > 0 )
				definition = definition with { DefaultMountedComponents = defaultMountedComponents.ToArray() };
			if ( optionalGrips.Count > 0 )
				definition = definition with { OptionalGrips = optionalGrips.ToArray() };
			if ( optionalOptics.Count > 0 )
				definition = definition with { OptionalOptics = optionalOptics.ToArray() };
			if ( optionalLights.Count > 0 )
				definition = definition with { OptionalLights = optionalLights.ToArray() };
			if ( optionalSuppressors.Count > 0 )
				definition = definition with { OptionalSuppressors = optionalSuppressors.ToArray() };
			if ( optionalBarrels.Count > 0 )
				definition = definition with { OptionalBarrels = optionalBarrels.ToArray() };
			if ( optionalRailCovers.Count > 0 )
				definition = definition with { OptionalRailCovers = optionalRailCovers.ToArray() };
			var optionalBodies = definition.Attachments.Where( option => !option.IsDefault && option.Bone == "gun_root" )
				.Select( option => bodyVariants.GetValueOrDefault( option.Component ) )
				.Where( variant => variant.Model is not null && !string.Equals( variant.Model, definition.Model, StringComparison.OrdinalIgnoreCase ) )
				.DistinctBy( variant => variant.Id ).ToArray();
			if ( optionalBodies.Length > 0 )
				definition = definition with { OptionalBodyVariants = optionalBodies };

			if ( magazines.Count > 0 )
				definition = definition with { Magazines = magazines };
			if ( defaultMagazines.TryGetValue( name, out var defaultComponent ) && magazines.TryGetValue( defaultComponent, out var magazine ) )
				definition = definition with
				{
					MagazineModel = magazine.Model,
					ReloadClips = magazine.ReloadClips
				};
			definitions[name] = definition;
		}
		foreach ( var name in vehicleWeapons.Keys.ToArray() )
		{
			var definition = vehicleWeapons[name];
			if ( definition.TintSpecReference is { } tint && tintTables.TryGetValue( tint, out var tintTable ) )
				vehicleWeapons[name] = definition with { TintSpecs = tintTable };
		}
		return new Catalog( definitions, ammunition, vehicleWeapons, ammoRecords, componentRecords, ammoPickups );

		static void AddPhase( Dictionary<string, ReloadPair> pairs, XElement row, string phase )
		{
			AddPair( pairs, row, "reload_aim" + phase, "AimReloadClipId" );
			AddPair( pairs, row, "reload_aim_empty" + phase, "AimReloadEmptyClipId" );
			AddPair( pairs, row, "reload_idle" + phase, "IdleReloadClipId" );
			AddPair( pairs, row, "reload_idle_empty" + phase, "IdleReloadEmptyClipId" );
			AddPair( pairs, row, "reload_cover_low_left" + phase, "LowLeftCoverReloadClipId" );
			AddPair( pairs, row, "reload_cover_low_right" + phase, "LowRightCoverReloadClipId" );
			AddPair( pairs, row, "reload_cover_low_empty" + phase, "LowCoverReloadEmptyClipId" );
		}

		static void AddPair( Dictionary<string, ReloadPair> pairs, XElement row, string action, string suffix )
		{
			string ped = (string)row.Element( "Ped" + suffix );
			string weapon = (string)row.Element( "Weapon" + suffix );
			if ( WeaponClipSets.Id( ped ) != 0 && WeaponClipSets.Id( weapon ) != 0 )
				pairs[action] = new( ped, weapon );
		}
	}

	static TintSpec? ReadTintSpec( XElement row )
	{
		string rgb = (string)row.Element( "Spec2Color" )?.Attribute( "value" );
		if ( rgb is null || !rgb.StartsWith( "0x", StringComparison.OrdinalIgnoreCase ) ||
			!uint.TryParse( rgb.AsSpan( 2 ), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint color ) ||
			color > 0x00ffffff ||
			ReadNonNegative( row, "SpecFresnel" ) is not { } fresnel ||
			ReadNonNegative( row, "SpecFalloffMult" ) is not { } falloff ||
			ReadNonNegative( row, "SpecIntMult" ) is not { } intensity ||
			ReadNonNegative( row, "Spec2Factor" ) is not { } secondaryFactor ||
			ReadNonNegative( row, "Spec2ColorInt" ) is not { } secondaryIntensity )
			return null;
		return new( fresnel, falloff, intensity, secondaryFactor, secondaryIntensity, color );
	}

	static string ResolveScopeBone( string component, string bone ) =>
		bone == "AAPScop" && component is ("COMPONENT_MILITARYRIFLE_SIGHT_01" or "COMPONENT_HEAVYRIFLE_SIGHT_01")
			? "AAPSight" : bone;

	static OpticTuning ReadOpticTuning( XElement weapon ) => new(
		ReadNonNegative( weapon, "FirstPersonScopeFov" ),
		ReadNonNegative( weapon, "FirstPersonScopeAttachmentFov" ),
		ReadVector( weapon.Element( "FirstPersonScopeOffset" ) ),
		ReadVector( weapon.Element( "FirstPersonScopeRotationOffset" ) ),
		ReadVector( weapon.Element( "FirstPersonScopeAttachmentOffset" ) ),
		ReadVector( weapon.Element( "FirstPersonScopeAttachmentRotationOffset" ) ) );

	static System.Numerics.Vector3? ReadVector( XElement row )
	{
		if ( row is null || !Read( "x", out float x ) || !Read( "y", out float y ) || !Read( "z", out float z ) ) return null;
		return new System.Numerics.Vector3( x, y, z );

		bool Read( string name, out float value ) =>
			float.TryParse( (string)row.Attribute( name ), CultureInfo.InvariantCulture, out value ) && float.IsFinite( value );
	}

	static ComponentFalloff? ReadComponentFalloff( XElement modifier ) =>
		(string)modifier?.Attribute( "type" ) == "CWeaponFallOffModifier" &&
		ReadNonNegative( modifier, "RangeModifier" ) is > 0f and { } range &&
		ReadNonNegative( modifier, "DamageModifier" ) is { } damage
			? new( range, damage )
			: null;

	static CombatTuning ReadCombatTuning( XElement weapon )
	{
		var flags = ((string)weapon.Element( "WeaponFlags" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
		return new(
			ReadNonNegative( weapon, "WeaponRange" ),
			ReadNonNegative( weapon, "DamageFallOffRangeMin" ),
			ReadNonNegative( weapon, "DamageFallOffRangeMax" ),
			ReadNonNegative( weapon, "DamageFallOffModifier" ),
			(string)weapon.Element( "AmmoInfo" )?.Attribute( "ref" ),
			flags?.Contains( "Automatic", StringComparer.Ordinal ),
			flags?.Contains( "DontPlayDryFireAnim", StringComparer.Ordinal ) == true,
			ReadNonNegative( weapon, "Speed" ) );
	}

	static HitDamageTuning ReadHitDamageTuning( XElement weapon ) => new(
		ReadHeadshotTuning( weapon, "Player" ),
		ReadHeadshotTuning( weapon, "AI" ),
		ReadNonNegative( weapon, "HitLimbsDamageModifier" ),
		ReadNonNegative( weapon, "NetworkHitLimbsDamageModifier" ),
		ReadNonNegative( weapon, "LightlyArmouredDamageModifier" ),
		ReadNonNegative( weapon, "NetworkPlayerDamageModifier" ),
		ReadNonNegative( weapon, "NetworkPedDamageModifier" ),
		ReadNonNegative( weapon, "NetworkHeadShotPlayerDamageModifier" ),
		ReadNonNegative( weapon, "DamageTimeInVehicleHeadShot" ) );

	static HeadshotTuning ReadHeadshotTuning( XElement weapon, string context ) => new(
		ReadNonNegative( weapon, "RecoilAccuracyToAllowHeadShot" + context ),
		ReadNonNegative( weapon, "MinHeadShotDistance" + context ),
		ReadNonNegative( weapon, "MaxHeadShotDistance" + context ),
		ReadNonNegative( weapon, "HeadShotDamageModifier" + context ) );

	static EffectTuning ReadEffectTuning( XElement fx ) => new(
		(string)fx?.Element( "FlashFx" ), (string)fx?.Element( "FlashFxFP" ),
		(string)fx?.Element( "ShellFx" ), (string)fx?.Element( "ShellFxFP" ), (string)fx?.Element( "TracerFx" ),
		fx is null ? null : ReadNonNegative( fx, "FlashFxScale" ),
		fx is null ? null : ReadNonNegative( fx, "TracerFxChanceSP" ),
		fx is null ? null : ReadNonNegative( fx, "TracerFxChanceMP" ),
		fx is null ? null : ReadNonNegative( fx, "FlashFxChanceSP" ),
		fx is null ? null : ReadNonNegative( fx, "FlashFxChanceMP" ) );

	static AttachmentOption[] ReadAttachments( XElement weapon )
	{
		var options = new List<AttachmentOption>();
		foreach ( var point in weapon.Element( "AttachPoints" )?.Elements( "Item" ) ?? [] )
		{
			if ( (string)point.Element( "AttachBone" ) is not { Length: > 0 } bone ) continue;
			foreach ( var item in point.Element( "Components" )?.Elements( "Item" ) ?? [] )
				if ( (string)item.Element( "Name" ) is { Length: > 0 } component )
					options.Add( new( bone, component, (bool?)item.Element( "Default" )?.Attribute( "value" ) == true ) );
		}
		return options.ToArray();
	}

	static IReadOnlySet<string> ReadMeleeTypes( XElement row )
	{
		if ( (string)row.Element( "DamageType" ) != "MELEE" ) return null;
		var flags = ((string)row.Element( "WeaponFlags" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) ?? [];
		var types = new HashSet<string>( StringComparer.Ordinal );
		if ( flags.Contains( "MeleeBlade" ) ) types.Add( "RWT_KNIFE" );
		if ( flags.Contains( "MeleeClub" ) )
		{
			if ( flags.Contains( "TwoHanded" ) ) types.Add( "RWT_TWO_HANDED_CLUB" );
			else
			{
				types.Add( "RWT_ONE_HANDED_CLUB" );
				if ( !flags.Contains( "MeleeHatchet" ) ) types.Add( "RWT_ONE_HANDED_CLUB_NO_HATCHET" );
			}
		}
		if ( flags.Contains( "MeleeHatchet" ) ) types.Add( "RWT_HATCHET" );
		if ( flags.Contains( "MeleeMachete" ) ) types.Add( "RWT_MACHETE" );
		if ( flags.Contains( "MeleeFist" ) ) types.Add( "RWT_MELEE_FIST" );
		return types.Count > 0 ? types : null;
	}

	static Recoil? ReadRecoil( XElement row )
	{
		float? accuracySpread = ReadNonNegative( row, "AccuracySpread" );
		float? recoilMax = ReadNonNegative( row, "RecoilAccuracyMax" );
		float? errorTime = ReadNonNegative( row, "RecoilErrorTime" );
		float? recoveryRate = ReadNonNegative( row, "RecoilRecoveryRate" );
		if ( accuracySpread is null || recoilMax is null || errorTime is null || recoveryRate is null )
			return null;

		var flags = ((string)row.Element( "WeaponFlags" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
		return new Recoil( accuracySpread.Value, recoilMax.Value, errorTime.Value, recoveryRate.Value,
			ReadNonNegative( row, "BatchSpread" ) ?? 0f,
			flags?.Contains( "ResponsiveRecoilRecovery", StringComparer.Ordinal ) == true,
			ReadNonNegative( row, "RecoilShakeAmplitude" ),
			(ReadNonNegative( row, "MinTimeBetweenRecoilShakes" ) ?? 0f) / 1000f,
			ReadNonNegative( row, "AccurateModeAccuracyModifier" ),
			ReadNonNegative( row, "RunAndGunAccuracyModifier" ),
			ReadNonNegative( row, "RunAndGunAccuracyMinOverride" ) );
	}

	static float? ReadNonNegative( XElement row, string name )
		=> float.TryParse( (string)row?.Element( name )?.Attribute( "value" ), NumberStyles.Float, CultureInfo.InvariantCulture, out var value )
			&& float.IsFinite( value ) && value >= 0f ? value : null;

	static WeaponLight? ReadWeaponLight( XElement row )
	{
		if ( (string)row.Element( "FlashLightBone" ) is not { Length: > 0 } emitter ||
			ReadBeam( "MainLight" ) is not { } main || ReadBeam( "SecondaryLight" ) is not { } secondary )
			return null;
		return new( emitter, main, secondary, ReadNonNegative( row, "fTargetDistalongAimCamera" ),
			ReadNonNegative( row, "MainLightCoronaIntensity" ), ReadNonNegative( row, "MainLightCoronaSize" ) );

		LightBeam? ReadBeam( string prefix )
		{
			string color = (string)row.Element( prefix + "Color" )?.Attribute( "value" );
			if ( color is not { Length: 10 } || !color.StartsWith( "0x", StringComparison.OrdinalIgnoreCase ) ||
				!uint.TryParse( color.AsSpan( 2 ), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgba ) ||
				ReadNonNegative( row, prefix + "Intensity" ) is not { } intensity ||
				ReadNonNegative( row, prefix + "Range" ) is not { } range ||
				ReadNonNegative( row, prefix + "InnerAngle" ) is not { } inner ||
				ReadNonNegative( row, prefix + "OuterAngle" ) is not { } outer )
				return null;
			return new( rgba, intensity, range, inner, outer );
		}
	}

	static BlastTuning? FindBlast( XElement explosion, string field, Dictionary<string, BlastTuning> records )
	{
		if ( (string)explosion?.Element( field ) is not { Length: > 0 } tag ) return null;
		if ( !tag.StartsWith( "EXP_TAG_", StringComparison.OrdinalIgnoreCase ) ) tag = "EXP_TAG_" + tag;
		return records.TryGetValue( tag, out var blast ) ? blast : null;
	}

	static IReadOnlyDictionary<string, BlastTuning> ReadVehicleBlasts( XElement explosion, Dictionary<string, BlastTuning> records )
	{
		if ( explosion is null ) return null;

		var result = new Dictionary<string, BlastTuning>();
		foreach ( string type in new[] { "Car", "Truck", "Bike", "Boat", "Plane" } )
		{
			if ( FindBlast( explosion, "Hit" + type, records ) is { } blast )
				result.Add( "gta-vehicle-type-" + type.ToLowerInvariant(), blast );
		}
		return result.Count == 0 ? null : result;
	}

	static Dictionary<string, BlastTuning> ReadBlastTuning( ArchiveIndex index, ArchiveContent content )
	{
		var blasts = new Dictionary<string, BlastTuning>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in index.Files.ToArray().Where( file => file.Stem == "explosion" && file.Extension is ".meta" or ".ymt" &&
			index.Ranks[file.Rank].Active ).OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			if ( file.Extension == ".ymt" )
			{
				try
				{
					foreach ( var (tag, blast) in ReadPsoBlastTuning( content.Extract( file ) ) )
					{
						if ( blast is { } value ) blasts[tag] = value;
						else blasts.Remove( tag );
					}
				}
				catch ( Exception error ) when ( error is IOException or InvalidDataException or ArgumentOutOfRangeException or OverflowException )
				{
					WorldSession.StreamingLog.Warning( $"Could not read GTA blast metadata {file.Directory}/{file.Stem}{file.Extension}: {error.Message}" );
				}
				continue;
			}
			if ( ReadXml( content, file ) is not { Name.LocalName: "CExplosionInfoManager" } root ) continue;
			foreach ( var row in root.Element( "aExplosionTagData" )?.Elements( "Item" ) ?? [] )
			{
				if ( (string)row.Element( "name" ) is not { Length: > 0 } tag ) continue;
				if ( (bool?)row.Element( "bAppliesContinuousDamage" )?.Attribute( "value" ) != true &&
					ReadNonNegative( row, "endRadius" ) is > 0f and { } radius &&
					ReadNonNegative( row, "damageAtCentre" ) is { } centre && ReadNonNegative( row, "damageAtEdge" ) is { } edge )
					blasts[tag] = new( radius, centre, edge );
				else
					blasts.Remove( tag );
			}
		}
		return blasts;
	}

	static Dictionary<string, BlastTuning?> ReadPsoBlastTuning( ReadOnlySpan<byte> bytes )
	{
		var result = new Dictionary<string, BlastTuning?>( StringComparer.OrdinalIgnoreCase );
		if ( !PsoResource.HasHeader( bytes ) ) return result;
		var pso = new PsoResource( bytes );
		if ( pso.Root.Type != PsoResource.Hash( "CExplosionInfoManager" ) ) return result;

		var rows = pso.Array( pso.Root, PsoResource.Hash( "aExplosionTagData" ) );
		uint rowType = PsoResource.Hash( "CExplosionTagData" );
		uint name = PsoResource.Hash( "name" );
		uint radiusField = PsoResource.Hash( "endRadius" );
		uint centreField = PsoResource.Hash( "damageAtCentre" );
		uint edgeField = PsoResource.Hash( "damageAtEdge" );
		uint continuous = PsoResource.Hash( "bAppliesContinuousDamage" );
		for ( int i = 0; i < rows.Count; ++i )
		{
			var row = pso.ObjectAt( rows, i );
			if ( row.Type != rowType || pso.GetString( row, name ) is not { Length: > 0 } tag ) continue;
			result[tag] = pso.GetInteger( row, continuous ) != 1 &&
				pso.GetFloat( row, radiusField ) is > 0f and { } radius && float.IsFinite( radius ) &&
				pso.GetFloat( row, centreField ) is >= 0f and { } centre && float.IsFinite( centre ) &&
				pso.GetFloat( row, edgeField ) is >= 0f and { } edge && float.IsFinite( edge )
				? new( radius, centre, edge )
				: null;
		}
		return result;
	}

	static Dictionary<string, PickupAmmo> ReadPickupAmmo( ArchiveIndex index, ArchiveContent content, out List<AmmoPickup> ammoPickups )
	{
		var records = new Dictionary<string, XElement>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in index.Files.ToArray().Where( file => file.Extension == ".meta" && file.Stem == "pickups" &&
			index.Ranks[file.Rank].Active ).OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			if ( ReadXml( content, file ) is not { Name.LocalName: "CPickupDataManager" } root ) continue;
			foreach ( var item in root.Descendants( "Item" ) )
			{
				if ( (string)item.Attribute( "type" ) is "CPickupData" or "CPickupRewardWeapon" or "CPickupRewardAmmo" &&
					(string)item.Element( "Name" ) is { Length: > 0 } name )
					records[name] = item;
			}
		}

		var result = new Dictionary<string, PickupAmmo>( StringComparer.OrdinalIgnoreCase );
		ammoPickups = new();
		foreach ( var (name, pickup) in records )
		{
			bool weaponPickup = name.StartsWith( "PICKUP_WEAPON_", StringComparison.OrdinalIgnoreCase );
			bool ammoPickup = name.StartsWith( "PICKUP_AMMO_", StringComparison.OrdinalIgnoreCase );
			if ( !weaponPickup && !ammoPickup ) continue;

			string weapon = name["PICKUP_".Length..];
			bool grantsWeapon = false;
			bool hasWeaponReward = false;
			int ammoRewardCount = 0;
			PickupAmmo? award = null;
			foreach ( var reference in pickup.Element( "Rewards" )?.Elements( "Item" ) ?? [] )
			{
				if ( !records.TryGetValue( reference.Value, out var reward ) ) continue;
				switch ( (string)reward.Attribute( "type" ) )
				{
					case "CPickupRewardWeapon":
						hasWeaponReward = true;
						grantsWeapon |= string.Equals( weapon, (string)reward.Element( "WeaponRef" ), StringComparison.OrdinalIgnoreCase );
						break;
					case "CPickupRewardAmmo":
						ammoRewardCount++;
						if ( (string)reward.Element( "AmmoRef" ) is { Length: > 0 } ammo &&
							int.TryParse( (string)reward.Element( "Amount" )?.Attribute( "value" ), CultureInfo.InvariantCulture, out int amount ) && amount >= 0 )
							award = new( ammo, amount );
						break;
				}
			}

			if ( ammoRewardCount != 1 || award is not { } value ) continue;
			if ( weaponPickup && grantsWeapon ) result[weapon] = value;
			if ( ammoPickup && !hasWeaponReward && value.Amount > 0 &&
				(string)pickup.Element( "Model" ) is { Length: > 0 } model &&
				ReadNonNegative( pickup, "Scale" ) is > 0f and { } scale )
				ammoPickups.Add( new( name, model.ToLowerInvariant(), scale, value ) );
		}
		return result;
	}

	static IEnumerable<ArchiveIndex.FileEntry> ActiveMetadata( ArchiveIndex index, bool includeVehicleWeapons = false ) =>
		index.Files.ToArray().Where( file => file.Extension == ".meta" &&
			(file.Stem.StartsWith( "weapon", StringComparison.Ordinal ) ||
				(includeVehicleWeapons && IsVehicleMetadata( file ))) && index.Ranks[file.Rank].Active )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder );

	static bool IsVehicleMetadata( ArchiveIndex.FileEntry file ) =>
		file.Stem.StartsWith( "vehicleweapon", StringComparison.Ordinal );

	static XElement ReadXml( ArchiveContent content, ArchiveIndex.FileEntry file )
	{
		try
		{
			var bytes = content.Extract( file );
			if ( PsoResource.HasHeader( bytes ) ) return null;
			using var input = new MemoryStream( bytes, writable: false );
			return XDocument.Load( input ).Root;
		}
		catch ( Exception error ) when ( error is IOException or InvalidDataException or System.Xml.XmlException )
		{
			WorldSession.StreamingLog.Warning( $"Could not read GTA weapon metadata {file.Directory}/{file.Stem}{file.Extension}: {error.Message}" );
			return null;
		}
	}
}
