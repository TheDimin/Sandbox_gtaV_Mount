#if DEBUG
using System;
using System.Collections.Generic;
using System.Text;
using Sandbox;

namespace GtaV;

internal sealed partial class WorldSession
{
	[ConVar( "gtav_streaming_stall_errors", Help = "Log unmet GTA streaming demand after the view stays within 10 m for four seconds." )]
	internal static bool StreamingStallErrors { get; set; }

	const int StallSampleDelaySeconds = 4;
	const long StallSampleDelayMs = StallSampleDelaySeconds * 1000L;
	readonly HashSet<string> reportedStalls = new();
	Vector3? stallAnchor;
	long nextStallSample;

	void CheckStationaryStreaming( Vector3? camera, IReadOnlyList<Vector3> focuses )
	{
		if ( camera is null && focuses.Count > 0 ) camera = focuses[0];
		if ( !StreamingStallErrors || camera is null || LoadingScreen.IsVisible )
		{
			stallAnchor = null;
			return;
		}

		var position = camera.Value / PacketReader.UnitsPerMetre;
		long now = Environment.TickCount64;
		if ( stallAnchor is not { } anchor || anchor.DistanceSquared( position ) > 100f )
		{
			stallAnchor = position;
			nextStallSample = now + StallSampleDelayMs;
			reportedStalls.Clear();
			return;
		}
		if ( now < nextStallSample ) return;
		nextStallSample = now + StallSampleDelayMs;

		var issues = new Dictionary<string, string>();
		if ( !requestedCatalog.IsCompletedSuccessfully )
			issues["catalog"] = $"World catalog: {requestedCatalog.Status}. {requestedCatalog.Exception?.GetBaseException().Message}";
		render?.CollectUnfinishedDemand( "Render", issues );
		render?.CollectBlockedLods( issues );
		props.CollectUnfinishedDemand( "Prop collision", issues );
		physics.CollectUnfinishedDemand( issues );

		int unreadyFocuses = 0;
		bool collisionCatalogReady = CollisionCatalogReady;
		var collisionReasons = new HashSet<string>();
		foreach ( var focus in focuses )
		{
			var metres = focus / PacketReader.UnitsPerMetre;
			var readiness = collisionCatalogReady ? physics.GetReadiness( metres ) : (WorldCollisionReadiness?)null;
			if ( readiness == WorldCollisionReadiness.Ready ) continue;
			unreadyFocuses++;
			var reason = readiness?.ToString() ?? "CatalogPending";
			if ( collisionReasons.Add( reason ) )
				issues[$"collision-focus-{reason}"] = $"World collision focus at {metres:F1} m: {reason}.";
		}
		if ( unreadyFocuses > 0 || physics.PendingAreaCount > 0 || physics.QueuedChunkCount > 0 )
			issues["collision"] = $"World collision: {unreadyFocuses}/{focuses.Count} focus points unready, {physics.DecodedAreaCount}/{physics.WantedAreaCount} areas decoded, {physics.PendingAreaCount} area reads, {physics.QueuedChunkCount} chunks queued.";
		if ( navigation.ReadPending || navigation.RequestCount > 0 )
			issues["navigation"] = $"Navigation: {navigation.ResidentCount} tiles resident, {navigation.RequestCount} requested, read pending: {navigation.ReadPending}.";
		if ( ladders.QueuedMapCount > 0 || ladders.MapReadPending )
			issues["ladders"] = $"Ladders: {ladders.LoadedMapCount} maps loaded, {ladders.QueuedMapCount} queued, read pending: {ladders.MapReadPending}.";
		if ( vehicles.QueuedAreaCount > 0 || vehicles.MapReadPending || vehicles.VehicleReadPending )
			issues["vehicles"] = $"Vehicles: {vehicles.LoadedAreaCount} areas loaded, {vehicles.QueuedAreaCount} queued, area read pending: {vehicles.MapReadPending}, vehicle stage: {vehicles.VehicleRequestStage}.";
		if ( vehicles.ParkingCollisionWait is { } parking ) issues["parking-collision"] = parking;
		if ( pendingWater.Count > 0 )
			issues["water"] = $"Water: {waterBodies.Count} regions active, {pendingWater.Count} queued.";
		if ( reflectionProbes?.AwaitingCoverageCount > 0 )
			issues["reflections"] = $"Reflections: {reflectionProbes.AwaitingCoverageCount} local probes waiting for geometry.";

		reportedStalls.RemoveWhere( key => !issues.ContainsKey( key ) );
		StringBuilder report = null;
		foreach ( var (key, issue) in issues )
		{
			if ( !reportedStalls.Add( key ) ) continue;
			report ??= new StringBuilder().AppendLine( $"GTA streaming has unmet demand after {StallSampleDelaySeconds} seconds within 10 m of {anchor:F1} m." );
			report.AppendLine( issue );
		}
		if ( report is not null ) StreamingLog.Info( report.ToString() );
	}
}

internal sealed partial class RenderStreamSystem
{
	internal void CollectBlockedLods( Dictionary<string, string> issues )
	{
		foreach ( var (parent, distance) in groupDemand )
		{
			if ( !fades.Visibility.IsSelected( parent ) ||
				!residentMaps.TryGetValue( parent.Map, out var map ) || (uint)parent.Index >= loaded[map].Length ) continue;
			var entity = loaded[map][parent.Index];
			float discoveryRange = ChildMapDiscoveryRange( entity );
			if ( RequiredOnly || entity.Children == 0 || discoveryRange <= 0 || distance > discoveryRange * discoveryRange ||
				RequiredCoverageReady( parent, entity.Children ) ) continue;

			siblings.TryGetValue( parent, out var group );
			int known = group?.Count ?? 0;
			int ready = 0, inactive = 0, optional = 0, missing = 0;
			var examples = new StringBuilder();
			if ( group is not null )
			{
				foreach ( var child in group )
				{
					var member = loaded[child.Map][child.Index];
					if ( (member.ActiveHours & hourBit) == 0 ) { inactive++; continue; }
					if ( fades.Visibility.IsResident( new( child.Map.Name, child.Index ) ) ) { ready++; continue; }
					if ( IsOptionalLodProp( member ) ) { optional++; continue; }
					if ( missing++ >= 4 ) continue;
					examples.AppendLine( $"  {DescribeMap( child.Map )}[{child.Index}] {member.ModelPath} (LOD {member.Level}): {UnreadyPlacementState( child )}." );
				}
			}
			if ( missing == 0 && known == entity.Children && (optional == 0 || ready == 0) ) continue;

			var report = new StringBuilder();
			report.AppendLine( $"{DescribeMap( map )}[{parent.Index}] {entity.ModelPath} (LOD {entity.Level}) is still selected. " +
				$"Authored children: {entity.Children}. Known: {known}. Active and ready: {ready}. Inactive at this hour: {inactive}. " +
				$"Optional and pending: {optional}. Required and pending: {missing}." );
			if ( known != entity.Children )
			{
				report.AppendLine( $"  Child record count differs from the authored count by {Math.Abs( (long)entity.Children - known )}." );
				float demandDistance = MathF.Sqrt( distance );
				report.AppendLine( $"  Demand distance: {demandDistance:F0} m. Child map discovery range: {discoveryRange:F0} m." );
				AppendChildMapStates( report, parent );
			}
			report.Append( examples );
			if ( missing > 4 ) report.AppendLine( $"  {missing - 4} more required children are pending." );
			issues[$"lod:{parent.Map:X8}:{parent.Index}"] = report.ToString();
		}
	}

	void AppendChildMapStates( StringBuilder report, LodEntityId parent )
	{
		if ( ChildMapCandidates( parent ) is not { Count: > 0 } candidates )
		{
			report.AppendLine( "  No external child maps in the active catalog." );
			return;
		}
		int unloaded = 0;
		foreach ( var candidate in candidates )
		{
			if ( loaded.ContainsKey( candidate ) ) continue;
			if ( unloaded++ < 4 ) report.AppendLine( $"  Child map {DescribeMap( candidate )}: {MapRecordState( candidate )}." );
		}
		report.AppendLine( $"  External child maps loaded: {candidates.Count - unloaded}/{candidates.Count}." );
	}

	string DescribeMap( WorldArea map ) => $"{Mount.MapNames.GetValueOrDefault( map.File, "unknown YMAP" )} ({map.File:X8})";
}
#endif
