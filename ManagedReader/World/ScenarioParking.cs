using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static GtaV.ManagedReader.MetaResource;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal readonly record struct ScenarioParkingRule( uint Type, uint ModelSet, uint RequiredMap, byte StartHour, byte EndHour, float Probability )
{
	internal bool IsActive( int hour ) => StartHour == EndHour ||
		(StartHour < EndHour ? hour >= StartHour && hour < EndHour : hour >= StartHour || hour < EndHour);
}

internal static class ScenarioParking
{
	internal sealed record Region( uint File, NumericsVector3 Min, NumericsVector3 Max, VehicleGenerator[] Points );

	static readonly uint RegionType = PsoResource.Hash( "CScenarioPointRegion" );
	static readonly uint PointType = PsoResource.Hash( "CScenarioPoint" );
	static readonly uint None = ArchiveIndex.HashName( "none" );
	static readonly HashSet<uint> ParkingTypes = new()
	{
		ArchiveIndex.HashName( "WORLD_VEHICLE_EMPTY" ),
		ArchiveIndex.HashName( "WORLD_VEHICLE_PARK_PARALLEL" ),
		ArchiveIndex.HashName( "WORLD_VEHICLE_PARK_PERPENDICULAR_NOSE_IN" ),
		ArchiveIndex.HashName( "PARK_VEHICLE" )
	};

	internal static Region[] Read( ArchiveIndex index, ArchiveContent content, Action<string> warn )
	{
		if ( index.Find( ArchiveIndex.HashName( "sp_manifest" ), ".ymt" ) is not { } manifestFile ) return [];
		var manifest = new PsoResource( content.Extract( manifestFile ) );
		var root = manifest.Root;
		var groups = manifest.Array( root, PsoResource.Hash( "Groups" ) );
		var enabled = new HashSet<uint>();
		for ( int i = 0; i < groups.Count; i++ )
		{
			var group = manifest.ObjectAt( groups, i );
			if ( manifest.GetInteger( group, PsoResource.Hash( "EnabledByDefault" ) ) == 1 )
				enabled.Add( manifest.GetHash( group, PsoResource.Hash( "Name" ) ) );
		}

		var regions = manifest.Array( root, PsoResource.Hash( "RegionDefs" ) );
		var files = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < index.Files.Length; i++ )
		{
			ref readonly var file = ref index.Files[i];
			if ( file.Extension == ".ymt" && index.Ranks[file.Rank].Active &&
				(file.Directory == "levels/gta5/scenario" || file.Directory == "x64/levels/gta5/scenario") )
				files[file.Stem] = i;
		}

		var result = new List<Region>();
		for ( int i = 0; i < regions.Count; i++ )
		{
			var def = manifest.ObjectAt( regions, i );
			string name = Path.GetFileName( manifest.GetString( def, PsoResource.Hash( "Name" ) ) );
			if ( !files.TryGetValue( name, out int file ) ) continue;
			try
			{
				var points = ReadRegion( content.Extract( index.Files[file] ), enabled );
				if ( points.Length == 0 ) continue;
				var min = points[0].Position;
				var max = min;
				foreach ( var point in points )
				{
					min = NumericsVector3.Min( min, point.Position );
					max = NumericsVector3.Max( max, point.Position );
				}
				result.Add( new( (uint)file, min, max, points ) );
			}
			catch ( Exception e ) when ( e is InvalidDataException or IOException or ArgumentException or OverflowException )
			{
				warn( $"GTA scenario region {name}: {e.Message}" );
			}
		}
		return result.ToArray();
	}

	static VehicleGenerator[] ReadRegion( byte[] bytes, HashSet<uint> enabled )
	{
		using var resource = new RscResource( bytes );
		var meta = new MetaResource( resource );
		var root = meta.Root( RegionType, 376 );
		var pointDescriptor = root[24..];
		if ( meta.ArrayType( pointDescriptor ) != PointType ) return [];
		int stride = meta.StructSize( PointType, 64 );
		if ( stride < 64 ) throw new InvalidDataException( "Truncated GTA scenario point." );
		var points = meta.Array( pointDescriptor, stride );
		var types = meta.Array( root[280..], sizeof(uint) );
		var sets = meta.Array( root[312..], sizeof(uint) );
		var groups = meta.Array( root[328..], sizeof(uint) );
		var requiredMaps = meta.Array( root[360..], sizeof(uint) );
		var result = new List<VehicleGenerator>();
		for ( int offset = 0; offset < points.Length; offset += stride )
		{
			var point = points.Slice( offset, stride );
			uint type = Lookup( types, point[21] );
			uint group = Lookup( groups, Short( point, 32 ) );
			uint pointFlags = Word( point, 36 );
			const uint IneligibleFlags = (1u << 1) | (1u << 10) | (1u << 16);
			if ( !ParkingTypes.Contains( type ) || point[23] != 0 || (pointFlags & IneligibleFlags) != 0 ||
				Short( point, 32 ) != 0 && !enabled.Contains( group ) ) continue;
			if ( point[26] > 2 || point[27] > 24 || point[28] > 24 ) continue;

			var position = Vector( point, 48 );
			float heading = Float( point, 60 );
			if ( !float.IsFinite( position.X ) || !float.IsFinite( position.Y ) ||
				!float.IsFinite( position.Z ) || !float.IsFinite( heading ) ) continue;
			uint flags = point[26] switch { 1 => 1u << 9, 2 => 1u << 10, _ => 0 };
			if ( (pointFlags & (1u << 24)) != 0 ) flags |= 1;
			uint modelSet = Lookup( sets, point[22] );
			uint requiredMap = Lookup( requiredMaps, point[24] );
			if ( point[22] is not (0 or 255) && modelSet == 0 || point[24] is not (0 or 255) && requiredMap == 0 ) continue;
			float probability = point[25] == 0 ? 1f : Math.Min( point[25] * 0.05f, 1f );
			result.Add( new( position, -5 * MathF.Sin( heading ), 5 * MathF.Cos( heading ), 3, 0, flags, 0, -1 )
			{
				Scenario = new( type, modelSet, requiredMap, point[27], point[28], probability )
			} );
		}
		return result.ToArray();
	}

	static uint Lookup( ReadOnlySpan<byte> values, int index )
	{
		uint value = index < values.Length / sizeof(uint) ? Word( values, index * sizeof(uint) ) : 0;
		return value == None ? 0 : value;
	}
}
