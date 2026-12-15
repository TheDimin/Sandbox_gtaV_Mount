using System.Collections.Generic;
using System.IO;
using Sandbox;
using Sandbox.Mounting;
using Sandbox.Volumes;
using RoomLighting = GtaV.ManagedReader.WorldMetadata.RoomLighting;

namespace GtaV;

internal sealed class InteriorRooms
{
	internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model, ManagedReader.DrawableAsset.Fixture[]> Fixtures = new();
	internal readonly record struct Emitter( Vector3 Position, float Strength );
	internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model, List<Emitter>> Emitters = new();
	readonly List<(GtaInteriorVisibility.Room Room, RoomLighting Lighting, int[] Objects)> rooms = new();
	readonly List<(GtaInteriorVisibility.Portal Portal, int[] Objects)> portals = new();
	readonly List<(string Name, int[] Locations, Placements.Placement[] Children)> sets = new();

	internal IEnumerable<Placements.Placement> Children
	{
		get
		{
			foreach ( var set in sets )
				foreach ( var child in set.Children ) yield return child;
		}
	}

	internal InteriorRooms( BinaryReader data )
	{
		int roomCount = data.ReadInt32();
		for ( int i = 0; i < roomCount; i++ )
			rooms.Add( (new() { Bounds = new( Point( data ), Point( data ) ) }, RoomLighting.Read( data ), ReadIndices( data )) );

		int portalCount = data.ReadInt32();
		for ( int i = 0; i < portalCount; i++ )
		{
			var portal = new GtaInteriorVisibility.Portal { From = data.ReadInt32(), To = data.ReadInt32() };
			int corners = data.ReadInt32();
			for ( int j = 0; j < corners; j++ ) portal.Corners.Add( Point( data ) );
			portals.Add( (portal, ReadIndices( data )) );
		}

		int setCount = data.ReadInt32();
		for ( int i = 0; i < setCount; i++ )
			sets.Add( (data.ReadUInt32().ToString( "x8" ), ReadIndices( data ), Placements.Read( data )) );
	}

	internal void Build( GtaMount host, GameObject root, Dictionary<int, GameObject> objects, System.Func<uint, PrefabFile> resolve )
	{
		var interior = root.AddComponent<GtaInteriorVisibility>();
		foreach ( var (room, lighting, indices) in rooms )
		{
			foreach ( var index in indices )
				if ( objects.TryGetValue( index, out var obj ) ) room.Objects.Add( obj );
			interior.Rooms.Add( room );
			int indexInInterior = interior.Rooms.Count - 1;
			if ( indexInInterior > 0 && !Application.IsDedicatedServer )
			{
				AlignRoomBounds( room, indexInInterior );
				AddRoomVolume( root, room, indexInInterior, lighting );
			}
		}

		foreach ( var (portal, indices) in portals )
		{
			foreach ( var index in indices )
			{
				if ( !objects.TryGetValue( index, out var obj ) ) continue;
				if ( (uint)portal.From < (uint)rooms.Count ) interior.Rooms[portal.From].Objects.Add( obj );
				if ( (uint)portal.To < (uint)rooms.Count ) interior.Rooms[portal.To].Objects.Add( obj );
			}
			interior.Portals.Add( portal );
		}

		foreach ( var (name, locations, children) in sets )
		{
			var set = new GameObject( root, false, name );
			Placements.Build( host, children, set, resolve, (index, child) =>
			{
				if ( index < locations.Length && (uint)locations[index] < (uint)rooms.Count )
					interior.Rooms[locations[index]].Objects.Add( child );
			} );
			interior.EntitySets.Add( name, set );
		}
	}

	void AlignRoomBounds( GtaInteriorVisibility.Room room, int index )
	{
		BBox? extent = null;
		bool displaced = false;
		foreach ( var (portal, _) in portals )
		{
			if ( portal.From != index && portal.To != index ) continue;
			if ( portal.Corners.Count < 3 ) continue;
			var center = Vector3.Zero;
			foreach ( var corner in portal.Corners )
			{
				center += corner;
				extent = extent?.AddPoint( corner ) ?? new BBox( corner, corner );
			}
			if ( !room.Bounds.Contains( center / portal.Corners.Count, PacketReader.UnitsPerMetre ) ) displaced = true;
		}
		if ( !displaced || extent is not { } bounds || room.Objects.Count == 0 ) return;
		var shell = rooms[0].Room.Bounds;
		foreach ( var obj in room.Objects )
		{
			if ( shell.Contains( obj.LocalPosition ) ) bounds = bounds.AddPoint( obj.LocalPosition );
		}
		var size = Vector3.Max( bounds.Size + Vector3.One * (0.3f * PacketReader.UnitsPerMetre), room.Bounds.Size );
		var half = size * 0.5f;
		var adjusted = new BBox( shell.ClosestPoint( bounds.Center - half ), shell.ClosestPoint( bounds.Center + half ) );
		if ( adjusted.Size.x > 0 && adjusted.Size.y > 0 && adjusted.Size.z > 0 ) room.Bounds = adjusted;
	}

	static void AddRoomVolume( GameObject root, GtaInteriorVisibility.Room room, int roomIndex, RoomLighting lighting )
	{
		if ( lighting.Exposure == 0 && lighting.Bloom == 0 && lighting.Up.W == 0 && lighting.Down.W == 0 ) return;
		var bounds = room.Bounds;
		var size = bounds.Size;
		float shortest = System.MathF.Min( size.x, System.MathF.Min( size.y, size.z ) );
		if ( !float.IsFinite( shortest ) || shortest <= 0 || !float.IsFinite( size.LengthSquared ) ) return;

		var obj = new GameObject( root, false, $"Room {roomIndex} post processing" );
		var volume = obj.AddComponent<PostProcessVolume>();
		volume.SceneVolume = new SceneVolume { Type = SceneVolume.VolumeTypes.Box, Box = bounds };
		volume.Priority = 10;
		volume.BlendDistance = System.MathF.Min( 0.5f * PacketReader.UnitsPerMetre, shortest * 0.25f );

		room.Lighting = obj;
		if ( lighting.Exposure != 0 )
			obj.AddComponent<Tonemapping>().ExposureCompensation = lighting.Exposure;
		if ( lighting.Bloom > 0 )
		{
			var bloom = obj.AddComponent<Bloom>();
			bloom.Strength = lighting.Bloom;
			bloom.Threshold = lighting.Threshold;
		}
		var upper = default(Emitter);
		var lower = default(Emitter);
		foreach ( var child in room.Objects )
		{
			if ( child.Tags.Has( "gta-reflection-proxy" ) ) continue;
			foreach ( var renderer in child.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( renderer.Model is not { } model || !Emitters.TryGetValue( model, out var sources ) ) continue;
				foreach ( var source in sources )
				{
					var position = root.WorldTransform.PointToLocal( renderer.WorldTransform.PointToWorld( source.Position ) );
					if ( !bounds.Contains( position, 4f ) ) continue;
					ref var candidate = ref (position.z >= bounds.Center.z ? ref upper : ref lower);
					if ( source.Strength > candidate.Strength ) candidate = new( position, source.Strength );
				}
			}
		}
		AddFill( lighting.Down, 0.28f, upper );
		AddFill( lighting.Up, -0.28f, lower );

		void AddFill( System.Numerics.Vector4 source, float height, Emitter fixture )
		{
			if ( source.W <= 0 || source.X + source.Y + source.Z <= 0 ) return;
			var node = new GameObject( obj, true, height > 0 ? "Ceiling fill" : "Floor fill" );
			node.LocalPosition = fixture.Strength > 0 ? Vector3.Lerp( fixture.Position, bounds.Center, 0.15f )
				: bounds.Center + Vector3.Up * (height * size.z);
			var light = node.AddComponent<PointLight>();
			light.LightColor = new Color( source.X, source.Y, source.Z );
			light.Intensity = System.MathF.Min( 2f, source.W * 6f );
			light.Radius = System.MathF.Min( size.Length * 0.55f, 8f * PacketReader.UnitsPerMetre );
			light.Shadows = false;
		}
	}

	static Vector3 Point( BinaryReader data ) => data.Vector() * PacketReader.UnitsPerMetre;

	static int[] ReadIndices( BinaryReader data )
	{
		int count = data.ReadInt32();
		if ( count < 0 || count > (data.BaseStream.Length - data.BaseStream.Position) / sizeof(int) )
			throw new InvalidDataException( "Invalid interior index count." );
		var indices = new int[count];
		for ( int i = 0; i < count; i++ ) indices[i] = data.ReadInt32();
		return indices;
	}
}
