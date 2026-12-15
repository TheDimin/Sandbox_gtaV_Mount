using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LightVector = System.Numerics.Vector4;
using System.Xml;
using System.Xml.Linq;

namespace GtaV.ManagedReader;

internal sealed partial class WorldMetadata
{
	readonly Lazy<Dictionary<uint, RoomLighting>> roomLighting;

	internal readonly record struct RoomLighting( float Exposure, float Bloom, float Threshold, LightVector Down, LightVector Up )
	{
		internal void Write( BinaryWriter writer )
		{
			writer.Write( Exposure );
			writer.Write( Bloom );
			writer.Write( Threshold );
			void WriteLight( LightVector light )
			{
				writer.Write( light.X );
				writer.Write( light.Y );
				writer.Write( light.Z );
				writer.Write( light.W );
			}
			WriteLight( Down );
			WriteLight( Up );
		}

		internal static RoomLighting Read( BinaryReader reader )
		{
			LightVector Light() => new( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
			return new( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), Light(), Light() );
		}
	}

	Dictionary<uint, RoomLighting> ReadRoomLighting()
	{
		var result = new Dictionary<uint, RoomLighting>();
		foreach ( var file in index.Files )
		{
			if ( file.Extension != ".xml" || !file.Stem.StartsWith( "timecycle_mods_", StringComparison.OrdinalIgnoreCase ) ||
				index.Find( file.Hash, file.Extension ) != file ) continue;
			try
			{
				using var input = new MemoryStream( content.Extract( file ), writable: false );
				foreach ( var modifier in XDocument.Load( input ).Descendants( "modifier" ) )
				{
					if ( modifier.Attribute( "name" )?.Value is not { Length: > 0 } name ) continue;
					float Value( string field, float fallback = 0 )
					{
						var text = modifier.Element( field )?.Value;
						if ( string.IsNullOrWhiteSpace( text ) ) return fallback;
						var token = text.AsSpan().Trim();
						int end = token.IndexOfAny( ' ', '\t', '\n' );
						return float.TryParse( end < 0 ? token : token[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out float value )
							&& float.IsFinite( value ) ? value : fallback;
					}
					LightVector Light( string prefix )
					{
						float intensity = Value( prefix + "_intensity" ) * Value( "artificial_int_ambient_multiplier", 1 );
						if ( intensity <= 0 || !float.IsFinite( intensity ) ) return default;
						return LightVector.Clamp( new( Value( prefix + "_col_r" ), Value( prefix + "_col_g" ), Value( prefix + "_col_b" ), intensity ),
							LightVector.Zero, LightVector.One );
					}
					result[ArchiveIndex.HashName( name )] = new( Math.Clamp( Value( "postfx_exposure" ), -5, 5 ),
						Math.Clamp( Value( "postfx_intensity_bloom" ), 0, 10 ), Math.Clamp( Value( "postfx_bright_pass_thresh", 1 ), 0, 2 ),
						Light( "light_artificial_int_down" ), Light( "light_artificial_int_up" ) );
				}
			}
			catch ( Exception ex ) when ( ex is IOException or InvalidDataException or XmlException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read {file.Stem}: {ex.Message}" );
			}
		}
		return result;
	}
}
