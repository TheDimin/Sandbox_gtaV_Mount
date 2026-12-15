#if GTAV_STOCK_ENGINE
using System;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Threading;

using Sandbox;

namespace GtaV;

internal readonly record struct GtaRoadWaypoint( uint Node, Vector3 Position );
internal sealed record GtaRoadRoute( GtaRoadWaypoint[] Points, bool Complete );

internal interface IGtaRoadNetwork
{
	long Revision { get; }
	GtaRoadRoute FindRoute( Vector3 start, Vector3 forward, Vector3 target, CancellationToken cancellation );
	bool ContainsRegion( int region );
}

internal static class GtaRoadNavigation
{
	static readonly ConditionalWeakTable<Scene, IGtaRoadNetwork> Sources = new();

	internal static IGtaRoadNetwork Get( Scene scene ) => Sources.TryGetValue( scene, out var source ) ? source : null;

	internal static void Attach( Scene scene, IGtaRoadNetwork network )
	{
		Sources.Remove( scene );
		Sources.Add( scene, network );
	}

	internal static void Detach( Scene scene, IGtaRoadNetwork network )
	{
		if ( Get( scene ) == network ) Sources.Remove( scene );
	}
}

#endif
