using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Borealis.Source2.Materials;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponMuzzlePrefab( string effectName, string texture, string particleRule,
	Task<Dictionary<string, ManagedReader.WeaponParticleCatalog.Timeline>> timelines ) : ResourceLoader<GtaMount>
{
	const string Donor = "prefabs/effects/default_muzzleflash.prefab";
	static readonly Dictionary<string, (string Texture, string ParticleRule)> SpriteLayers = new( StringComparer.Ordinal )
	{
		["muz_pistol"] = ("ptfx_muzzle_02", "muz_pistol_flare"),
		["muz_pistol_silencer"] = ("ptfx_smoke_wispy_anim", "muz_pistol_silencer"),
		["muz_pistol_fp"] = ("ptfx_muzzle_core_02", "muz_pis_core_burst"),
		["muz_assault_rifle"] = ("ptfx_muzzle_core_rgb", "muz_smg_core"),
		["muz_assault_rifle_fp"] = ("ptfx_muzzle_core_rgb", "muz_smg_core_fp"),
		["muz_shotgun"] = ("ptfx_muzzle_core_rgb", "muz_shotgun_core"),
		["muz_smg"] = ("ptfx_muzzle_core_rgb", "muz_smg_core"),
		["muz_smg_fp"] = ("ptfx_muzzle_core_02", "muz_smg_core_burst"),
		["muz_alternate_star"] = ("ptfx_muzzle_02", "muz_star_assult"),
		["muz_rpg"] = ("ptfx_muzzle_02", "muz_rpg"),
		["muz_xm_revolver"] = ("ptfx_muzzle_core_rgb", "muz_xm_revolver_core"),
		["muz_stungun"] = ("ptfx_smoke_wispy_anim", "muz_stungun_smoke"),
		["muz_ih_gpistol"] = ("ptfx_muzzle_02", "muz_ih_gpistol_flare"),
		["eject_pistol"] = ("ptfx_smoke_wispy_anim", "eject_pistol_smoke"),
		["eject_pistol_fp"] = ("ptfx_smoke_wispy_anim", "eject_pistol_smoke_fp"),
		["eject_auto"] = ("ptfx_smoke_wispy_anim", "eject_auto_smoke"),
		["eject_smg_fp"] = ("ptfx_smoke_wispy_anim", "eject_pistol_smoke_fp"),
		["eject_auto_fp"] = ("ptfx_smoke_wispy_anim", "eject_auto_smoke_fp"),
		["eject_shotgun"] = ("ptfx_smoke_wispy_anim", "eject_shotgun_smoke"),
		["eject_shotgun_fp"] = ("ptfx_smoke_wispy_anim", "eject_shotgun_smoke_fp"),
		["eject_minigun"] = ("ptfx_smoke_wispy_anim", "eject_minigun_smoke"),
		["eject_heli_gun"] = ("ptfx_smoke_wispy_anim", "eject_heli_gun_smoke")
	};
	static readonly Dictionary<string, string> SmokeRules = new( StringComparer.Ordinal )
	{
		["muz_pistol"] = "muz_smg_smoke",
		["muz_pistol_fp"] = "muz_smg_smoke",
		["muz_shotgun"] = "muz_shotgun_smoke",
		["muz_smg"] = "muz_smg_smoke",
		["muz_smg_fp"] = "muz_smg_smoke_fp",
		["muz_rpg"] = "muz_rpg_smoke",
		["muz_xm_revolver"] = "muz_xm_revolver_smoke",
		["muz_ih_gpistol"] = "muz_ih_gpistol_smoke"
	};
	const string SmokeTexture = "ptfx_smoke_wispy_anim";
	const string FlareTexture = "ptfx_muzzle_02";
	static readonly Dictionary<string, string> FlareRules = new( StringComparer.Ordinal )
	{
		["muz_pistol_fp"] = "muz_pistol_flare",
		["muz_assault_rifle"] = "muz_assault_flare",
		["muz_smg_fp"] = "muz_smg_flare_fp"
	};
	enum SheetOrder { SeparateCells, RowMajor, DownColumns }

	readonly record struct SpriteSheetLayout( int Columns, int Rows, SheetOrder Order )
	{
		internal bool Animated => Order != SheetOrder.SeparateCells;

		internal TextureSheet CreateSheet( int width, int height )
		{
			int cells = Columns * Rows;
			int sequences = Order == SheetOrder.RowMajor ? 1 : Order == SheetOrder.DownColumns ? Columns : cells;
			int frameCount = Order == SheetOrder.RowMajor ? cells : Order == SheetOrder.DownColumns ? Rows : 1;
			var result = new TextureSheet.Sequence[sequences];
			for ( int sequence = 0; sequence < sequences; sequence++ )
			{
				var frames = new TextureSheet.Frame[frameCount];
				for ( int frame = 0; frame < frameCount; frame++ )
				{
					int cell = Order switch
					{
						SheetOrder.RowMajor => frame,
						SheetOrder.DownColumns => frame * Columns + sequence,
						_ => sequence
					};
					int x = cell % Columns;
					int y = cell / Columns;
					var uv = new System.Numerics.Vector4( x / (float)Columns + 0.5f / width, y / (float)Rows + 0.5f / height,
						(x + 1f) / Columns - 0.5f / width, (y + 1f) / Rows - 0.5f / height );
					frames[frame] = new( 1f / frameCount, [new TextureSheet.Image( uv, uv )] );
				}
				result[sequence] = new( sequence, true, false, 1f, frames );
			}
			return new TextureSheet( result );
		}
	}

	static SpriteSheetLayout? FindSheet( string name ) => name switch
	{
		"ptfx_muzzle_02" => new( 1, 2, SheetOrder.SeparateCells ),
		"ptfx_muzzle_core_02" => new( 3, 3, SheetOrder.RowMajor ),
		"ptfx_muzzle_core_rgb" => new( 4, 4, SheetOrder.SeparateCells ),
		"ptfx_smoke_wispy_anim" => new( 7, 7, SheetOrder.DownColumns ),
		_ => null
	};

	readonly record struct Timing( ManagedReader.WeaponParticleCatalog.ValueRange Delay, ManagedReader.WeaponParticleCatalog.ValueRange Duration,
		ManagedReader.WeaponParticleCatalog.ValueRange? ParticleRate,
		ManagedReader.WeaponParticleCatalog.ValueRange? ParticleLife, ManagedReader.WeaponParticleCatalog.SpriteRenderState? SpriteState,
		ManagedReader.WeaponParticleCatalog.ValueRange? Zoom, uint TintMin, uint TintMax );
	PrefabFile prefab;

	internal static Task<Dictionary<string, ManagedReader.WeaponParticleCatalog.Timeline>> Register( MountContext context, MountArchive archive )
	{
		var timelines = Application.IsDedicatedServer ? null : Task.Run( () => archive.ReadWeaponParticleTimelines(
			SpriteLayers.Keys.Concat( WeaponCasingPrefab.Effects ).Append( WeaponTracerPrefab.TintableEffect ) ) );
		foreach ( var (effect, layer) in SpriteLayers )
			context.Add( ResourceType.PrefabFile, $"weapon-effects/{effect}", new WeaponMuzzlePrefab( effect, layer.Texture, layer.ParticleRule, timelines ) );
		foreach ( var (effect, layer) in SpriteLayers.DistinctBy( pair => pair.Value.Texture ) )
			context.Add( ResourceType.GameResource, SpritePath( layer.Texture ), new WeaponMuzzleSprite( effect, layer.Texture ) );
		WeaponCasingPrefab.Register( context, timelines );
		return timelines ?? Task.FromResult( new Dictionary<string, ManagedReader.WeaponParticleCatalog.Timeline>() );
	}

	internal static string PathFor( string effect ) =>
		effect is not null && SpriteLayers.ContainsKey( effect ) ? $"mount://gtav/weapon-effects/{effect}.prefab" : null;

	static string SpritePath( string image ) => $"weapon-effects/sprites/{image}.sprite";

	static Timing? ReadTiming( ManagedReader.WeaponParticleCatalog.Timeline source, string texture, string particleRule )
	{
		if ( source is not { Loops: 0, PreUpdateTime: 0f } ||
			!float.IsFinite( source.Duration.Min ) || !float.IsFinite( source.Duration.Max ) ||
			source.Duration.Min <= 0 || source.Duration.Max < source.Duration.Min ||
			source.PlaybackRate.Min != source.PlaybackRate.Max || !float.IsFinite( source.PlaybackRate.Min ) || source.PlaybackRate.Min <= 0 )
			return null;
		var layer = source.Events.FirstOrDefault( entry => entry.SecondRule.Name == particleRule && entry.Textures.Contains( texture ) );
		if ( layer.Textures is null || layer.Type != 0 || !float.IsFinite( layer.StartRatio ) || !float.IsFinite( layer.EndRatio ) ||
			layer.StartRatio < 0 || layer.EndRatio > 1 || layer.StartRatio >= layer.EndRatio ) return null;

		float minSeconds = source.Duration.Min / source.PlaybackRate.Min;
		float maxSeconds = source.Duration.Max / source.PlaybackRate.Min;
		if ( !float.IsFinite( maxSeconds ) || minSeconds <= 0 ) return null;
		float minParticleRate = source.PlaybackRate.Min * layer.PlaybackRate.Min;
		float maxParticleRate = source.PlaybackRate.Min * layer.PlaybackRate.Max;
		float window = layer.EndRatio - layer.StartRatio;
		var zoom = layer.Zoom;
		return new( new( layer.StartRatio * minSeconds, layer.StartRatio * maxSeconds ), new( window * minSeconds, window * maxSeconds ),
			float.IsFinite( minParticleRate ) && float.IsFinite( maxParticleRate ) && minParticleRate > 0f && maxParticleRate >= minParticleRate
				? new( minParticleRate, maxParticleRate ) : null,
			layer.ParticleLife, layer.SpriteState,
			float.IsFinite( zoom.Min ) && float.IsFinite( zoom.Max ) && zoom.Min > 0f && zoom.Max >= zoom.Min ? zoom : null,
			layer.TintMin, layer.TintMax );
	}

	protected override object Load()
	{
		if ( PrefabFile.Load( Donor )?.RootObject is not JsonObject donor ) return null;
		var root = (JsonObject)donor.DeepClone();
		var timeline = timelines is { IsCompletedSuccessfully: true } && timelines.Result.TryGetValue( effectName, out var retail )
			? retail : (ManagedReader.WeaponParticleCatalog.Timeline?)null;
		ConfigureLayer( root, texture, timeline is { } primaryTimeline ? ReadTiming( primaryTimeline, texture, particleRule ) : null );
		if ( timeline is { } layers )
		{
			if ( SmokeRules.TryGetValue( effectName, out string smokeRule ) )
				AddLayer( "Muzzle smoke", SmokeTexture, smokeRule, layers );
			if ( FlareRules.TryGetValue( effectName, out string flareRule ) )
				AddLayer( "Muzzle flare", FlareTexture, flareRule, layers );
		}
		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			SceneUtility.MakeIdGuidsUnique( root );
			var effect = new GameObject();
			effect.Deserialize( root );
		}
		return prefab = builder.Create();

		void AddLayer( string name, string image, string rule, ManagedReader.WeaponParticleCatalog.Timeline source )
		{
			if ( ReadTiming( source, image, rule ) is not { ParticleLife: { } life } timing ) return;
			var layer = (JsonObject)donor.DeepClone();
			layer["Name"] = name;
			ConfigureLayer( layer, image, timing, timingSeedAncestorDepth: 1 );
			if ( layer["Components"] is JsonArray components )
				foreach ( var component in components.OfType<JsonObject>()
					.Where( node => (string)node["__type"] is "TemporaryEffect" or "Sandbox.ParticleLightRenderer" ).ToArray() )
					components.Remove( component );
			if ( root["Children"] is not JsonArray children )
				root["Children"] = children = new JsonArray();
			SceneUtility.MakeIdGuidsUnique( layer );
			children.Add( layer );
			if ( root["Components"] is JsonArray rootComponents )
				foreach ( var timer in rootComponents.OfType<JsonObject>().Where( node => (string)node["__type"] == "TemporaryEffect" ) )
					timer["DestroyAfterSeconds"] = Math.Max( (float?)timer["DestroyAfterSeconds"] ?? 0f,
						timing.Delay.Max + timing.Duration.Max + life.Max / (timing.ParticleRate?.Min ?? 1f) );
		}
	}

	void ConfigureLayer( JsonObject root, string texture, Timing? timing, int timingSeedAncestorDepth = 0 )
	{
		if ( root["Components"] is JsonArray components )
		{
			if ( texture == SmokeTexture )
				foreach ( var light in components.OfType<JsonObject>().Where( node => (string)node["__type"] == "Sandbox.ParticleLightRenderer" ).ToArray() )
					components.Remove( light );
			foreach ( var component in components.OfType<JsonObject>() )
			{
				string type = (string)component["__type"];
				if ( texture == SmokeTexture && type == "TemporaryEffect" &&
					timing is { ParticleLife: { } smokeLife } smoke )
					component["DestroyAfterSeconds"] = smoke.Delay.Max + smoke.Duration.Max + smokeLife.Max / (smoke.ParticleRate?.Min ?? 1f);
				if ( type == "Sandbox.ParticleSpriteRenderer" )
				{
					component["Sprite"] = $"mount://gtav/{SpritePath( texture )}";
					if ( timing?.SpriteState is { BlendSet: <= 1, AlphaBlend: true, DepthWrite: false, DepthTest: true,
						ScreenSpace: false, Refractive: false } sprite )
					{
						component["Additive"] = sprite.BlendSet == 1;
						component["Lighting"] = sprite.Lit;
					}
				}
				if ( timing is { } clock && type == "Sandbox.ParticleConeEmitter" )
				{
					component["Delay"] = ParticleRange( clock.Delay );
					component["Duration"] = ParticleRange( clock.Duration );
					if ( clock.Delay.Min != clock.Delay.Max || clock.Duration.Min != clock.Duration.Max )
						component["TimingSeedAncestorDepth"] = timingSeedAncestorDepth;
				}
				if ( type != "Sandbox.ParticleEffect" ) continue;
				if ( FindSheet( texture ) is { } sheet )
				{
					component["SheetSequence"] = true;
					component["SequenceId"] = 0;
					component["SequenceTime"] = 0;
					component["SequenceSpeed"] = sheet.Animated ? 1 : 0;
					component["SequenceFitToLifetime"] = sheet.Animated;
					component["SnapToFrame"] = true;
				}
				if ( timing is not { } particle ) continue;
				if ( particle.TintMin == particle.TintMax )
					component["Tint"] = ColorValue( particle.TintMin );
				else
				{
					component["Tint"] = "1,1,1,1";
					component["Gradient"] = new JsonObject
					{
						["Type"] = "Range",
						["Evaluation"] = "Particle",
						["ConstantA"] = ColorValue( particle.TintMin ),
						["ConstantB"] = ColorValue( particle.TintMax )
					};
				}
				if ( particle.ParticleRate is { } rate ) component["PerParticleTimeScale"] = ParticleRange( rate );
				if ( particle.Zoom is { } zoom ) component["InitialScale"] = ParticleRange( zoom );
				if ( particle.ParticleLife is { } lifetime )
				{
					component["Lifetime"] = new JsonObject
					{
						["Type"] = "Range",
						["Evaluation"] = "Seed",
						["Constants"] = FormattableString.Invariant( $"{lifetime.Min:R},{lifetime.Max:R},0,0" )
					};
				}
			}
		}
	}

	static string ColorValue( uint argb ) => FormattableString.Invariant(
		$"{((argb >> 16) & 255) / 255f:R},{((argb >> 8) & 255) / 255f:R},{(argb & 255) / 255f:R},{(argb >> 24) / 255f:R}" );

	static JsonNode ParticleRange( ManagedReader.WeaponParticleCatalog.ValueRange range ) =>
		range.Min == range.Max ? JsonValue.Create( range.Min ) : new JsonObject
		{
			["Type"] = "Range",
			["Evaluation"] = "Seed",
			["Constants"] = FormattableString.Invariant( $"{range.Min:R},{range.Max:R},0,0" )
		};

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );

	sealed class WeaponMuzzleSprite( string effect, string image ) : ResourceLoader<GtaMount>
	{
		protected override object Load()
		{
			if ( Application.IsDedicatedServer ) return null;
			try
			{
				var pixels = Host.ReadWeaponParticleTexture( effect, image );
				if ( pixels is not null )
				{
					var texture = StreamMeasurements.FromDds( pixels, Path );
					if ( texture.IsValid() )
					{
#if !GTAV_STOCK_ENGINE
						if ( FindSheet( image ) is { } sheet )
							texture.MadeWithSheet( sheet.CreateSheet( texture.Width, texture.Height ) );
#endif
						return Sprite.FromTexture( texture );
					}
				}
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read GTA weapon particle texture {image}: {error.Message}" );
			}
			return null;
		}
	}
}
