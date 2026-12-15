using System;
using Sandbox;

namespace GtaV;

public enum GateMotion
{
	None,
	Horizontal,
	Vertical,
	Barrier
}

public sealed class GtaSlidingGate : Component, Sandbox.Internal.IFixedUpdateSubscriber
{
	const float OpenRate = 2f;
	const float CloseDelay = 0.75f;
	const float MaxLookAhead = 30f * PacketReader.UnitsPerMetre;

	[Property] public GateMotion Motion { get; set; }
	[Property] public float LiftAngle { get; set; }
	[Property] public Vector3 Center { get; set; }
	[Property] public Vector3 SlideOffset { get; set; }
	[Property] public float TriggerRadius { get; set; }

	Transform closed;
	float fraction;
	float holdOpen;
	ModelCollider lastCollider;

	internal static GateMotion Classify( uint specialAttribute, Vector3 min, Vector3 max )
	{
		return specialAttribute switch
		{
			8 => GateMotion.Horizontal,
			9 => GateMotion.Barrier,
			10 => GateMotion.Vertical,
			5 or 7 or 12 => GateMotion.None,
			_ when max.z > -2f * min.z => GateMotion.Horizontal,
			_ when max.x > 1f && min.x < -1f => GateMotion.None,
			_ when max.x - min.x > 3f * (max.z - min.z) => GateMotion.Barrier,
			_ => GateMotion.None
		};
	}

	internal static void Attach( GameObject gate, BBox bounds, GateMotion motion )
	{
		var slider = gate.AddComponent<GtaSlidingGate>();
		slider.Motion = motion;
		slider.Center = bounds.Center;
		slider.TriggerRadius = bounds.Size.x;
		float min = MathF.Abs( bounds.Mins.x );
		float max = MathF.Abs( bounds.Maxs.x );
		slider.SlideOffset = motion == GateMotion.Vertical
			? Vector3.Up * bounds.Maxs.z
			: Vector3.Forward * (min > max ? min : -max);
		slider.LiftAngle = min > max ? 90f : -90f;
		if ( motion == GateMotion.Vertical ) slider.TriggerRadius = MathF.Max( bounds.Size.x, bounds.Size.z );
	}

	protected override void OnStart() => closed = LocalTransform;

	protected override void OnFixedUpdate()
	{
		var collider = GetComponent<ModelCollider>();
		if ( collider != lastCollider )
		{
			lastCollider = collider;
			if ( collider.IsValid() ) collider.Static = false;
		}

		var start = GameObject.Parent is { } parent ? parent.WorldTransform.ToWorld( closed ) : closed;
		var center = start.PointToWorld( Center );
		float radius = TriggerRadius * MathF.Abs( start.Scale.x );
		if ( HasApproach( center, radius ) ) holdOpen = CloseDelay;
		else holdOpen -= Time.Delta;

		float step = OpenRate * Time.Delta;
		float next = holdOpen > 0 ? MathF.Min( 1, fraction + step ) : MathF.Max( 0, fraction - step );
		if ( next == fraction ) return;
		fraction = next;
		if ( Motion == GateMotion.Barrier )
			LocalRotation = closed.Rotation * Rotation.FromAxis( Vector3.Left, LiftAngle * fraction );
		else
			LocalPosition = closed.PointToWorld( SlideOffset * fraction );
	}

	bool HasApproach( Vector3 center, float radius )
	{
		float radiusSquared = radius * radius;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			var position = player.WorldPosition;
			if ( center.DistanceSquared( position ) <= radiusSquared ) return true;

			if ( player.GetComponentInParent<BaseChair>() is not { } seat ||
				seat.GetComponentInParent<Rigidbody>() is not { } vehicle ) continue;
			var lead = (vehicle.Velocity / OpenRate).ClampLength( MaxLookAhead );
			var closest = new Line( position, position + lead ).ClosestPoint( center );
			if ( closest.DistanceSquared( center ) <= radiusSquared ) return true;
		}
		return false;
	}
}
