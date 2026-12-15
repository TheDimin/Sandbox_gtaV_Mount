#if GTAV_STOCK_ENGINE
using System;
using System.Threading.Tasks;
using System.Threading;

using Sandbox;

namespace GtaV;

public sealed class GtaRoadDriver : Component
{
	[Property] public GameObject Destination { get; set; }

	[Property, Range( 40, 1000 )] public float CruiseSpeed { get; set; } = 315;

	public bool HasDestination => target.HasValue;

	public bool HasArrived { get; private set; }

	Vector3? target;
	IGtaRoadNetwork network;
	GtaRoadRoute route;
	Task<GtaRoadRoute> pending;
	CancellationTokenSource searchCancellation;
	long revision = -1;
	int waypoint;
	bool braking;

	protected override void OnStart()
	{
		if ( Networking.IsHost && Destination.IsValid() ) DriveTo( Destination.WorldPosition );
	}

	protected override void OnDisabled() => Stop();

	public void DriveTo( Vector3 position )
	{
		if ( !Networking.IsHost || !float.IsFinite( position.x ) || !float.IsFinite( position.y ) || !float.IsFinite( position.z ) ) return;
		if ( target == position ) return;
		Stop();
		target = position;
	}

	public void Stop()
	{
		target = null;
		HasArrived = false;
		braking = false;
		ResetRoute();
	}

	void ResetRoute()
	{
		if ( searchCancellation is { } cancellation )
		{
			cancellation.Cancel();
			cancellation.Dispose();
			searchCancellation = null;
		}
		pending = null;
		route = null;
		waypoint = 0;
		revision = -1;
	}

	public bool TryGetInput( float forwardSpeed, out float steering, out float throttle, out float brake )
	{
		steering = throttle = brake = 0;
		if ( !Active || !Networking.IsHost || target is not { } destination ) return false;
		brake = 1;
		if ( HasArrived ) return true;

		var source = GtaRoadNavigation.Get( Scene );
		if ( source != network )
		{
			ResetRoute();
			network = source;
		}
		if ( source is null ) return true;

		if ( pending is { IsCompleted: true } completed )
		{
			pending = null;
			searchCancellation?.Dispose();
			searchCancellation = null;
			if ( completed.IsCompletedSuccessfully )
			{
				route = completed.Result;
				waypoint = 0;
			}
			else _ = completed.Exception;
		}

		var currentRevision = source.Revision;
		if ( currentRevision != revision && route is not null )
		{
			if ( !RouteIsLoaded( source ) )
			{
				route = null;
				waypoint = 0;
			}
			else if ( route.Complete || waypoint + 2 < route.Points.Length )
			{
				if ( route.Complete ) revision = currentRevision;
			}
		}

		if ( pending is null && revision != currentRevision && (route is null || waypoint + 2 >= route.Points.Length) )
		{
			revision = currentRevision;
			var position = WorldPosition;
			var heading = WorldRotation.Forward;
			searchCancellation = new();
			var token = searchCancellation.Token;
			pending = System.Threading.Tasks.Task.Run( () => source.FindRoute( position, heading, destination, token ), token );
		}
		if ( route is null || route.Points.Length == 0 ) return true;

		var positionOnRoad = WorldPosition.WithZ( 0 );
		var points = route.Points;
		while ( waypoint + 1 < points.Length )
		{
			var step = points[waypoint].Position.WithZ( 0 );
			var offset = step - positionOnRoad;
			var along = points[waypoint + 1].Position.WithZ( 0 ) - step;
			if ( offset.Length > 45 && (along.IsNearlyZero() || offset.Dot( along.Normal ) > -10) ) break;
			++waypoint;
		}
		float remaining = RemainingDistance( positionOnRoad, points );
		float toEnd = positionOnRoad.Distance( points[^1].Position.WithZ( 0 ) );
		if ( braking || (waypoint == points.Length - 1 && toEnd <= 38) )
		{
			braking = true;
			if ( MathF.Abs( forwardSpeed ) <= 15 && route.Complete ) HasArrived = true;
			if ( !route.Complete && pending is not null ) braking = false;
			return true;
		}

		var lookDistance = Math.Clamp( MathF.Abs( forwardSpeed ) * 0.35f, 48, 150 );
		var aim = LookAhead( positionOnRoad, points, lookDistance );
		var direction = (aim - positionOnRoad).Normal;
		float angle = MathF.Atan2( direction.Dot( WorldRotation.Right ), direction.Dot( WorldRotation.Forward ) );
		steering = Math.Clamp( angle / 0.6f, -1, 1 );
		float speed = float.IsFinite( CruiseSpeed ) ? Math.Clamp( CruiseSpeed, 40, 1000 ) : 315;
		speed *= 1 - 0.7f * MathF.Abs( steering );
		speed = MathF.Min( speed, MathF.Sqrt( 2 * 120 * MathF.Max( 0, remaining - 16 ) ) );
		var error = speed - forwardSpeed;
		throttle = Math.Clamp( error / 100, 0, 1 );
		brake = Math.Clamp( -error / 65, 0, 1 );
		return true;
	}

	bool RouteIsLoaded( IGtaRoadNetwork source )
	{
		int previous = -1;
		for ( int i = waypoint; i < route.Points.Length; ++i )
		{
			int region = (ushort)route.Points[i].Node;
			if ( region != previous && !source.ContainsRegion( region ) ) return false;
			previous = region;
		}
		return true;
	}

	float RemainingDistance( Vector3 position, GtaRoadWaypoint[] points )
	{
		float distance = 0;
		for ( int i = waypoint; i < points.Length && distance < 1500; ++i )
		{
			var next = points[i].Position.WithZ( 0 );
			distance += position.Distance( next );
			position = next;
		}
		return distance;
	}

	Vector3 LookAhead( Vector3 position, GtaRoadWaypoint[] points, float distance )
	{
		for ( int i = waypoint; i < points.Length; ++i )
		{
			var next = points[i].Position.WithZ( 0 );
			float length = position.Distance( next );
			if ( length >= distance ) return Vector3.Lerp( position, next, distance / length );
			position = next;
			distance -= length;
		}
		return position;
	}
}

#endif
