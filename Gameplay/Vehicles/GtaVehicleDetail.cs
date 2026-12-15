using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox;

namespace GtaV;

public sealed class GtaVehicleDetail : Component, Sandbox.Internal.IUpdateSubscriber
{
	const string DirtAttribute = "GtaMountedVehicleDirt";
	sealed record VehicleRange( float FarDistance );
	static readonly ConditionalWeakTable<Model, VehicleRange> ranges = new();
	readonly HashSet<SceneObject> culled = new();
	readonly HashSet<ModelRenderer> dirtOverrides = new();
	long nextCheck;

	[Property, Group( "Dirt" )] public bool OverrideDirt { get; set; }
	[Property, Group( "Dirt" ), Range( 0f, 1f )] public float DirtLevel { get; set; }
	[Property, Group( "Dirt" ), Range( 0f, 1f )] public float DirtWetness { get; set; }
	[Property, Group( "Dirt" ), Range( 0f, 1f )] public float DirtTintScale { get; set; } = 1f;

	internal static void Register( Model model, float farDistance )
		=> ranges.AddOrUpdate( model, new( farDistance ) );

	internal static (int Visible, int Hidden) CountParts( Scene scene )
	{
		int visible = 0, hidden = 0;
		foreach ( var detail in scene.GetAllComponents<GtaVehicleDetail>() )
		foreach ( var renderer in detail.GetComponentsInChildren<ModelRenderer>() )
		{
			if ( renderer.Model is not { } model || !ranges.TryGetValue( model, out _ ) ||
				renderer.SceneObject is not { } obj || !obj.IsValid() ) continue;
			if ( obj.RenderingEnabled ) visible++;
			else hidden++;
		}
		return (visible, hidden);
	}

	protected override void OnUpdate()
	{
		long now = Environment.TickCount64;
		if ( now < nextCheck ) return;
		float wetness = UnitRange( Sandbox.Mounting.GtaWorldStreamingSystem.GetVehicleWetness( Scene ) );
		bool applyDirt = OverrideDirt || wetness > 0f;
		if ( !applyDirt && dirtOverrides.Count != 0 ) ClearDirtOverrides();
		var camera = Application.IsHeadless ? null : Scene.Camera;
		nextCheck = now + 150;
		if ( camera is null && !applyDirt ) return;

		var dirt = OverrideDirt
			? new Vector4( UnitRange( DirtLevel ), UnitRange( DirtWetness ), UnitRange( DirtTintScale ), 1f )
			: new Vector4( 0f, wetness, 0f, -1f );
		if ( applyDirt ) dirtOverrides.RemoveWhere( renderer => !renderer.IsValid() );
		culled.RemoveWhere( obj => !obj.IsValid() );
		foreach ( var renderer in GetComponentsInChildren<ModelRenderer>() )
		{
			if ( applyDirt )
			{
				var attributes = renderer.Attributes;
				if ( attributes.GetVector4( DirtAttribute ) != dirt ) attributes.Set( DirtAttribute, dirt );
				dirtOverrides.Add( renderer );
			}

			if ( camera is null || renderer.Model is not { } model || !ranges.TryGetValue( model, out var range ) ||
				renderer.SceneObject is not { } obj || !obj.IsValid() ) continue;
			if ( Vector3.DistanceBetweenSquared( renderer.WorldPosition, camera.WorldPosition ) >= range.FarDistance * range.FarDistance )
			{
				if ( obj.RenderingEnabled )
				{
					obj.RenderingEnabled = false;
					culled.Add( obj );
				}
			}
			else if ( culled.Remove( obj ) ) obj.RenderingEnabled = true;
		}
	}

	protected override void OnDisabled()
	{
		ClearDirtOverrides();
		foreach ( var obj in culled )
			if ( obj.IsValid() ) obj.RenderingEnabled = true;
		culled.Clear();
	}

	void ClearDirtOverrides()
	{
		foreach ( var renderer in dirtOverrides )
			if ( renderer.IsValid() ) renderer.Attributes.Set( DirtAttribute, Vector4.Zero );
		dirtOverrides.Clear();
	}

	static float UnitRange( float value ) => float.IsFinite( value ) ? Math.Clamp( value, 0f, 1f ) : 0f;
}
