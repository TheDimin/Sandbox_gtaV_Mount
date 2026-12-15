using System;
using System.Collections.Generic;
using Sandbox;

namespace GtaV;

internal sealed class WorldReflectionProbes( GameObject root ) : IDisposable
{
	[ConVar( "gtav_local_reflections", Help = "Capture nearby GTA geometry for off-screen reflections." )]
	public static bool Enabled { get; set; } = true;

	const int MaxProbes = 3;
	const float Units = PacketReader.UnitsPerMetre;
	const float Spacing = 24 * Units;
	const float Retention = 110 * Units;
	const string ProbeTag = "gtav-local-reflection-probe";
	static readonly BBox Influence = new( new Vector3( -42, -42, -14 ) * Units, new Vector3( 42, 42, 14 ) * Units );
	readonly List<EnvmapProbe> probes = new( MaxProbes );
	readonly HashSet<EnvmapProbe> awaitingCoverage = new();
	float nextCheck;
	float nextCapture;
	float? missingSince;
	EnvmapProbe requested;

	internal int ProbeCount => probes.Count;
	internal int AwaitingCoverageCount => awaitingCoverage.Count;

	internal void Update( Vector3? camera, bool hasGeometry, bool coveragePending, bool prioritizingArrival )
	{
		if ( !Enabled || !Graphics.IsAvailable || camera is not { } eye )
		{
			Dispose();
			return;
		}
		if ( LoadingScreen.IsVisible || prioritizingArrival ) return;

		var now = RealTime.Now;
		if ( now < nextCheck ) return;
		nextCheck = now + 0.2f;

		var nearestDistance = float.PositiveInfinity;
		EnvmapProbe nearest = null;
		var furthest = 0f;
		int eviction = 0;
		for ( int i = probes.Count - 1; i >= 0; --i )
		{
			var probe = probes[i];
			if ( !probe.IsValid() || eye.DistanceSquared( probe.WorldPosition ) > Retention * Retention )
			{
				Remove( i );
				continue;
			}

			var offset = eye - probe.WorldPosition;
			offset.z *= 3;
			var distance = offset.LengthSquared;
			if ( distance < nearestDistance )
			{
				nearestDistance = distance;
				nearest = probe;
			}
			if ( distance <= furthest ) continue;
			furthest = distance;
			eviction = i;
		}

		bool canCapture = hasGeometry && now >= nextCapture && requested is not { IsValid: true, Dirty: true };
		if ( nearestDistance <= Spacing * Spacing )
		{
			missingSince = null;
			if ( canCapture && !coveragePending && awaitingCoverage.Remove( nearest ) )
			{
				nearest.Dirty = true;
				requested = nearest;
				nextCapture = now + 2;
			}
			return;
		}

		missingSince ??= now;
		if ( !canCapture || now - missingSince.Value < (coveragePending ? 2.5f : 0.4f) ) return;

		if ( probes.Count == MaxProbes ) Remove( eviction );
		var obj = new GameObject( root, false, "GTA local reflection" )
		{
			Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Hidden,
			WorldTransform = new Transform( eye )
		};
		obj.Tags.Add( ProbeTag );
		var probeComponent = obj.Components.Create<EnvmapProbe>();
		probeComponent.Bounds = Influence;
		probeComponent.Feathering = -8 * Units;
		probeComponent.ZFar = 105 * Units;
		probeComponent.Priority = -4;
#if !GTAV_STOCK_ENGINE
		probeComponent.FastCaptureOnly = true;
#endif
		probeComponent.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
		probeComponent.RenderExcludeTags = new( [ProbeTag, "firstperson", "viewmodel"] );
		probes.Add( probeComponent );
		if ( coveragePending ) awaitingCoverage.Add( probeComponent );
		requested = probeComponent;
		obj.Enabled = true;
		nextCapture = now + 2;
		missingSince = null;
	}

	void Remove( int index )
	{
		var probe = probes[index];
		probes.RemoveAt( index );
		awaitingCoverage.Remove( probe );
		if ( probe.IsValid() ) probe.GameObject.Destroy();
	}

	public void Dispose()
	{
		while ( probes.Count > 0 ) Remove( probes.Count - 1 );
		requested = null;
		nextCheck = nextCapture = 0;
		missingSince = null;
	}
}
