using System.Collections.Generic;

namespace GtaV.ManagedReader;

internal readonly record struct VehiclePaintVariant(
	int Family, bool TiledSpecular = false, bool SpecularUv1 = false, bool ThirdLayer = false, bool Emissive = false )
{
	static readonly Dictionary<uint, VehiclePaintVariant> Effects = new( 17 );

	static VehiclePaintVariant()
	{
		Add( "1", new( 1 ) );
		Add( "1_enveff", new( 1, TiledSpecular: true ) );
		Add( "2", new( 2 ) );
		Add( "2_enveff", new( 2, TiledSpecular: true ) );
		Add( "3", new( 3, SpecularUv1: true ) );
		Add( "3_enveff", new( 3, TiledSpecular: true, SpecularUv1: true ) );
		Add( "3_lvr", new( 3, SpecularUv1: true, ThirdLayer: true ) );
		Add( "4", new( 4 ) );
		Add( "4_enveff", new( 4, TiledSpecular: true ) );
		Add( "4_emissive", new( 4, Emissive: true ) );
		Add( "5_enveff", new( 5, TiledSpecular: true ) );
		Add( "6", new( 6 ) );
		Add( "6_enveff", new( 6, TiledSpecular: true ) );
		Add( "7", new( 7, SpecularUv1: true ) );
		Add( "7_enveff", new( 7, TiledSpecular: true, SpecularUv1: true ) );
		Add( "8", new( 8, TiledSpecular: true ) );
		Add( "9", new( 9, TiledSpecular: true ) );
	}

	static void Add( string suffix, VehiclePaintVariant variant ) =>
		Effects.Add( ArchiveIndex.HashName( "vehicle_paint" + suffix ), variant );

	internal static VehiclePaintVariant Find( uint effect ) => Effects.GetValueOrDefault( effect );
	internal bool Exists => Family != 0;
	internal bool FixedWideLobe => Family is 1 or 2 or 3 or 7;
	internal bool TiledDiffuse => Family >= 4;
	internal bool OverlayNormal => Family == 6;
	internal bool DirtNormal => Family is 8 or 9;
	internal bool MapPrimarySpecular => Exists && Family != 1;
	internal bool DirtUsesAuxiliaryUv => Family is 1 or 8 or 9;
}
