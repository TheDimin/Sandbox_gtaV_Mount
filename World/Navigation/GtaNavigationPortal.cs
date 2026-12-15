using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;
using Sandbox.Engine.Resources;

namespace Sandbox.Mounting;

internal sealed class GtaNavigationPortal( Component transition, IReadOnlyList<GameObject> destinations )
{
	const string TransitionType = "Sandbox.Mounting.StreamedTransition";
	const string VehicleEntranceType = "StreamedVehicleEntrance";
	const float ApproachRange = 60f / 0.0254f;
	const float SnapRadius = 3f / 0.0254f;
	static readonly string[] IgnoredFloorTags = ["npc", "player"];
	readonly Dictionary<GameObject, NavMeshLink> links = new();
	GameObject Source => transition.GameObject;
	internal IEnumerable<Vector3> Positions => destinations.Select( marker => marker.WorldPosition ).Prepend( Source.WorldPosition );

	internal static IEnumerable<GtaNavigationPortal> Find( Scene scene, GtaWorld world )
	{
		foreach ( var obj in scene.GetAllObjects( false ) )
		{
			foreach ( var component in obj.Components.GetAll() )
			{
				var serialized = component switch
				{
					MissingComponent missing => missing.GetJson(),
					_ when component.GetType().FullName == TransitionType => component.Serialize(),
					_ => null
				};
				if ( serialized is not JsonObject data || (string)data["__type"] != TransitionType ) continue;
				if ( component is MissingComponent && (bool?)data["__enabled"] == false ) continue;
				if ( data["StreamingSource"] is JsonObject streamingSource &&
					Guid.TryParse( (string)streamingSource["component_id"], out var worldId ) && worldId != world.Id ) continue;

				if ( obj.Components.GetAll().Any( IsVehicleEntrance ) ) continue;

				var destinations = new List<GameObject>();
				AddDestination( data["Destination"] );
				if ( data["AdditionalDestinations"] is JsonArray additional )
					foreach ( var reference in additional ) AddDestination( reference );
				if ( destinations.Count > 0 ) yield return new GtaNavigationPortal( component, destinations );

				void AddDestination( JsonNode reference )
				{
					if ( reference is not JsonObject marker || !Guid.TryParse( (string)marker["go"], out var id ) ) return;
					var destination = scene.Directory.FindByGuid( id );
					if ( destination.IsValid() && destination != obj && !destinations.Contains( destination ) )
						destinations.Add( destination );
				}
			}
		}
	}

	static bool IsVehicleEntrance( Component component ) => component is MissingComponent missing
		? (string)missing.GetJson()["__type"] == VehicleEntranceType
		: component.GetType().Name == VehicleEntranceType;

	internal bool Prepare( IReadOnlyList<Vector3> foci, List<Vector3> landings )
	{
		if ( transition.IsValid() && Source.Active && (transition is MissingComponent || transition.Active) )
		{
			foreach ( var point in foci )
			{
				if ( point.DistanceSquared( Source.WorldPosition ) >= ApproachRange * ApproachRange ) continue;
				foreach ( var destination in destinations )
					if ( CanUse( destination ) && !landings.Contains( destination.WorldPosition ) ) landings.Add( destination.WorldPosition );
				return true;
			}
		}
		Clear();
		return false;
	}

	internal void Publish()
	{
		var type = NavMeshLinkType.Teleport;
		if ( type is null ) return;
		foreach ( var destination in destinations )
		{
			links.TryGetValue( destination, out var link );
			if ( !CanUse( destination ) )
			{
				if ( link.IsValid() ) link.GameObject.Destroy();
				links.Remove( destination );
				continue;
			}
			if ( !link.IsValid() )
			{
				var obj = new GameObject( Source, true, $"Teleport to {destination.Name}" )
				{
					Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked,
					LocalPosition = Vector3.Zero
				};
				link = obj.Components.Create<NavMeshLink>( false );
				link.Type = type;
				link.IsBiDirectional = false;
				link.ConnectionRadius = SnapRadius;
				link.WorldEndPosition = destination.WorldPosition;
#if !GTAV_STOCK_ENGINE
				link.AllowEntry = false;
#endif
				links[destination] = link;
				link.Enabled = true;
				continue;
			}

			link.WorldEndPosition = destination.WorldPosition;
#if !GTAV_STOCK_ENGINE
			link.AllowEntry = HasFloor( link.WorldStartPositionOnNavmesh ) && HasFloor( link.WorldEndPositionOnNavmesh );
#endif
		}
	}

	bool HasFloor( Vector3? position )
	{
		if ( position is not { } point ) return false;
		float height = MathF.Max( Source.Scene.NavMesh.AgentStepSize, 8 );
		var hit = Source.Scene.Trace.Ray( point + Vector3.Up * height, point + Vector3.Down * height )
			.IgnoreDynamic().WithoutTags( IgnoredFloorTags ).Run();
		return hit.Hit && hit.Normal.z >= 0.5f;
	}

	bool CanUse( GameObject destination ) => destination.IsValid() && destination.Active && destination.Scene == Source.Scene;

	internal void Clear()
	{
		foreach ( var link in links.Values )
			if ( link.IsValid() ) link.GameObject.Destroy();
		links.Clear();
	}
}
