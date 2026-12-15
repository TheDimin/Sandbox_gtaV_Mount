using System;
using System.IO;

namespace GtaV.ManagedReader;

internal static class MountPaths
{
	internal static string Resolve( string variable, string fallback )
	{
		var root = Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData ), "sbox", "gtav" );
		var value = Environment.GetEnvironmentVariable( variable );
		if ( string.IsNullOrWhiteSpace( value ) )
		{
			var file = Path.Combine( root, variable + ".path" );
			value = File.Exists( file ) ? File.ReadAllText( file ).Trim() : Path.Combine( root, fallback );
		}

		if ( string.IsNullOrWhiteSpace( value ) || !Path.IsPathFullyQualified( value ) )
			throw new InvalidDataException( $"Set {variable} to an absolute path." );

		return value;
	}
}
