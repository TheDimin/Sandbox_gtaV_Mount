using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponCasingPrefab( string effectName, Task<Dictionary<string, WeaponParticleCatalog.Timeline>> timelines ) : ResourceLoader<GtaMount>
{
	const string CasingFolder = "weapon-effects/casings";
	const string Donor = "prefabs/effects/default_brasseject.prefab";
	internal static readonly string[] Effects =
	[
		"eject_pistol", "eject_pistol_fp", "eject_auto", "eject_smg_fp", "eject_auto_fp",
		"eject_shotgun", "eject_shotgun_fp", "eject_stungun", "eject_sniper", "eject_sniper_heavy",
		"eject_minigun", "eject_heli_gun", "eject_sniper_amrifle"
	];

	PrefabFile prefab;

	internal static void Register( MountContext context, Task<Dictionary<string, WeaponParticleCatalog.Timeline>> timelines )
	{
		foreach ( string effect in Effects )
			context.Add( ResourceType.PrefabFile, $"{CasingFolder}/{effect}", new WeaponCasingPrefab( effect, timelines ) );
	}

	internal static string PathFor( string effect ) =>
		Effects.Contains( effect, StringComparer.Ordinal ) ? $"mount://gtav/{CasingFolder}/{effect}.prefab" : null;

	protected override object Load()
	{
		var donor = PrefabFile.Load( Donor );
		if ( timelines is not { IsCompletedSuccessfully: true } || !timelines.Result.TryGetValue( effectName, out var timeline ) )
			return donor;
		var layer = timeline.Events.FirstOrDefault( e => e.Casing.HasValue );
		if ( layer.Casing is not { } casing || donor?.RootObject?.DeepClone() is not JsonObject root ||
			root["Components"] is not JsonArray components )
			return donor;

		var model = Model.Load( $"mount://gtav/weapon-effects/models/{casing.Model}.vmdl" );
		if ( !model.IsValid() || model.IsError ) return donor;
		var rawSize = model.Bounds.Size;
		if ( rawSize.x <= 0f || rawSize.y <= 0f || rawSize.z <= 0f ) return donor;

		var mean = (casing.MinSize + casing.MaxSize) * 0.5f;
		var target = rawSize.z > rawSize.x
			? new Vector3( mean.Y, mean.Z, mean.X )
			: new Vector3( mean.X, mean.Y, mean.Z );
		Vector3 modelScale = target * PacketReader.UnitsPerMetre / rawSize;

		foreach ( var sprite in components.OfType<JsonObject>().Where( c => (string)c["__type"] == "Sandbox.ParticleSpriteRenderer" ).ToArray() )
			components.Remove( sprite );

		components.Add( new JsonObject
		{
			["__type"] = "Sandbox.ParticleModelRenderer",
			["__guid"] = Guid.NewGuid(),
			["__version"] = 1,
			["ModelScale"] = FormattableString.Invariant( $"{modelScale.x:R},{modelScale.y:R},{modelScale.z:R}" ),
			["Choices"] = new JsonArray( new JsonObject { ["Model"] = model.ResourcePath } )
		} );

		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			SceneUtility.MakeIdGuidsUnique( root );
			var effect = new GameObject();
			effect.Deserialize( root );
			if ( effect.GetComponent<ParticleEffect>() is { } particles )
			{
				particles.Scale = 1f;
				if ( layer.ParticleLife is { } life )
					particles.Lifetime = new ParticleFloat( life.Min, life.Max );
			}
			if ( effect.GetComponent<ParticleConeEmitter>() is { } emitter && timeline.PlaybackRate.Min > 0f &&
				timeline.PlaybackRate.Min == timeline.PlaybackRate.Max && timeline.Duration.Min == timeline.Duration.Max )
			{
				float seconds = timeline.Duration.Min / timeline.PlaybackRate.Min;
				emitter.Delay = layer.StartRatio * seconds;
				emitter.Duration = (layer.EndRatio - layer.StartRatio) * seconds;
			}
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}
