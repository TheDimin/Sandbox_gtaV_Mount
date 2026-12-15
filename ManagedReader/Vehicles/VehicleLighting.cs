using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using static GtaV.ManagedReader.PsoResource;

namespace GtaV.ManagedReader;

internal sealed class VehicleLighting
{
	internal readonly record struct Beam( uint Color, float Intensity, float Range, float Inner, float Outer, float Falloff, string Texture, bool Mirror );
	internal readonly record struct Corona( uint Color, float Size, float FarSize, float Intensity, float FarIntensity );
	internal readonly record struct Profile( Beam Head, Beam Tail, Beam Reverse, Corona HeadCorona, Corona TailCorona, Corona BrakeCorona, Corona ReverseCorona );
	internal readonly record struct Neon( float Intensity, float Radius, float Falloff, float SideExtent, float EndExtent, float ClipHeight, float FadeDistance );
	internal sealed record Siren( float BeatsPerMinute, float TimeScale, float Range, float Inner, float Outer, SirenLamp[] Lamps );
	internal readonly record struct SirenLamp( uint Color, float Intensity, uint Sequence );
	internal readonly record struct FullBeam( float Intensity, float Distance, float CoronaIntensity, float CoronaSize );

	static readonly Beam defaultBeam = new( 0xffffffff, 2.1f, 20f, 20f, 50f, 8f, "", false );
	static readonly Corona defaultCorona = new( 0xffffffff, 0.4f, 0.75f, 2f, 5f );
	static readonly Corona redCorona = defaultCorona with { Color = 0xffff0000 };
	static readonly Profile defaults = new( defaultBeam, defaultBeam with { Color = 0xffff0000 }, defaultBeam, defaultCorona, redCorona, redCorona, defaultCorona );
	readonly Dictionary<int, Profile> profiles = new();
	readonly Dictionary<int, Siren> sirens = new();
	internal Neon Underglow { get; private set; } = new( 1, 1, 50, 1, 0.5f, 0.1f, 80 );
	internal FullBeam HighBeam { get; private set; } = new( 1.1f, 1.3f, 2f, 2f );
	internal Profile GetProfile( int id ) => profiles.GetValueOrDefault( id, profiles.GetValueOrDefault( 0, defaults ) );
	internal Siren GetSiren( int id ) => sirens.GetValueOrDefault( id );

	internal static VehicleLighting Read( ArchiveIndex index, ArchiveContent content, Action<string> warn )
	{
		var result = new VehicleLighting();
		var files = new List<ArchiveIndex.FileEntry>();
		foreach ( var file in index.Files )
			if ( index.Ranks[file.Rank].Active &&
				(file.Stem == "carcols" && file.Extension is ".ymt" or ".meta" || file.Stem == "visualsettings" && file.Extension == ".dat") )
				files.Add( file );
		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			try
			{
				var bytes = content.Extract( file );
				if ( file.Stem == "visualsettings" ) result.ReadVisualSettings( bytes );
				else if ( HasHeader( bytes ) ) result.ReadPso( bytes );
				else result.ReadXml( bytes );
			}
			catch ( Exception e ) when ( e is InvalidDataException or IOException or System.Xml.XmlException or FormatException or OverflowException )
			{
				warn( $"GTA vehicle lights in {index.Archives[file.Archive].Path}/{file.Directory}: {e.Message}" );
			}
		}
		return result;
	}

	void ReadPso( byte[] bytes )
	{
		var pso = new PsoResource( bytes );
		var rows = pso.Array( pso.Root, Hash( "Lights" ) );
		for ( int i = 0; i < rows.Count; i++ )
		{
			var row = pso.ObjectAt( rows, i );
			if ( pso.GetInteger( row, Hash( "id" ) ) is not long id || id is < 0 or >= 255 ) continue;
			profiles[(int)id] = new(
				ReadBeam( pso, pso.Structure( row, Hash( "headLight" ) ), defaults.Head ),
				ReadBeam( pso, pso.Structure( row, Hash( "tailLight" ) ), defaults.Tail ),
				ReadBeam( pso, pso.Structure( row, Hash( "reversingLight" ) ), defaults.Reverse ),
				ReadCorona( pso, row, "headLightCorona", defaults.HeadCorona ),
				ReadCorona( pso, row, "tailLightCorona", defaults.TailCorona ),
				ReadCorona( pso, row, "tailLightMiddleCorona", defaults.BrakeCorona ),
				ReadCorona( pso, row, "reversingLightCorona", defaults.ReverseCorona ) );
		}
		var sirenRows = pso.Array( pso.Root, Hash( "Sirens" ) );
		for ( int i = 0; i < sirenRows.Count; i++ )
		{
			var row = pso.ObjectAt( sirenRows, i );
			if ( pso.GetInteger( row, Hash( "id" ) ) is not long id || id is < 0 or >= 255 ) continue;
			var lamps = pso.Array( row, Hash( "sirens" ) );
			var sequence = new SirenLamp[Math.Min( 20, lamps.Count )];
			for ( int j = 0; j < sequence.Length; j++ )
			{
				var lamp = pso.ObjectAt( lamps, j );
				var flash = pso.Structure( lamp, Hash( "flashiness" ) );
				sequence[j] = new( pso.GetHash( lamp, Hash( "color" ) ), Value( pso, lamp, "intensity", 1f ),
					flash == default ? uint.MaxValue : pso.GetHash( flash, Hash( "sequencer" ) ) );
			}
			sirens[(int)id] = new( pso.GetInteger( row, Hash( "sequencerBpm" ) ) ?? 200,
				Value( pso, row, "timeMultiplier", 1f ), Value( pso, row, "lightFalloffMax", 5f ),
				Value( pso, row, "lightInnerConeAngle", 30f ), Value( pso, row, "lightOuterConeAngle", 70f ), sequence );
		}
	}

	static Beam ReadBeam( PsoResource pso, Item item, Beam fallback )
	{
		if ( item == default ) return fallback;
		return new( (uint)(pso.GetInteger( item, Hash( "color" ) ) ?? fallback.Color),
			Value( pso, item, "intensity", fallback.Intensity ), Value( pso, item, "falloffMax", fallback.Range ),
			Value( pso, item, "innerConeAngle", fallback.Inner ), Value( pso, item, "outerConeAngle", fallback.Outer ),
			Value( pso, item, "falloffExponent", fallback.Falloff ), pso.GetString( item, Hash( "textureName" ) ),
			pso.GetInteger( item, Hash( "mirrorTexture" ) ) == 1 );
	}

	static float Value( PsoResource pso, Item item, string name, float fallback )
		=> pso.GetFloat( item, Hash( name ) ) is float value && float.IsFinite( value ) && value >= 0f ? value : fallback;

	static Corona ReadCorona( PsoResource pso, Item row, string name, Corona fallback )
	{
		var item = pso.Structure( row, Hash( name ) );
		if ( item == default ) return fallback;
		return new( (uint)(pso.GetInteger( item, Hash( "color" ) ) ?? fallback.Color),
			Value( pso, item, "size", fallback.Size ), Value( pso, item, "size_far", fallback.FarSize ),
			Value( pso, item, "intensity", fallback.Intensity ), Value( pso, item, "intensity_far", fallback.FarIntensity ) );
	}

	void ReadXml( byte[] bytes )
	{
		using var input = new MemoryStream( bytes );
		var root = XDocument.Load( input ).Root;
		foreach ( var row in root?.Element( "Lights" )?.Elements( "Item" ) ?? [] )
		{
			if ( (int?)row.Element( "id" )?.Attribute( "value" ) is not int id || id is < 0 or >= 255 ) continue;
			profiles[id] = new( ReadBeam( "headLight", defaults.Head ), ReadBeam( "tailLight", defaults.Tail ), ReadBeam( "reversingLight", defaults.Reverse ),
				ReadCorona( "headLightCorona", defaults.HeadCorona ), ReadCorona( "tailLightCorona", defaults.TailCorona ),
				ReadCorona( "tailLightMiddleCorona", defaults.BrakeCorona ), ReadCorona( "reversingLightCorona", defaults.ReverseCorona ) );

			Corona ReadCorona( string name, Corona fallback )
			{
				var corona = row.Element( name );
				return new( XmlColor( corona, fallback.Color ), XmlNumber( corona, "size", fallback.Size ), XmlNumber( corona, "size_far", fallback.FarSize ),
					XmlNumber( corona, "intensity", fallback.Intensity ), XmlNumber( corona, "intensity_far", fallback.FarIntensity ) );
			}

			Beam ReadBeam( string name, Beam fallback )
			{
				var beam = row.Element( name );
				if ( beam is null ) return fallback;
				float Read( string field, float value ) => XmlNumber( beam, field, value );
				return new( XmlColor( beam, fallback.Color ), Read( "intensity", fallback.Intensity ), Read( "falloffMax", fallback.Range ), Read( "innerConeAngle", fallback.Inner ),
					Read( "outerConeAngle", fallback.Outer ), Read( "falloffExponent", fallback.Falloff ), (string)beam.Element( "textureName" ) ?? "",
					(bool?)beam.Element( "mirrorTexture" )?.Attribute( "value" ) ?? false );
			}
		}
		foreach ( var row in root?.Element( "Sirens" )?.Elements( "Item" ) ?? [] )
		{
			if ( (int?)row.Element( "id" )?.Attribute( "value" ) is not int id || id is < 0 or >= 255 ) continue;
			var lamps = row.Element( "sirens" )?.Elements( "Item" ).Take( 20 ).Select( lamp =>
			{
				var flash = lamp.Element( "flashiness" )?.Element( "sequencer" )?.Attribute( "value" )?.Value;
				return new SirenLamp( XmlColor( lamp, 0xffffffff ), XmlNumber( lamp, "intensity", 1f ),
					uint.TryParse( flash, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sequence ) ? sequence : uint.MaxValue );
			} ).ToArray() ?? [];
			sirens[id] = new( XmlNumber( row, "sequencerBpm", 200f ), XmlNumber( row, "timeMultiplier", 1f ),
				XmlNumber( row, "lightFalloffMax", 5f ), XmlNumber( row, "lightInnerConeAngle", 30f ),
				XmlNumber( row, "lightOuterConeAngle", 70f ), lamps );
		}
	}

	static float XmlNumber( XElement item, string name, float fallback )
	{
		string text = (string)item?.Element( name )?.Attribute( "value" );
		if ( text is null ) return fallback;
		if ( !float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) &&
			!float.TryParse( string.Concat( text.Where( character => !char.IsWhiteSpace( character ) ) ), NumberStyles.Float, CultureInfo.InvariantCulture, out value ) )
			return fallback;
		return float.IsFinite( value ) && value >= 0f ? value : fallback;
	}

	static uint XmlColor( XElement item, uint fallback )
	{
		string color = (string)item?.Element( "color" )?.Attribute( "value" );
		return color?.StartsWith( "0x", StringComparison.OrdinalIgnoreCase ) == true &&
			uint.TryParse( color.AsSpan( 2 ), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb ) ? argb : fallback;
	}

	void ReadVisualSettings( byte[] bytes )
	{
		using var reader = new StringReader( Encoding.UTF8.GetString( bytes ) );
		while ( reader.ReadLine() is { } line )
		{
			var fields = line.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
			if ( fields.Length < 2 || !float.TryParse( fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) || !float.IsFinite( value ) ) continue;
			Underglow = fields[0] switch
			{
				"car.neon.intensity" => Underglow with { Intensity = value },
				"car.neon.radius" => Underglow with { Radius = value },
				"car.neon.falloffexponent" => Underglow with { Falloff = value },
				"car.neon.capsuleExtent.sides" => Underglow with { SideExtent = value },
				"car.neon.capsuleExtent.frontback" => Underglow with { EndExtent = value },
				"car.neon.clipplaneheight" => Underglow with { ClipHeight = value },
				"vehicle.lights.fadeDistance.neon" => Underglow with { FadeDistance = value },
				_ => Underglow,
			};
			HighBeam = fields[0] switch
			{
				"car.headlights.fullbeam.IntensityMult" => HighBeam with { Intensity = value },
				"car.headlights.fullbeam.DistMult" => HighBeam with { Distance = value },
				"car.headlights.fullbeam.CoronaIntensityMult" => HighBeam with { CoronaIntensity = value },
				"car.headlights.fullbeam.CoronaSizeMult" => HighBeam with { CoronaSize = value },
				_ => HighBeam,
			};
		}
	}
}
