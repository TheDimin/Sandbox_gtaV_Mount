using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using static GtaV.ManagedReader.PsoResource;

namespace GtaV.ManagedReader;

internal sealed class VehicleAppearance( uint[] palette, string[] ramps = null, int[] metallicIds = null, VehiclePaint.Metallic?[] finishes = null )
{
	readonly Dictionary<uint, byte[][]> combinations = new();
	readonly Dictionary<uint, int> lightSettings = new();
	readonly Dictionary<uint, int> sirenSettings = new();
	internal VehicleLighting Lighting { get; private set; }
	internal VehicleLighting.Profile Lights( string model ) => Lighting.GetProfile( lightSettings.GetValueOrDefault( ArchiveIndex.HashName( model ) ) );
	internal VehicleLighting.Siren Siren( string model ) => Lighting.GetSiren( sirenSettings.GetValueOrDefault( ArchiveIndex.HashName( model ), -1 ) );

	internal static string GroupName( byte color ) => $"GTA Paint {color:D3}";

	internal static IEnumerable<(string Name, string Id, byte[] Colors)> PaintGroups( byte[][] combinations )
	{
		var variants = new Dictionary<byte, int>();
		foreach ( var row in combinations.DistinctBy( row => Convert.ToHexString( row ) ) )
		{
			byte primary = row[0];
			int variant = variants.GetValueOrDefault( primary ) + 1;
			variants[primary] = variant;
			string name = GroupName( primary );
			yield return variant == 1 ? (name, $"{primary}", row) : ($"{name} ({variant})", $"{primary}-{variant}", row);
		}
	}

	internal byte[][] Combinations( uint model ) => combinations.GetValueOrDefault( model ) ?? [];
	internal uint? WheelColor( byte[] row ) => PaintColor( row, 4 );

	internal string SpecularRamp( byte[] row ) =>
		row.Length > 2 && row[2] != byte.MaxValue && ramps is not null && row[2] < ramps.Length ? ramps[row[2]] : null;

	internal string DiffuseRamp( byte[] row, int slot ) => slot is >= 1 and <= 4 ? DiffuseRamp( ColorIndex( row, slot ) ) : null;

	internal string DiffuseRamp( int colorIndex ) =>
		ramps is not null && (uint)colorIndex < ramps.Length ? ramps[colorIndex] : null;

	static int ColorIndex( byte[] row, int slot )
	{
		int index = slot < 5 ? slot - 1 : slot - 2;
		if ( slot == 5 || (uint)index >= row.Length ) return -1;
		byte value = row[index];
		return value == byte.MaxValue ? -1 : value;
	}

	internal uint? PaintColor( byte[] row, int slot ) =>
		ColorIndex( row, slot ) is int index && (uint)index < palette.Length ? palette[index] : null;

	internal VehiclePaint.Metallic? MetallicFinish( byte[] row, int slot ) => MetallicFinish( ColorIndex( row, slot ) );

	internal VehiclePaint.Metallic? MetallicFinish( int colorIndex )
	{
		if ( metallicIds is null || finishes is null || (uint)colorIndex >= metallicIds.Length ) return null;
		int finish = metallicIds[colorIndex];
		return (uint)finish < finishes.Length ? finishes[finish] : null;
	}

	internal static VehicleAppearance Read( ArchiveIndex index, ArchiveContent content, Action<string> warn )
	{
		var basePalette = VehiclePaint.ReadPalette( index, content, out var baseMetallicIds, out var finishes );
		(uint Color, string Ramp, int MetallicId)[] gen9Palette = [];
		if ( basePalette.Length > 0 )
		{
			try
			{
				gen9Palette = VehiclePaint.ReadGen9Palette( index, content );
			}
			catch ( Exception e ) when ( e is InvalidDataException or IOException or System.Xml.XmlException or OverflowException )
			{
				warn( $"GTA Gen9 paint palette: {e.Message}" );
			}
		}
		var palette = basePalette.Concat( gen9Palette.Select( color => color.Color ) ).ToArray();
		var ramps = new string[palette.Length];
		for ( int i = 0; i < gen9Palette.Length; ++i ) ramps[basePalette.Length + i] = gen9Palette[i].Ramp;
		var metallicIds = baseMetallicIds.Concat( gen9Palette.Select( color => color.MetallicId ) ).ToArray();
		var result = new VehicleAppearance( palette, ramps, metallicIds, finishes ) { Lighting = VehicleLighting.Read( index, content, warn ) };
		var files = new List<ArchiveIndex.FileEntry>();
		foreach ( var file in index.Files )
			if ( file.Stem == "carvariations" && file.Extension is ".ymt" or ".meta" && index.Ranks[file.Rank].Active )
				files.Add( file );
		foreach ( var file in files.OrderBy( x => index.Ranks[x.Rank] ).ThenBy( x => x.ScanOrder ) )
		{
			try
			{
				byte[] bytes = content.Extract( file );
				if ( HasHeader( bytes ) ) result.ReadPso( bytes );
				else result.ReadXml( bytes );
			}
			catch ( Exception e ) when ( e is InvalidDataException or IOException or System.Xml.XmlException or OverflowException )
			{
				warn( $"GTA vehicle variations in {index.Archives[file.Archive].Path}/{file.Directory}: {e.Message}" );
			}
		}
		return result;
	}

	void ReadPso( byte[] bytes )
	{
		var pso = new PsoResource( bytes );
		var rows = pso.Array( pso.Root, Hash( "variationData" ) );
		for ( int i = 0; i < rows.Count; i++ )
		{
			var row = pso.ObjectAt( rows, i );
			var name = pso.GetString( row, Hash( "modelName" ) );
			var colors = pso.Array( row, Hash( "colors" ) );
			var values = new List<byte[]>();
			for ( int j = 0; j < colors.Count; j++ )
			{
				var indices = pso.Array( pso.ObjectAt( colors, j ), Hash( "indices" ) );
				var rowIndices = new byte[Math.Min( indices.Count, 6 )];
				for ( int k = 0; k < rowIndices.Length; k++ )
					rowIndices[k] = ToIndex( pso.GetArrayHash( indices, k ) );
				values.Add( rowIndices );
			}
			SetColors( name, values );
			SetLightSettings( name, pso.GetInteger( row, Hash( "lightSettings" ) ) );
			SetSirenSettings( name, pso.GetInteger( row, Hash( "sirenSettings" ) ) );
		}
	}

	void ReadXml( byte[] bytes )
	{
		using var input = new MemoryStream( bytes );
		foreach ( var row in XDocument.Load( input ).Root?.Element( "variationData" )?.Elements( "Item" ) ?? [] )
		{
			var values = new List<byte[]>();
			foreach ( var color in row.Element( "colors" )?.Elements( "Item" ) ?? [] )
			{
				var indices = color.Element( "indices" )?.Value.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) ?? [];
				values.Add( indices.Take( 6 ).Select( value => byte.TryParse( value, out byte index ) ? index : byte.MaxValue ).ToArray() );
			}
			string name = (string)row.Element( "modelName" );
			SetColors( name, values );
			SetLightSettings( name, (int?)row.Element( "lightSettings" )?.Attribute( "value" ) );
			SetSirenSettings( name, (int?)row.Element( "sirenSettings" )?.Attribute( "value" ) );
		}
	}

	void SetLightSettings( string model, long? id )
	{
		if ( !string.IsNullOrEmpty( model ) && id is >= 0 and < 255 ) lightSettings[ArchiveIndex.HashName( model )] = (int)id.Value;
	}

	void SetSirenSettings( string model, long? id )
	{
		if ( !string.IsNullOrEmpty( model ) && id is >= 0 and < 255 ) sirenSettings[ArchiveIndex.HashName( model )] = (int)id.Value;
	}

	static byte ToIndex( uint value ) => value < byte.MaxValue ? (byte)value : byte.MaxValue;

	void SetColors( string name, List<byte[]> colors )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return;
		combinations[ArchiveIndex.HashName( name )] = colors.Where( row => PaintColor( row, 1 ).HasValue ).ToArray();
	}
}
