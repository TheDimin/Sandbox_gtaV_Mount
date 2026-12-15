using System.Collections.Generic;
using Sandbox;

namespace Sandbox.Mounting;

public sealed partial class GtaInteriorVisibility : Component, Component.ExecuteInEditor, Sandbox.Internal.IUpdateSubscriber
{
	public sealed class Room
	{
		[Property] public BBox Bounds { get; set; }
		[Property] public GameObject Lighting { get; set; }
		[Property] public List<GameObject> Objects { get; set; } = new();
	}

	public sealed class Portal
	{
		[Property] public int From { get; set; }
		[Property] public int To { get; set; }
		[Property] public List<Vector3> Corners { get; set; } = new();
	}

	[Property] public List<Room> Rooms { get; set; } = new();
	[Property] public List<Portal> Portals { get; set; } = new();
	[Property] public List<string> EnabledSets { get; set; } = new();
	[Property] public Dictionary<string, GameObject> EntitySets { get; set; } = new();

	readonly HashSet<int> visibleRooms = new();
	readonly HashSet<GameObject> visibleObjects = new();
	readonly Queue<int> pending = new();
	bool inside;

	internal int VisibleRoomCount => visibleRooms.Count - (visibleRooms.Contains( 0 ) ? 1 : 0);

	internal int FindRoom( Vector3 worldPosition )
	{
		var point = WorldTransform.PointToLocal( worldPosition );
		for ( int i = 1; i < Rooms.Count; i++ )
			if ( Rooms[i].Bounds.Contains( point ) ) return i;
		return 0;
	}

	protected override void OnUpdate()
	{
		foreach ( var (name, obj) in EntitySets )
			if ( obj.IsValid() ) obj.Enabled = EnabledSets.Contains( name );

		if ( Rooms.Count == 0 || GtaWorldStreamingSystem.GetViewCamera( Scene ) is not { } camera )
		{
			ClearLights();
			return;
		}
		int start = FindRoom( camera.WorldPosition );
		for ( int i = 1; i < Rooms.Count; i++ )
		{
			var lighting = Rooms[i].Lighting;
			if ( lighting.IsValid() && lighting.Enabled != (i == start) ) lighting.Enabled = i == start;
		}

		if ( start != 0 || (Rooms.Count > 1 && Rooms[0].Bounds.Contains( WorldTransform.PointToLocal( camera.WorldPosition ) )) )
		{
			UpdateLights( camera.WorldPosition );
			if ( inside ) return;
			inside = true;
			visibleRooms.Clear();
			for ( int i = 0; i < Rooms.Count; i++ ) visibleRooms.Add( i );
			ApplyVisibility( camera.WorldPosition );
			return;
		}

		if ( inside ) ClearLights();
		inside = false;
		var frustum = camera.GetFrustum();
		visibleRooms.Clear();
		pending.Clear();
		visibleRooms.Add( start );
		pending.Enqueue( start );
		while ( pending.TryDequeue( out int room ) )
		{
			foreach ( var portal in Portals )
			{
				int other = portal.From == room ? portal.To : portal.To == room ? portal.From : -1;
				if ( (uint)other >= (uint)Rooms.Count || portal.Corners.Count < 3 || visibleRooms.Contains( other ) ) continue;
				var first = WorldTransform.PointToWorld( portal.Corners[0] );
				var bounds = new BBox( first, first );
				for ( int i = 1; i < portal.Corners.Count; i++ )
					bounds = bounds.AddPoint( WorldTransform.PointToWorld( portal.Corners[i] ) );
				if ( bounds.ClosestPoint( camera.WorldPosition ).DistanceSquared( camera.WorldPosition ) > 64f
					&& !frustum.IsInside( bounds, partially: true ) ) continue;
				visibleRooms.Add( other );
				pending.Enqueue( other );
			}
		}

		ApplyVisibility( camera.WorldPosition );
	}

	void ApplyVisibility( Vector3 eye )
	{
		visibleObjects.Clear();
		foreach ( int room in visibleRooms )
			foreach ( var obj in Rooms[room].Objects )
				visibleObjects.Add( obj );
		foreach ( var room in Rooms )
			foreach ( var obj in room.Objects )
				if ( obj.IsValid() && !obj.Tags.Has( "gta-reflection-proxy" ) )
					foreach ( var renderer in obj.GetComponentsInChildren<ModelRenderer>( true ) )
						renderer.Enabled = visibleObjects.Contains( obj ) ||
							(renderer.Model is { IsError: false } model &&
							model.RenderBounds.Contains( renderer.WorldTransform.PointToLocal( eye ), 8f ));
	}
}
