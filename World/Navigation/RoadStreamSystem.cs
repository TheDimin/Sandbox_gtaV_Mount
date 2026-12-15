using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal sealed partial class RoadStreamSystem( MountArchive archive, Scene scene ) : IGtaRoadNetwork, IDisposable
{
	const int GridSize = 32;
	const int RegionCount = GridSize * GridSize;
	const float WorldMin = -8192;
	const float RegionSize = 512;
	const float RegionRadius = RegionSize * 0.5f * 1.41421356f;
	const float PlayerRange = 1765;
	const float VehicleRange = 300;
	const int LoadBatchSize = 8;

	readonly float[] wanted = new float[RegionCount];
	readonly bool[] missing = new bool[RegionCount];
	readonly PackedRoadRegion[] resident = new PackedRoadRegion[RegionCount];
	PackedRoadRegion[] snapshot = new PackedRoadRegion[RegionCount];
	long streamingInterval = -1;
	long revision;
	Task<ReadResult[]> reading;
	bool disposed;

	readonly record struct ReadResult( int Id, PackedRoadRegion Region, string Error );

	public long Revision => Volatile.Read( ref revision );

	public bool ContainsRegion( int region ) =>
		(uint)region < RegionCount && Volatile.Read( ref snapshot )[region] is not null;

	internal void Update( IReadOnlyList<Vector3> foci, Vector3? camera )
	{
		if ( disposed ) return;
		bool changed = false;
		long interval = Environment.TickCount64 >> 9;
		if ( interval != streamingInterval )
		{
			streamingInterval = interval;
			Array.Fill( wanted, float.PositiveInfinity );
			foreach ( var focus in foci ) Mark( focus, PlayerRange );
			if ( foci.Count == 0 && camera is { } eye ) Mark( eye, PlayerRange );
			foreach ( var driver in scene.GetAllComponents<GtaRoadDriver>() )
				if ( driver.Active && !driver.IsProxy && driver.HasDestination && !driver.HasArrived )
					Mark( driver.WorldPosition / PacketReader.UnitsPerMetre, VehicleRange );

			for ( int i = 0; i < resident.Length; ++i )
			{
				if ( resident[i] is null || float.IsFinite( wanted[i] ) ) continue;
				resident[i] = null;
				changed = true;
			}
		}

		if ( reading?.IsCompleted == true )
		{
			if ( reading.IsCompletedSuccessfully )
			{
				foreach ( var result in reading.Result )
				{
					if ( result.Error is not null )
						WorldSession.StreamingLog.Warning( $"GTA road region {result.Id}: {result.Error}" );
					if ( result.Region is not { VehicleNodeCount: > 0 } ) missing[result.Id] = true;
					else if ( float.IsFinite( wanted[result.Id] ) )
					{
						resident[result.Id] = result.Region;
						changed = true;
					}
				}
			}
			else _ = reading.Exception;
			reading = null;
		}

		if ( changed )
		{
			Volatile.Write( ref snapshot, (PackedRoadRegion[])resident.Clone() );
			Interlocked.Increment( ref revision );
		}
		if ( reading is null ) StartReads();
	}

	void Mark( Vector3 centre, float radius )
	{
		if ( !float.IsFinite( centre.x ) || !float.IsFinite( centre.y ) ) return;
		int left = Coordinate( centre.x - radius ), right = Coordinate( centre.x + radius );
		int bottom = Coordinate( centre.y - radius ), top = Coordinate( centre.y + radius );
		float maxDistance = (radius + RegionRadius) * (radius + RegionRadius);
		for ( int y = bottom; y <= top; ++y )
		for ( int x = left; x <= right; ++x )
		{
			float midY = WorldMin + (y + 0.5f) * RegionSize;
			if ( midY < -3600 ) continue;
			float dx = WorldMin + (x + 0.5f) * RegionSize - centre.x;
			float dy = midY - centre.y;
			float distance = dx * dx + dy * dy;
			int id = x + y * GridSize;
			if ( distance < maxDistance ) wanted[id] = MathF.Min( wanted[id], distance );
		}
	}

	void StartReads()
	{
		Span<int> ids = stackalloc int[LoadBatchSize];
		Span<float> priorities = stackalloc float[LoadBatchSize];
		int count = 0;
		for ( int id = 0; id < RegionCount; ++id )
		{
			float priority = wanted[id];
			if ( missing[id] || resident[id] is not null || !float.IsFinite( priority ) ) continue;
			int insert = count;
			while ( insert > 0 && priorities[insert - 1] > priority ) --insert;
			if ( insert >= LoadBatchSize ) continue;
			count = Math.Min( count + 1, LoadBatchSize );
			for ( int i = count - 1; i > insert; --i )
			{
				ids[i] = ids[i - 1];
				priorities[i] = priorities[i - 1];
			}
			ids[insert] = id;
			priorities[insert] = priority;
		}
		if ( count == 0 ) return;

		int[] batch = ids[..count].ToArray();
		reading = Task.Run( () =>
		{
			var loaded = new ReadResult[batch.Length];
			for ( int i = 0; i < batch.Length; ++i )
			{
				int id = batch[i];
				try { loaded[i] = new( id, archive.ReadRoadRegion( id ), null ); }
				catch ( Exception e ) when ( e is IOException or InvalidDataException or ObjectDisposedException )
				{
					loaded[i] = new( id, null, e.Message );
				}
			}
			return loaded;
		} );
	}

	static int Coordinate( float position ) =>
		(int)Math.Clamp( MathF.Floor( (position - WorldMin) / RegionSize ), 0, GridSize - 1 );

	public void Dispose()
	{
		disposed = true;
		Array.Clear( resident );
		Volatile.Write( ref snapshot, new PackedRoadRegion[RegionCount] );
		Interlocked.Increment( ref revision );
		if ( reading is { } pending )
			_ = pending.ContinueWith( static task => { _ = task.Exception; }, CancellationToken.None,
				TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
		reading = null;
	}
}
