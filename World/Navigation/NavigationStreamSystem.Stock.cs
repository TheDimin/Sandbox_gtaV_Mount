#if GTAV_STOCK_ENGINE
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal sealed class NavigationStreamSystem( Scene scene ) : ISubStreamSystem
{
	const float CellSize = 2048;
	readonly HashSet<(int X, int Y)> built = [];
	Task generation;

	internal int ResidentCount => built.Count;
	internal int RequestCount => ReadPending ? 1 : 0;
	internal bool ReadPending => generation is { IsCompleted: false };
	public bool WorkReady => false;

	internal NavMeshArea TrackBlocker( GameObject obj, BBox bounds, Prop prop, ModelCollider collider ) => null;

	internal void UpdateBlockers() { }

	public void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		if ( !scene.NavMesh.IsEnabled || ReadPending ) return;
		if ( generation?.Exception is { } failure )
			WorldSession.StreamingLog.Warning( failure.GetBaseException().Message );
		generation = null;

		foreach ( var position in positions )
		{
			var cell = ((int)MathF.Floor( position.x / CellSize ), (int)MathF.Floor( position.y / CellSize ));
			if ( !built.Add( cell ) ) continue;
			generation = scene.NavMesh.GenerateTile( scene.PhysicsWorld, position );
			break;
		}
	}

	public void Dispose() => built.Clear();
}
#endif
