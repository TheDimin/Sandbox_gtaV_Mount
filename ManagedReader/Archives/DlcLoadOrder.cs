using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace GtaV.ManagedReader;

internal sealed class DlcLoadOrder
{
	internal readonly record struct Rank( int Tier, int Order = 0, int Mount = 0, bool Patch = false, string Pack = "" ) : IComparable<Rank>
	{
		internal bool Active => Tier >= 0;
		public int CompareTo( Rank other )
		{
			int comparison = Tier.CompareTo( other.Tier );
			if ( comparison == 0 ) comparison = Mount.CompareTo( other.Mount );
			if ( comparison == 0 ) comparison = Order.CompareTo( other.Order );
			if ( comparison == 0 ) comparison = Patch.CompareTo( other.Patch );
			return comparison == 0 ? string.CompareOrdinal( Pack, other.Pack ) : comparison;
		}
	}

	internal readonly record struct Setup( int Type, int Order, int MinorOrder, bool IsLevelPack );

	sealed class Pack( string name, Setup setup )
	{
		internal readonly string Name = name;
		internal readonly Setup Setup = setup;
		internal int ListPosition = -1;
		internal int Mount = -1;
	}

	const string DlcPrefix = "update/x64/dlcpacks/";
	const string PatchPrefix = "update/update.rpf/dlc_patch/";
	readonly Dictionary<string, Pack> byName = new( StringComparer.Ordinal );
	readonly Dictionary<string, Pack> byPath = new( StringComparer.Ordinal );

	internal DlcLoadOrder( IEnumerable<(string Path, Setup Setup)> archives, string[] listedPacks )
	{
		foreach ( var (path, setup) in archives )
		{
			if ( !path.EndsWith( "/dlc.rpf", StringComparison.OrdinalIgnoreCase ) ) continue;
			string prefix = path[..^8].ToLowerInvariant();
			string name = prefix[(prefix.LastIndexOf( '/' ) + 1)..];
			var pack = new Pack( name, setup );
			byPath[prefix] = pack;
			byName[name] = pack;
		}
		for ( int i = 0; i < listedPacks.Length; i++ )
			if ( byName.TryGetValue( listedPacks[i], out var pack ) ) pack.ListPosition = i;

		int mount = 0;
		foreach ( var pack in byName.Values.Where( pack => pack.ListPosition >= 0 ).OrderBy( pack => pack, Comparer<Pack>.Create( ComparePacks ) ) )
			pack.Mount = mount++;
	}

	static int ComparePacks( Pack left, Pack right )
	{
		var a = left.Setup;
		var b = right.Setup;
		int order = a.Type.CompareTo( b.Type );
		if ( order != 0 ) return order;
		if ( a.IsLevelPack && b.IsLevelPack )
		{
			order = b.Order.CompareTo( a.Order );
			if ( order == 0 ) order = b.MinorOrder.CompareTo( a.MinorOrder );
		}
		else order = a.Order.CompareTo( b.Order );
		return order == 0 ? left.ListPosition.CompareTo( right.ListPosition ) : order;
	}

	internal Rank For( string directory )
	{
		if ( PackNameOffset( directory ) is int offset && offset < directory.Length )
		{
			int end = directory.IndexOf( '/', offset );
			string prefix = end < 0 ? directory : directory[..end];
			return byPath.TryGetValue( prefix, out var pack ) ? RankOf( pack, pack.Name ) : new Rank( -1, Pack: prefix[offset..] );
		}
		if ( directory.StartsWith( "update/update2.rpf", StringComparison.Ordinal ) ) return new Rank( 2 );
		if ( directory.Length > PatchPrefix.Length && directory.StartsWith( PatchPrefix, StringComparison.Ordinal ) )
		{
			var name = directory.AsSpan( PatchPrefix.Length );
			int slash = name.IndexOf( '/' );
			string patch = (slash < 0 ? name : name[..slash]).ToString();
			return RankOf( byName.GetValueOrDefault( patch ), patch, patch: true );
		}
		return directory.StartsWith( "update/update.rpf", StringComparison.Ordinal ) ? new Rank( 1 ) : new Rank( 0 );
	}

	static int? PackNameOffset( string directory )
	{
		if ( directory.StartsWith( DlcPrefix, StringComparison.Ordinal ) ) return DlcPrefix.Length;
		if ( !directory.StartsWith( "x64", StringComparison.Ordinal ) ) return null;
		int firstSlash = directory.IndexOf( '/' );
		const string folder = "/dlcpacks/";
		return firstSlash >= 4 && directory.AsSpan( firstSlash - 4 ).StartsWith( ".rpf/dlcpacks/", StringComparison.Ordinal )
			? firstSlash + folder.Length : null;
	}

	static Rank RankOf( Pack pack, string name, bool patch = false ) => pack is { Mount: >= 0 }
		? new Rank( 3, pack.Setup.Order, pack.Mount, patch, name ) : new Rank( -1, Patch: patch, Pack: name );

	internal static string[] ReadListedPacks( byte[] bytes ) => ArchiveXml.Read( bytes ).Descendants()
		.Where( node => node.Name.LocalName.Equals( "Item", StringComparison.OrdinalIgnoreCase ) )
		.Select( node => node.Value.Trim().Replace( '\\', '/' ).TrimEnd( '/' ) )
		.Select( path => path[(path.LastIndexOf( '/' ) + 1)..].ToLowerInvariant() )
		.Where( name => name.Length > 0 )
		.ToArray();

	internal static Setup ReadSetup( byte[] bytes )
	{
		var root = ArchiveXml.Read( bytes ).Root;
		int type = root?.Element( "type" )?.Value.Trim() switch
		{
			"EXTRACONTENT_TU_PACK" => 0,
			"EXTRACONTENT_LEVEL_PACK" => 1,
			"EXTRACONTENT_COMPAT_PACK" => 2,
			_ => 3
		};
		bool level = bool.TryParse( Value( root, "isLevelPack" ), out bool enabled ) && enabled;
		return new Setup( type, Number( root, "order" ), Number( root, "minorOrder" ), level );
	}

	static string Value( XElement root, string name ) => root?.Element( name ) is { } element
		? (string)element.Attribute( "value" ) ?? element.Value : null;

	static int Number( XElement root, string name ) => int.TryParse( Value( root, name ), NumberStyles.Integer,
		CultureInfo.InvariantCulture, out int value ) ? value : 0;
}

internal static class ArchiveXml
{
	internal static XDocument Read( byte[] bytes )
	{
		using var stream = new MemoryStream( bytes, writable: false );
		using var reader = XmlReader.Create( stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit } );
		return XDocument.Load( reader );
	}
}
