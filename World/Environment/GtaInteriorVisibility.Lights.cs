using System;
using System.Collections.Generic;
using GtaV;
using Fixture = GtaV.ManagedReader.DrawableAsset.Fixture;

namespace Sandbox.Mounting;

public sealed partial class GtaInteriorVisibility
{
	const int LightLimit = 24;
	readonly List<(ModelRenderer Renderer, Fixture[] Fixtures)> rigs = new();
	readonly List<(float Score, int Id, Fixture Source, Vector3 Position, Vector3 Direction, float Radius)> candidates = new();
	readonly Dictionary<int, SceneLight> lights = new();
	readonly HashSet<int> selected = new();
	long nextLightUpdate;

	void UpdateLights( Vector3 eye )
	{
		long now = Environment.TickCount64;
		if ( now < nextLightUpdate ) return;
		if ( nextLightUpdate == 0 )
		{
			foreach ( var renderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
				if ( renderer.Model is { } model && InteriorRooms.Fixtures.TryGetValue( model, out var sources ) )
					rigs.Add( (renderer, sources) );
		}
		nextLightUpdate = now + 100;
		candidates.Clear();
		int id = 0;
		foreach ( var (renderer, fixtures) in rigs )
		{
			if ( !renderer.IsValid() || !renderer.Active )
			{
				id += fixtures.Length;
				continue;
			}
			var transform = renderer.WorldTransform;
			foreach ( var source in fixtures )
			{
				id++;
				float radius = MathF.Min( 12, source.Range ) * PacketReader.UnitsPerMetre;
				var position = transform.PointToWorld( (Vector3)source.Position * PacketReader.UnitsPerMetre );
				float distance = position.Distance( eye );
				if ( distance > radius + 15 * PacketReader.UnitsPerMetre ) continue;
				float score = MathF.Min( source.Intensity, 32 ) * radius / (100 + distance);
				if ( lights.ContainsKey( id ) ) score *= 1.15f;
				candidates.Add( (score, id, source, position, transform.Rotation * (Vector3)source.Direction, radius) );
			}
		}
		candidates.Sort( static (a, b) => a.Score != b.Score ? b.Score.CompareTo( a.Score ) : a.Id.CompareTo( b.Id ) );
		selected.Clear();
		for ( int i = 0; i < Math.Min( LightLimit, candidates.Count ); i++ )
		{
			var item = candidates[i];
			selected.Add( item.Id );
			if ( lights.TryGetValue( item.Id, out var existing ) && existing.IsValid() ) continue;
			var src = item.Source;
			var color = new Color( src.Color.X, src.Color.Y, src.Color.Z ) * MathF.Min( 8f, src.Intensity * 0.2f );
			SceneLight light = src.Outer > 0
				? new SceneSpotLight( Scene.SceneWorld, item.Position, color )
				{
					Rotation = Rotation.LookAt( item.Direction ), ConeOuter = src.Outer, ConeInner = src.Inner, Radius = item.Radius
				}
				: new ScenePointLight( Scene.SceneWorld, item.Position, item.Radius, color );
			light.ShadowsEnabled = false;
			lights[item.Id] = light;
		}
		foreach ( var (key, light) in lights )
		{
			if ( selected.Contains( key ) ) continue;
			if ( light.IsValid() ) light.Delete();
			lights.Remove( key );
		}
	}

	void ClearLights()
	{
		foreach ( var light in lights.Values )
			if ( light.IsValid() ) light.Delete();
		lights.Clear();
		rigs.Clear();
		nextLightUpdate = 0;
	}

	protected override void OnDisabled()
	{
		inside = false;
		ClearLights();
	}
}
