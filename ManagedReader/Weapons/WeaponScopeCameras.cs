using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal static class WeaponScopeCameras
{
	internal readonly record struct ZoomRange( float Minimum, float? Maximum );

	internal static Dictionary<uint, ZoomRange> ReadZoomRanges( ArchiveIndex index, ArchiveContent content )
	{
		var result = new Dictionary<uint, ZoomRange>();
		uint maximumFov = ArchiveIndex.HashName( "MaxFov", lower: false );
		foreach ( var file in index.Files.ToArray().Where( file => file.Stem == "cameras" &&
			file.Extension == ".ymt" && index.Ranks[file.Rank].Active )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			try
			{
				var bytes = content.Extract( file );
				if ( !PsoResource.HasHeader( bytes ) ) continue;
				var pso = new PsoResource( bytes );
				var rows = pso.Array( pso.Root, 0xF44C8C7F );
				var links = new Dictionary<uint, uint>();
				var zoom = new Dictionary<uint, ZoomRange>();
				for ( int i = 0; i < rows.Count; i++ )
				{
					var row = pso.ObjectAt( rows, i );
					if ( row.Type is not (0x30F82CB7 or 0x9A3D77A8) ) continue;
					uint id = pso.GetHash( row, 0xACEC22BE );
					if ( id == 0 ) continue;
					if ( row.Type == 0x30F82CB7 )
					{
						links[id] = pso.GetHash( row, 0xABF4E827 );
						continue;
					}

					var settings = pso.Structure( row, 0xB1D33BD1 );
					if ( settings.Type == 0x58A53D49 && pso.GetFloat( settings, 0x779E3A1A ) is > 0f and < 179f and { } fov )
					{
						float? maximum = pso.GetFloat( settings, maximumFov );
						zoom[id] = new( fov, maximum is < 179f && maximum > fov ? maximum : null );
					}
				}

				foreach ( var (camera, settings) in links )
				{
					if ( zoom.TryGetValue( settings, out var fov ) )
						result[camera] = fov;
				}
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or ArgumentOutOfRangeException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read GTA scope cameras {file.Directory}/{file.Stem}{file.Extension}: {error.Message}" );
			}
		}
		return result;
	}
}
