using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Sandbox;

namespace GtaV;

internal sealed class LodFades
{
	const double DurationSeconds = 0.25;
	const double MaxStepSeconds = 1.0 / 30.0;
	readonly PlacementHierarchy placements;
	readonly Dictionary<GameObject, Fade> active = new();
	readonly List<GameObject> finished = new();
	internal LodVisibility<(LodEntityId Id, GameObject Object, uint ActiveHours)> Visibility { get; }
	internal System.Action<LodEntityId> OnSelected { get; set; }
	internal bool Pending => active.Count != 0;
	internal bool IsTransitioning( GameObject obj ) => active.ContainsKey( obj );

	sealed class Fade( GameObject obj, bool incoming, LodEntityId id, uint activeHours )
	{
		readonly (ModelRenderer Renderer, float Alpha)[] renderers = obj.GetComponentsInChildren<ModelRenderer>( true ).Select( r => (r, r.Tint.a) ).ToArray();
		internal readonly bool Incoming = incoming;
		internal readonly LodEntityId Id = id;
		internal readonly uint ActiveHours = activeHours;
		internal long LastUpdate = Stopwatch.GetTimestamp();
		internal double Elapsed;
		internal bool Retired;

		internal void Apply( float weight )
		{
			foreach ( var (renderer, alpha) in renderers )
				if ( renderer.IsValid() ) renderer.Tint = renderer.Tint.WithAlpha( alpha * weight );
		}
	}

	internal LodFades( PlacementHierarchy placements )
	{
		this.placements = placements;
		Visibility = new( SetVisible, ShowReplacement );
	}

	void ShowReplacement( (LodEntityId Id, GameObject Object, uint ActiveHours) placement )
	{
		var obj = placement.Object;
		if ( !obj.IsValid() ) return;
		SetVisible( placement, true );
		placements.SetInstanced( obj, false );
		var fade = new Fade( obj, true, placement.Id, placement.ActiveHours );
		active.Add( obj, fade );
		fade.Apply( 0 );
	}

	void SetVisible( (LodEntityId Id, GameObject Object, uint ActiveHours) placement, bool visible )
	{
		var (id, obj, hours) = placement;
		if ( !obj.IsValid() ) return;
		if ( visible ) OnSelected?.Invoke( id );
		if ( placements.IsVisible( id, obj ) == visible )
		{
			if ( !visible && !active.ContainsKey( obj ) ) placements.Display( obj, false );
			return;
		}

		if ( visible )
		{
			if ( active.Remove( obj, out var previous ) ) previous.Apply( 1 );
			placements.SetVisible( id, obj, true );
			return;
		}

		placements.SetVisible( id, obj, false, fadingOut: true );
		if ( active.Remove( obj, out var interrupted ) ) interrupted.Apply( 1 );
		placements.SetInstanced( obj, false );
		var fade = new Fade( obj, false, id, hours );
		active.Add( obj, fade );
	}

	internal void RemoveInactiveFades( uint hourBit )
	{
		foreach ( var (obj, fade) in active )
		{
			if ( (fade.ActiveHours & hourBit) != 0 ) continue;
			finished.Add( obj );
			if ( !obj.IsValid() ) continue;
			if ( fade.Retired ) Retire( obj );
			else
			{
				fade.Apply( 1 );
				placements.SetVisible( fade.Id, obj, false );
			}
		}
		foreach ( var obj in finished ) active.Remove( obj );
		finished.Clear();
	}

	internal bool RetireAfterFade( GameObject obj )
	{
		if ( !active.TryGetValue( obj, out var fade ) ) return false;
		fade.Retired = true;
		return true;
	}

	internal void Update()
	{
		if ( active.Count == 0 || MountRendering.ShouldDeferFrameOutput ) return;
		var now = Stopwatch.GetTimestamp();
		foreach ( var (obj, fade) in active )
		{
			var step = Stopwatch.GetElapsedTime( fade.LastUpdate, now ).TotalSeconds;
			fade.LastUpdate = now;
			fade.Elapsed += System.Math.Min( step, MaxStepSeconds );
			if ( obj.IsValid() && fade.Elapsed < DurationSeconds )
			{
				float progress = (float)(2 * fade.Elapsed / DurationSeconds);
				fade.Apply( fade.Incoming ? System.Math.Min( 1, progress ) : System.Math.Min( 1, 2 - progress ) );
				continue;
			}
			if ( obj.IsValid() )
			{
				if ( fade.Retired ) Retire( obj );
				else
				{
					if ( fade.Incoming ) placements.SetInstanced( obj, true );
					else placements.Display( obj, false );
					fade.Apply( 1 );
				}
			}
			finished.Add( obj );
		}
		foreach ( var obj in finished ) active.Remove( obj );
		finished.Clear();
	}

	internal void Reacquire( GameObject obj )
	{
		if ( active.TryGetValue( obj, out var fade ) ) fade.Retired = false;
	}

	void Retire( GameObject obj )
	{
		if ( !placements.Release( obj, physics: false ) ) obj.Destroy();
	}

	internal void Dispose()
	{
		foreach ( var (obj, fade) in active )
			if ( fade.Retired && obj.IsValid() ) Retire( obj );
		active.Clear();
	}
}
