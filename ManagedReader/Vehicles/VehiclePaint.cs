using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal static class VehiclePaint
{
	internal readonly record struct Preset( string Finish, string Name, uint Color, int ColorIndex );
	internal readonly record struct Metallic( float Intensity, float Falloff, float Fresnel );

	internal static uint[] ReadPalette( ArchiveIndex index, ArchiveContent content ) => ReadPalette( index, content, out _, out _ );

	internal static uint[] ReadPalette( ArchiveIndex index, ArchiveContent content, out int[] metallicIds, out Metallic?[] finishes )
	{
		metallicIds = [];
		finishes = [];
		if ( index.Find( ArchiveIndex.HashName( "carcols" ), ".ymt" ) is not { } colors ) return [];
		var palette = new PsoResource( content.Extract( colors ) );
		var rows = palette.Array( palette.Root, PsoResource.Hash( "Colors" ) );
		var argb = new uint[rows.Count];
		metallicIds = new int[rows.Count];
		uint color = PsoResource.Hash( "color" );
		uint metallicId = PsoResource.Hash( "metallicID" );
		for ( int i = 0; i < argb.Length; i++ )
		{
			var row = palette.ObjectAt( rows, i );
			argb[i] = palette.GetHash( row, color );
			metallicIds[i] = (int)(palette.GetInteger( row, metallicId ) ?? -1);
		}
		var settings = palette.Array( palette.Root, PsoResource.Hash( "MetallicSettings" ) );
		finishes = new Metallic?[settings.Count];
		for ( int i = 0; i < finishes.Length; ++i )
		{
			var row = palette.ObjectAt( settings, i );
			if ( palette.GetFloat( row, PsoResource.Hash( "specInt" ) ) is float intensity && float.IsFinite( intensity ) && intensity >= 0f &&
				palette.GetFloat( row, PsoResource.Hash( "specFalloff" ) ) is float falloff && float.IsFinite( falloff ) && falloff >= 0f &&
				palette.GetFloat( row, PsoResource.Hash( "specFresnel" ) ) is >= 0f and <= 1f and float fresnel )
				finishes[i] = new( intensity, falloff, fresnel );
		}
		return argb;
	}

	internal static (uint Color, string Ramp, int MetallicId)[] ReadGen9Palette( ArchiveIndex index, ArchiveContent content )
	{
		if ( index.Find( ArchiveIndex.HashName( "carcols_gen9" ), ".meta" ) is not { } file ) return [];
		var root = ArchiveXml.Read( content.Extract( file ) ).Root;
		var rows = root?.Element( "Colors" )?.Elements( "Item" ) ?? [];
		return rows.Select( row =>
		{
			string value = (string)row.Element( "color" )?.Attribute( "value" );
			uint color = value?.StartsWith( "0x", StringComparison.OrdinalIgnoreCase ) == true &&
				uint.TryParse( value.AsSpan( 2 ), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed ) ? parsed : 0;
			const string prefix = "EVehicleModelColorMetallic_";
			string finish = row.Element( "metallicID" )?.Value.Trim();
			int id = finish == prefix + "normal" ? 0 : finish?.StartsWith( prefix, StringComparison.Ordinal ) == true &&
				int.TryParse( finish.AsSpan( prefix.Length ), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedId ) ? parsedId : -1;
			return (color, row.Element( "rampTextureName" )?.Value.Trim(), id);
		} ).ToArray();
	}

	internal static Preset[] Read( ArchiveIndex index, ArchiveContent content )
	{
		if ( index.Find( ArchiveIndex.HashName( "carmodcols" ), ".ymt" ) is not { } choices ) return [];
		var argb = ReadPalette( index, content );
		if ( argb.Length == 0 ) return [];
		var shop = new PsoResource( content.Extract( choices ) );
		var root = shop.Root;
		uint indexField = PsoResource.Hash( "col" ), nameField = PsoResource.Hash( "name" );
		var presets = new List<Preset>();
		foreach ( string finish in new[] { "classic", "metallic", "matte", "metals", "chrome" } )
		{
			var items = shop.Array( root, PsoResource.Hash( finish ) );
			for ( int i = 0; i < items.Count; i++ )
			{
				var paint = shop.ObjectAt( items, i );
				if ( shop.GetInteger( paint, indexField ) is not long id || id < 0 || id >= argb.Length ) continue;
				string name = shop.GetString( paint, nameField );
				if ( name.Length != 0 ) presets.Add( new Preset( finish, name, argb[(int)id], (int)id ) );
			}
		}
		return presets.ToArray();
	}

	internal static void Write( BinaryWriter writer, Preset[] presets )
	{
		writer.Write( presets.Length );
		foreach ( var preset in presets )
		{
			MountPacket.WriteText( writer, preset.Finish );
			MountPacket.WriteText( writer, preset.Name );
			writer.Write( preset.Color );
			writer.Write( preset.ColorIndex );
		}
	}
}
