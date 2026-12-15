using System;
using System.Collections.Generic;
using System.IO;
using static GtaV.ManagedReader.MetaResource;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal readonly record struct VehicleGenerator( NumericsVector3 Position, float OrientX, float OrientY, float Width, uint Model, uint Flags, uint Group, int PrimaryColor )
{
	internal ScenarioParkingRule? Scenario { get; init; }

	internal float Length => MathF.Sqrt( OrientX * OrientX + OrientY * OrientY );
	internal uint Rule => Flags >> 28;
	internal bool IgnoresDensity => (Flags & 3) != 0;
	internal bool LowPriority => (Flags & (1u << 11)) != 0;

	internal bool IsActive( int hour, bool multiplayer )
	{
		if ( Scenario is { } scenario && !scenario.IsActive( hour ) ) return false;
		const uint Day = 1 << 5, Night = 1 << 6;
		const uint SinglePlayer = 1 << 9, NetworkPlayer = 1 << 10;
		const uint Emergency = (1 << 2) | (1 << 3) | (1 << 4);
		if ( (Flags & Emergency) != 0 ) return false;
		if ( (Flags & (SinglePlayer | NetworkPlayer)) != 0 && (Flags & (multiplayer ? NetworkPlayer : SinglePlayer)) == 0 ) return false;
		uint time = hour is > 6 and < 22 ? Day : Night;
		return (Flags & 1) != 0 || (Flags & (Day | Night)) == 0 || (Flags & time) != 0;
	}
}

internal sealed partial class WorldMetadata
{
	static readonly uint CarGenerator = ArchiveIndex.HashName( "CCarGen", lower: false );

	static int ReadPrimaryColor( ReadOnlySpan<byte> row )
	{
		int primary = Int( row, 52 );
		return (uint)primary < byte.MaxValue && (uint)Int( row, 56 ) < byte.MaxValue && (uint)Int( row, 60 ) < byte.MaxValue ? primary : -1;
	}

	internal VehicleGenerator[] ReadVehicleGenerators( in ArchiveIndex.FileEntry file )
	{
		using var resource = new RscResource( content.Extract( file ) );
		var meta = new MetaResource( resource );
		var map = meta.Root( MapData, 512 );
		var descriptor = map[240..];
		if ( !ArrayTypeIs( meta, descriptor, CarGenerator ) ) return [];
		var rows = StructuredArray( meta, descriptor, 80, out int stride );
		if ( stride < 72 ) throw new InvalidDataException( "Truncated YMAP car generator." );

		var generators = new List<VehicleGenerator>( rows.Length / stride );
		for ( int offset = 0; offset < rows.Length; offset += stride )
		{
			var row = rows.Slice( offset, stride );
			var generator = new VehicleGenerator( Vector( row, 16 ), Float( row, 32 ), Float( row, 36 ), Float( row, 40 ),
				Word( row, 44 ), Word( row, 48 ), Word( row, 68 ), ReadPrimaryColor( row ) );
			var position = generator.Position;
			if ( float.IsFinite( position.X ) && float.IsFinite( position.Y ) && float.IsFinite( position.Z )
				&& float.IsFinite( generator.Length ) && generator.Length >= MathF.Sqrt( 0.02f ) && float.IsFinite( generator.Width ) && generator.Width >= 0.1f )
				generators.Add( generator );
		}
		return generators.ToArray();
	}
}
