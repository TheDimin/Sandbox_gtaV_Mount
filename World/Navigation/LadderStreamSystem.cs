using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

namespace GtaV;

internal sealed class LadderStreamSystem( PlacementCache maps, PlacementHierarchy placements ) : ISubStreamSystem
{
	const float Range = 5;
	const float SearchStep = 4;
	readonly Dictionary<WorldArea, List<Ladder>> loaded = new();
	readonly List<Ladder> interiors = new();
	HashSet<WorldArea> wanted = new();
	Queue<WorldArea> queue = new();
	WorldArea pending;
	Task<MapRecords> read;
	readonly FocusSet last = new();
	float wakeDistance;
	bool interiorAdded;
	int ladderModelVersion;
	public bool WorkReady => interiorAdded || ladderModelVersion != placements.LadderModelVersion || (read?.IsCompleted ?? queue.Count > 0);

	internal int LoadedMapCount => loaded.Count;
	internal int QueuedMapCount => queue.Count;
	internal bool MapReadPending => read is not null;

	internal float WakeDistance => wakeDistance;

	sealed class Ladder( Vector3 bottom, Vector3 top, LadderExtension definition, LodEntityId id, WorldEntity entity, GameObject obj )
	{
		internal GameObject Object = obj;

		internal float Update( PlacementHierarchy placements, IReadOnlyList<Vector3> focuses )
		{
			var axis = top - bottom;
			float distance = float.PositiveInfinity;
			foreach ( var focus in focuses )
			{
				float along = axis.LengthSquared > 0 ? Math.Clamp( (focus - bottom).Dot( axis ) / axis.LengthSquared, 0, 1 ) : 0;
				distance = MathF.Min( distance, focus.Distance( bottom + along * axis ) );
			}
			if ( definition is not null && !placements.IsLadderModelReady( id ) )
				Release( placements );
			else
			{
				bool near = distance < Range;
				if ( near && Object is null ) Object = placements.AddLadder( id, entity, definition );
				if ( Object.IsValid() && Object.Enabled != near ) Object.Enabled = near;
			}
			return MathF.Abs( distance - Range );
		}

		internal void Release( PlacementHierarchy placements )
		{
			if ( Object is not null ) placements.ReleaseLadder( id, Object );
			Object = null;
		}
	}

	internal void TrackInterior( GameObject child, float height )
	{
		var half = Vector3.Up * (height * 0.5f);
		var bottom = child.WorldTransform.PointToWorld( -half ) / PacketReader.UnitsPerMetre;
		var top = child.WorldTransform.PointToWorld( half ) / PacketReader.UnitsPerMetre;
		interiorAdded = true;
		interiors.Add( new( bottom, top, null, default, default, child ) );
	}

	public void Update( WorldCatalog catalog, IReadOnlyList<Vector3> focuses )
	{
		ladderModelVersion = placements.LadderModelVersion;
		if ( last.UpdateQuery( focuses, SearchStep ) )
		{
			wanted = last.Query( catalog.Maps, Range + SearchStep );
			foreach ( var map in loaded.Keys.Where( x => !wanted.Contains( x ) ).ToArray() ) Release( map );
			queue = new( wanted.Where( x => !loaded.ContainsKey( x ) && x != pending )
				.OrderBy( x => last.DistanceSquared( x.Entities ) ) );
		}

		if ( read?.IsCompleted == true )
		{
			if ( read.IsFaulted ) WorldSession.StreamingLog.Warning( read.Exception );
			if ( wanted.Contains( pending ) )
			{
				var ladders = new List<Ladder>();
				if ( read.IsCompletedSuccessfully )
				{
					var entities = read.Result.Entities;
					for ( int i = 0; i < entities.Length; ++i )
					{
						var entity = entities[i];
						foreach ( var extension in entity.Extensions )
						{
							if ( extension is not LadderExtension ladder ) continue;
							var t = entity.Transform;
							var a = t.PointToWorld( ladder.Bottom * PacketReader.UnitsPerMetre ) / PacketReader.UnitsPerMetre;
							var b = t.PointToWorld( ladder.Top * PacketReader.UnitsPerMetre ) / PacketReader.UnitsPerMetre;
							ladders.Add( new( a, b, ladder, new( pending.Name, i ), entity, null ) );
						}
					}
				}
				loaded.Add( pending, ladders );
			}
			else maps.Release( pending.File );
			read = null;
			pending = null;
		}
		if ( read is null && queue.TryDequeue( out pending ) ) read = maps.Acquire( pending.File );

		interiorAdded = false;
		wakeDistance = SearchStep;
		for ( int i = 0; i < focuses.Count; i++ )
			wakeDistance = MathF.Min( wakeDistance, MathF.Max( 0, SearchStep - focuses[i].Distance( last[i] ) ) );
		foreach ( var ladders in loaded.Values )
			foreach ( var ladder in ladders ) wakeDistance = MathF.Min( wakeDistance, ladder.Update( placements, focuses ) );
		for ( int i = interiors.Count - 1; i >= 0; i-- )
		{
			var ladder = interiors[i];
			if ( !ladder.Object.IsValid() ) interiors.RemoveAt( i );
			else wakeDistance = MathF.Min( wakeDistance, ladder.Update( placements, focuses ) );
		}
	}

	void Release( WorldArea map )
	{
		foreach ( var ladder in loaded[map] ) ladder.Release( placements );
		loaded.Remove( map );
		maps.Release( map.File );
	}

	internal void ClearFocus()
	{
		if ( last.Count > 0 || read is not null || loaded.Count > 0 )
		{
			foreach ( var map in loaded.Keys.ToArray() ) Release( map );
			wanted.Clear();
			queue.Clear();
			if ( read is not null ) maps.Release( pending.File );
			read = null;
			pending = null;
			last.Clear();
		}
		foreach ( var ladder in interiors )
			if ( ladder.Object.IsValid() ) ladder.Object.Enabled = false;
	}

	public void Dispose()
	{
		ClearFocus();
		interiors.Clear();
	}
}
