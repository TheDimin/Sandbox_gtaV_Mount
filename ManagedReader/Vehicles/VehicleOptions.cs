using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static GtaV.ManagedReader.PsoResource;

namespace GtaV.ManagedReader;

internal static class VehicleOptions
{
	const int HornMod = 39;
	const int ArmorMod = 41;
	static readonly string[] WheelGroups =
	[
		"Sport", "Muscle", "Lowrider", "SUV", "Off-road", "Tuner", "Motorcycle", "High End",
		"Benny's originals", "Benny's bespoke", "Open wheel", "Street", "Track"
	];
	static readonly string[] WheelTypes =
	[
		"VWT_SPORT", "VWT_MUSCLE", "VWT_LOWRIDER", "VWT_SUV", "VWT_OFFROAD", "VWT_TUNER", "VWT_BIKE", "VWT_HIEND",
		"VWT_SUPERMOD1", "VWT_SUPERMOD2", "VWT_SUPERMOD3", "VWT_SUPERMOD4", "VWT_SUPERMOD5"
	];

	internal static MountedVehicleOptions.Option[] Read( ArchiveIndex index, ArchiveContent content, VehicleArchetypes.Definition vehicle )
	{
		var options = new List<MountedVehicleOptions.Option>();
		if ( !vehicle.IsCar || vehicle.HasFlag( "FLAG_CANNOT_BE_MODDED" ) ) return [];
		int wheelGroup = Array.IndexOf( WheelTypes, vehicle.Data.Element( "wheelType" )?.Value.Trim() );
		var paints = VehiclePaint.Read( index, content );
		if ( !vehicle.HasFlag( "FLAG_NO_RESPRAY" ) )
			foreach ( var paint in paints )
				options.Add( new( "Primary paint", paint.Finish, paint.Name, paint.Name, paint.Color ) );
		if ( vehicle.HasFlag( "FLAG_CAN_HAVE_NEONS" ) )
			options.Add( new( "Underglow", "", "Underglow", "underglow" ) );
		var paintNames = paints.GroupBy( paint => paint.Color & 0xFFFFFF )
			.ToDictionary( group => group.Key, group => group.First().Name );
		var palette = VehiclePaint.ReadPalette( index, content );
		for ( int i = 0; i < Math.Min( palette.Length, 161 ); i++ )
		{
			uint rgb = palette[i] & 0xFFFFFF;
			options.Add( new( "Wheel color", "", paintNames.GetValueOrDefault( rgb, $"Color {i} · #{rgb:X6}" ),
				rgb.ToString(), palette[i] ) );
		}

		if ( index.Find( ArchiveIndex.HashName( "carcols" ), ".ymt" ) is { } colors )
		{
			var shop = new PsoResource( content.Extract( colors ) );
			ReadSwatches( shop, shop.Array( shop.Root, Hash( "WindowColors" ) ), "Window tint", "color", options );
			ReadSwatches( shop, shop.Array( shop.Root, Hash( "XenonLightColors" ) ), "Xenon lights", "lightColor", options );

			var plates = shop.Structure( shop.Root, Hash( "VehiclePlates" ) );
			ReadPlates( index, content, shop, shop.Array( plates, Hash( "Textures" ) ), options );
			var wheels = shop.Array( shop.Root, Hash( "Wheels" ) );
			if ( wheelGroup >= 0 && wheelGroup < wheels.Count )
			{
				var entries = shop.NestedArrayAt( shop.Root, wheels, wheelGroup );
				for ( int i = 0; i < entries.Count; i++ )
				{
					var entry = shop.ObjectAt( entries, i );
					AddWheel( options, wheelGroup, shop.GetString( entry, Hash( "wheelName" ) ), shop.GetString( entry, Hash( "modShopLabel" ) ),
						shop.GetString( entry, Hash( "wheelVariation" ) ) );
				}
			}
		}

		ReadKits( index, content, vehicle.Model, options );
		if ( wheelGroup >= 0 ) ReadDlcWheels( index, content, options, wheelGroup );
		var names = ReadNames( index, content, options );
		return options.DistinctBy( x => (x.Category, x.Group, x.Id) )
			.Select( option => option.Category == "Wheels"
				? option with { ModelPath = FindWheelModel( index, option.Id ) }
				: option )
			.Select( option =>
			{
				var name = names.GetValueOrDefault( ArchiveIndex.HashName( option.Name ), option.Name );
				return option with { Name = option.Group.EndsWith( " / Custom tires", StringComparison.Ordinal ) ? $"{name} (custom tires)" : name };
			} )
			.ToArray();
	}

	static string FindWheelModel( ArchiveIndex index, string id )
	{
		return index.Find( OptionHash( id ), ".ydr" ) is { } drawable ? $"mount://gtav/models/{drawable.Stem}.vmdl" : null;
	}

	static uint OptionHash( string id ) =>
		id.StartsWith( "hash_", StringComparison.OrdinalIgnoreCase )
			&& uint.TryParse( id.AsSpan( 5 ), System.Globalization.NumberStyles.HexNumber, null, out var parsed )
			? parsed : ArchiveIndex.HashName( id );

	static void ReadKits( ArchiveIndex index, ArchiveContent content, string model, List<MountedVehicleOptions.Option> options )
	{
		var active = index.Files.ToArray().Where( file => (file.Stem is "carvariations" or "carcols")
			&& (file.Extension is ".ymt" or ".meta") && index.Ranks[file.Rank].Active )
			.OrderByDescending( file => index.Ranks[file.Rank] ).ThenByDescending( file => file.ScanOrder ).ToArray();
		HashSet<uint> wanted = null;
		foreach ( var file in active )
		{
			if ( file.Stem != "carvariations" ) continue;
			wanted = ReadKitNames( content.Extract( file ), model );
			if ( wanted is not null ) break;
		}
		if ( wanted is null || wanted.Count == 0 ) return;

		foreach ( var file in active )
		{
			if ( file.Stem != "carcols" ) continue;
			var data = content.Extract( file );
			if ( HasHeader( data ) )
			{
				var shop = new PsoResource( data );
				var kits = shop.Array( shop.Root, Hash( "Kits" ) );
				for ( int i = 0; i < kits.Count; i++ )
				{
					var kit = shop.ObjectAt( kits, i );
					if ( wanted.Remove( shop.GetHash( kit, Hash( "kitName" ) ) ) )
						ReadStatMods( shop, shop.Array( kit, Hash( "statMods" ) ), options );
				}
			}
			else
			{
				foreach ( var kit in Xml( data ).Root?.Element( "Kits" )?.Elements( "Item" ) ?? [] )
				{
					string name = kit.Element( "kitName" )?.Value.Trim();
					if ( string.IsNullOrEmpty( name ) || !wanted.Remove( OptionHash( name ) ) ) continue;
					int armorLevel = 0;
					int hornLevel = 0;
					foreach ( var mod in kit.Element( "statMods" )?.Elements( "Item" ) ?? [] )
					{
						string type = mod.Element( "type" )?.Value.Trim();
						if ( type is "VMT_HORN" or "39" )
							AddHorn( mod.Element( "identifier" )?.Value.Trim(), options, ref hornLevel );
						else if ( type is "VMT_ARMOUR" or "41" )
							AddArmor( options, ++armorLevel );
					}
				}
			}
			if ( wanted.Count == 0 ) break;
		}
	}

	static HashSet<uint> ReadKitNames( byte[] data, string model )
	{
		if ( HasHeader( data ) )
		{
			var variants = new PsoResource( data );
			var rows = variants.Array( variants.Root, Hash( "variationData" ) );
			for ( int i = 0; i < rows.Count; i++ )
			{
				var row = variants.ObjectAt( rows, i );
				if ( !string.Equals( variants.GetString( row, Hash( "modelName" ) ), model, StringComparison.OrdinalIgnoreCase ) ) continue;
				var kits = variants.Array( row, Hash( "kits" ) );
				var hashes = new HashSet<uint>();
				for ( int k = 0; k < kits.Count; k++ ) hashes.Add( variants.GetArrayHash( kits, k ) );
				return hashes;
			}
			return null;
		}

		var vehicle = Xml( data ).Root?.Element( "variationData" )?.Elements( "Item" )
			.FirstOrDefault( row => string.Equals( row.Element( "modelName" )?.Value.Trim(), model, StringComparison.OrdinalIgnoreCase ) );
		return vehicle is null ? null : (vehicle.Element( "kits" )?.Elements( "Item" ) ?? [])
			.Select( kit => kit.Value.Trim() ).Where( name => name.Length > 0 ).Select( OptionHash ).ToHashSet();
	}

	static void ReadStatMods( PsoResource shop, ArrayInfo mods, List<MountedVehicleOptions.Option> options )
	{
		int armorLevel = 0;
		int hornLevel = 0;
		for ( int i = 0; i < mods.Count; i++ )
		{
			var mod = shop.ObjectAt( mods, i );
			switch ( shop.GetInteger( mod, Hash( "type" ) ) )
			{
				case HornMod:
					AddHorn( shop.GetString( mod, Hash( "identifier" ) ), options, ref hornLevel );
					break;
				case ArmorMod:
					AddArmor( options, ++armorLevel );
					break;
			}
		}
	}

	static void AddHorn( string horn, List<MountedVehicleOptions.Option> options, ref int level )
	{
		if ( !string.IsNullOrEmpty( horn ) && !horn.EndsWith( "_preview", StringComparison.OrdinalIgnoreCase ) )
			options.Add( new( "Horns", "", horn.StartsWith( "hash_", StringComparison.Ordinal ) ? $"Horn {++level}" : horn, horn ) );
	}

	static void AddArmor( List<MountedVehicleOptions.Option> options, int level )
		=> options.Add( new( "Armor", "", $"Armor level {level}", level.ToString() ) );

	static void ReadSwatches( PsoResource shop, ArrayInfo items, string category, string colorField, List<MountedVehicleOptions.Option> options )
	{
		string[] labels = category == "Window tint"
			? ["None", "Light smoke", "Dark smoke", "Limo", "Tinted"]
			: ["White", "Blue", "Electric blue", "Mint green", "Lime green", "Yellow", "Golden yellow", "Orange", "Red", "Light pink", "Hot pink", "Purple", "Blacklight"];
		for ( int i = 0; i < items.Count; i++ )
		{
			var item = shop.ObjectAt( items, i );
			string name = shop.GetString( item, Hash( "name" ) );
			uint argb = shop.GetHash( item, Hash( colorField ) );
			if ( name.StartsWith( "hash_", StringComparison.Ordinal ) || name.Length == 0 )
				name = i < labels.Length ? labels[i] : $"{category} {i + 1}";
			string id = category == "Window tint" ? i.ToString() : (argb & 0xFFFFFF).ToString();
			options.Add( new( category, "", name, id, argb ) );
		}
	}

	static void ReadPlates( ArchiveIndex index, ArchiveContent content, PsoResource shop, ArrayInfo items, List<MountedVehicleOptions.Option> options )
	{
		if ( index.Find( ArchiveIndex.HashName( "vehshare" ), ".ytd" ) is not { } file ) return;
		using var reader = new TextureDictionaryReader( content );
		var textures = reader.ReadMembers( file ).ToDictionary( entry => entry.Hash, entry => entry.Name );
		string[] names = ["Blue on white 1", "Blue on white 2", "Blue on white 3", "Yellow on blue", "Yellow on black",
			"Yankton", "eCola", "Las Venturas", "Liberty City", "LS Car Meet", "LS Panic", "LS Pounders", "Sprunk"];
		for ( int i = 0; i < items.Count; i++ )
		{
			string id = shop.GetString( shop.ObjectAt( items, i ), Hash( "DiffuseMapName" ) );
			if ( id.Length == 0 || !textures.TryGetValue( OptionHash( id ), out var texture ) ) continue;
			options.Add( new( "Plates", "", i < names.Length ? names[i] : $"Plate style {i + 1}",
				$"mount://gtav/textures/vehshare/{texture}.vtex" ) );
		}
	}

	static void AddWheel( List<MountedVehicleOptions.Option> options, int group, string id, string name, string variation )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return;
		name = string.IsNullOrWhiteSpace( name ) ? id : name;
		options.Add( new( "Wheels", WheelGroups[group], name, id ) );
		if ( !string.IsNullOrWhiteSpace( variation ) && variation != id && variation != "hash_00000000" )
			options.Add( new( "Wheels", WheelGroups[group] + " / Custom tires", name, variation ) );
	}

	static void ReadDlcWheels( ArchiveIndex index, ArchiveContent content, List<MountedVehicleOptions.Option> options, int wheelGroup )
	{
		uint hash = ArchiveIndex.HashName( "carcols" );
		foreach ( var file in index.Files )
		{
			if ( file.Hash != hash || file.Extension != ".meta" || !index.Ranks[file.Rank].Active ) continue;
			var data = content.Extract( file );
			if ( data.AsSpan().IndexOf( "<Wheels>"u8 ) < 0 ) continue;
			var groups = Xml( data ).Root?.Element( "Wheels" )?.Elements( "Item" ).ToArray() ?? [];
			if ( wheelGroup >= groups.Length ) continue;
			foreach ( var wheel in groups[wheelGroup].Elements( "Item" ) )
				AddWheel( options, wheelGroup, (string)wheel.Element( "wheelName" ), (string)wheel.Element( "modShopLabel" ),
					(string)wheel.Element( "wheelVariation" ) );
		}
	}

	static Dictionary<uint, string> ReadNames( ArchiveIndex index, ArchiveContent content, List<MountedVehicleOptions.Option> options )
	{
		var wanted = options.Select( option => ArchiveIndex.HashName( option.Name ) ).ToHashSet();
		var labels = new Dictionary<uint, string>();
		uint global = ArchiveIndex.HashName( "global" );
		foreach ( var file in index.Files )
		{
			if ( file.Hash != global || file.Extension != ".gxt2" || !index.Ranks[file.Rank].Active ) continue;
			string archive = index.Archives[file.Archive].Path;
			if ( !archive.Contains( "/american", StringComparison.OrdinalIgnoreCase ) ) continue;

			var data = content.Extract( file ).AsSpan();
			if ( data.Length < 8 || !data.StartsWith( "2TXG"u8 ) ) continue;
			uint count = BinaryPrimitives.ReadUInt32LittleEndian( data[4..] );
			if ( count > (data.Length - 8) / 8 ) continue;
			for ( int i = 0; i < count; i++ )
			{
				var row = data.Slice( 8 + 8 * i, 8 );
				uint key = BinaryPrimitives.ReadUInt32LittleEndian( row );
				if ( !wanted.Contains( key ) ) continue;
				uint offset = BinaryPrimitives.ReadUInt32LittleEndian( row[4..] );
				if ( offset >= data.Length ) continue;
				var value = data[(int)offset..];
				int end = value.IndexOf( (byte)0 );
				if ( end > 0 ) labels[key] = Encoding.UTF8.GetString( value[..end] );
			}
		}
		return labels;
	}

	static XDocument Xml( byte[] data )
	{
		using var stream = new MemoryStream( data, writable: false );
		using var reader = XmlReader.Create( stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit } );
		return XDocument.Load( reader );
	}
}
