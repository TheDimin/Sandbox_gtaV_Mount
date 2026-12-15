using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using NumericsMatrix = System.Numerics.Matrix4x4;
using NumericsVector = System.Numerics.Vector4;

namespace GtaV.ManagedReader;

internal static class ModelRenderPacket
{
	internal const int VehicleLiveryFlag = 0x8;
	internal const int WeaponPaletteFlag = 0x10;
	internal const int VehicleAuxiliaryUvFlag = 0x20;
	internal const int VehicleSecondaryUvFlags = VehicleLiveryFlag | VehicleAuxiliaryUvFlag;
	internal const int VehicleSkinFlag = 0x40;
	internal const int VehiclePanelFlag = 0x400;
	internal const int VehiclePaintFlag = 0x800;
	internal const int MaterialEffectFlag = 0x80;
	internal const int PaintSlotShift = 16;
	internal const int PaintSlotMask = 7 << PaintSlotShift;
	internal const int VehicleAlternatePaintUvFlag = 1 << 19;
	internal const int ExtraChoiceShift = 20;
	internal const float GlassTintPayload = -1f;
	internal static int Lod( int flags ) => (flags >> 12) & 15;

	internal static bool IsVehicleInterior( uint shader ) => shader is 0xF5579485 or 0x2A92AEE4;

	internal static bool IsVehicleInnerGlass( uint shader ) => shader == 0xC9866CC2;
	internal static bool IsVehicleGlass( uint shader ) => shader == 0x7C98D207 || IsVehicleInnerGlass( shader );
	internal static bool UsesVehicleDirtVertexUv( uint effect ) =>
		IsVehicleGlass( effect ) || IsVehicleTire( effect ) || IsVehicleMesh( effect ) ||
		IsVehicleTrack( effect ) || IsVehicleEmissive( effect ) || effect is VehicleSirenLamp or VehicleDetail;
	internal static bool HasVehicleDirt( int flags, uint effect ) => (flags & VehiclePaintFlag) != 0 || UsesVehicleDirtVertexUv( effect );
	internal static int VehicleDirtUvIndex( uint effect ) => effect is VehicleMesh2Environment or 0x86598BEFu ? 2 : 1;
	internal const uint VehicleLamp = 0xE515A6E7;
	const uint VehicleSirenLamp = 0xBA93E3BF;
	internal const uint VehicleTire = 0x1D5F09CE;
	internal const uint VehicleTireEmissive = 0x754F6E06;
	internal static bool IsVehicleTire( uint shader ) => shader is VehicleTire or VehicleTireEmissive;
	internal const uint VehicleMesh = 0xD963B58B;
	const uint VehicleMesh2Environment = 0xA62A444E;
	internal static bool IsVehicleMesh( uint shader ) => shader is VehicleMesh or 0xED5D39C0 or VehicleMesh2Environment;
	internal static bool HasPackedWideSpecular( uint shader ) => shader is VehicleTire or VehicleMesh;
	internal static bool IsVehicleEmissive( uint shader ) => shader is 0x5E1A9CB5 or 0x833B47F2;
	internal static bool IsVehicleBlurredRotor( uint shader ) => shader is 0x2A996272 or 0xD387E65D;
	internal static bool IsVehicleTrack( uint shader ) => shader is 0x39960EA5 or 0xF36CFB59 or 0x2932DDCC or 0x84FB9684 or 0x0FA9ECE2 or 0x2E31D449;
	internal static bool HasVertexColor( int flags, uint effect ) =>
		(flags & 7) == 2 || IsTerrain( effect ) || effect is VehicleLamp or VehicleTireEmissive || IsVehicleMesh( effect ) || IsVehicleEmissive( effect ) || (flags & (VehicleSkinFlag | VehiclePaintFlag)) != 0;

	internal const uint VehicleBadges = 0xFFE6FBEA;
	const uint VehicleBasic = 0xEDBC397A;
	const uint VehicleGeneric = 0x2CE663AB;
	const uint VehicleDetail = 0x60D16E80;
	const uint VehicleDetail2 = 0x1FA3ECEE;
	internal static bool IsVehicleDetail( uint shader ) => shader is VehicleDetail or VehicleDetail2;
	const uint VehicleCutout = 0x2239AB26;
	internal static bool IsVehicleDecal( uint shader ) => shader is VehicleBadges or 0x57FD87B6 or 0x7A016DE7;
	internal static bool IsVehicleTrim( uint shader ) =>
		IsVehicleDecal( shader ) || IsVehicleMesh( shader ) || IsVehicleTire( shader ) || IsVehicleEmissive( shader ) ||
		IsVehicleBlurredRotor( shader ) || IsVehicleTrack( shader ) || IsVehicleDetail( shader ) ||
		shader is VehicleBasic or VehicleGeneric or VehicleSirenLamp or VehicleCutout or
			0x79218A98 or 0x0F8BD089 or VehicleLamp or 0x0A853C1A;

	internal static bool HasTrimFresnel( uint effect ) =>
		IsVehicleInterior( effect ) || (IsVehicleTrim( effect ) && !IsVehicleTire( effect ) && !IsVehicleMesh( effect ));

	internal const uint WeaponNormalSpecAlpha = 0x3DC5551F;
	internal const uint WeaponEmissiveAlpha = 0x59B24D3D;
	internal static bool UsesWeaponDetail( uint shader ) => shader is 0x5FF02C23u or 0x71A93F43u;

	internal static bool IsRiverSurface( uint shader ) => shader is
		0x38B8A4BBu or
		0x81CC67B3u or
		0x938E5D80u or
		0xDB72E78Fu;

	internal static bool IsTerrain( uint shader ) => shader is
		0x08327E14 or 0x119D5B03 or 0x18E4A4A5 or 0x26894EF4 or 0x26F44B20 or
		0x708F32FA or 0x8355BDD9 or 0x8A0B759D or 0x8F3DF5BD or 0x943081A5 or
		0x9727947C or 0x9B081DC2 or 0xB5DC8364 or 0xB989DE51 or 0xCAB475D5 or
		0xE8AA4C60 or 0xEC585E67 or 0xF4B9C22C or 0xF98200C6 or 0xFD51E359;

	internal const int TerrainTextureCount = 7;
	internal static bool UsesTerrainColorMap( uint shader ) => shader is 0x119D5B03 or 0x18E4A4A5 or 0xEC585E67 or 0xF98200C6;

	internal const uint StrongEmissive = 0x0C3A3E76;
	internal static bool IsWorldEmissive( uint shader ) => shader is 0x8F245469 or StrongEmissive;
	internal static bool IsCloth( uint shader ) => shader is 0x5B8159EC or 0x95536566 or 0xBDC29CCC or 0xC92CBED1;

	internal static bool RetainsMaterialEffect( uint shader )
		=> IsCloth( shader ) || IsWorldEmissive( shader ) || shader is WeaponNormalSpecAlpha or WeaponEmissiveAlpha ||
			IsRiverSurface( shader ) || IsTerrain( shader ) || IsVehicleInterior( shader ) || IsCustomizationShader( shader ) || DrawableAsset.UsesPackedWeaponSpecular( shader );

	static bool IsCustomizationShader( uint shader ) =>
		IsVehicleGlass( shader ) || IsVehicleTrim( shader ) || shader == 0x8A7A2BEF;

	internal static bool HasSurfaceDetail( uint shader ) =>
		UsesWeaponDetail( shader ) || IsWorldEmissive( shader ) || IsVehicleEmissive( shader ) || shader == VehicleTireEmissive || IsVehicleDetail( shader ) ||
		HasPackedWideSpecular( shader ) || VehiclePaintVariant.Find( shader ).Exists;

	internal static System.Numerics.Vector3? ReadScopeLensCenter( DrawableAsset drawable )
	{
		var lenses = drawable.Sections.Where( section => section.Material.Name == WeaponNormalSpecAlpha &&
			section.Material.Diffuse.Name?.Contains( "glass", StringComparison.OrdinalIgnoreCase ) == true ).ToArray();
		if ( lenses.Length == 0 ) return null;

		int lod = lenses.Min( section => section.Lod );
		var min = new System.Numerics.Vector3( float.PositiveInfinity );
		var max = new System.Numerics.Vector3( float.NegativeInfinity );
		Span<DrawableGeometry.Field> fields = stackalloc DrawableGeometry.Field[52];
		foreach ( var section in lenses )
		{
			if ( section.Lod != lod ) continue;
			var geometry = section.Geometry;
			var position = Find( fields[..geometry.ReadFields( fields )], 0 );
			if ( position.Format == 0 ) continue;
			var transform = drawable.TransformAt( section.Transform );
			for ( int i = 0; i < geometry.VertexCount; i++ )
			{
				var vertex = Decode( geometry.Vertices.Slice( i * geometry.Stride, geometry.Stride ), position );
				var point = System.Numerics.Vector3.Transform( new( vertex.X, vertex.Y, vertex.Z ), transform );
				min = System.Numerics.Vector3.Min( min, point );
				max = System.Numerics.Vector3.Max( max, point );
			}
		}
		var center = (min + max) * 0.5f;
		return float.IsFinite( center.X ) && float.IsFinite( center.Y ) && float.IsFinite( center.Z ) ? center : null;
	}

	internal static System.Numerics.Vector3? ReadFrontSight( DrawableAsset drawable, System.Numerics.Vector3 bore, bool separateSight )
	{
		Span<DrawableGeometry.Field> fields = stackalloc DrawableGeometry.Field[52];
		System.Numerics.Vector3? frontSight = null;
		foreach ( var section in drawable.Sections )
		{
			if ( section.Lod != 0 || section.Material.Bucket != 0 ) continue;
			var geometry = section.Geometry;
			var field = Find( fields[..geometry.ReadFields( fields )], 0 );
			if ( field.Format == 0 ) continue;
			var vertices = new System.Numerics.Vector3[geometry.VertexCount];
			var transform = drawable.TransformAt( section.Transform );
			for ( int i = 0; i < vertices.Length; i++ )
			{
				var vertex = Decode( geometry.Vertices.Slice( i * geometry.Stride, geometry.Stride ), field );
				vertices[i] = System.Numerics.Vector3.Transform( new( vertex.X, vertex.Y, vertex.Z ), transform );
			}
			var indices = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>( geometry.Indices );
			for ( int i = 0; i + 2 < indices.Length; i += 3 )
			{
				if ( indices[i] >= vertices.Length || indices[i + 1] >= vertices.Length || indices[i + 2] >= vertices.Length ) continue;
				var a = vertices[indices[i]];
				var b = vertices[indices[i + 1]];
				var c = vertices[indices[i + 2]];
				CheckEdge( a, b );
				CheckEdge( b, c );
				CheckEdge( c, a );
			}
		}
		return frontSight;

		void CheckEdge( System.Numerics.Vector3 a, System.Numerics.Vector3 b )
		{
			if ( (a.Y > bore.Y && b.Y > bore.Y) || (a.Y < bore.Y && b.Y < bore.Y) ) return;
			var p = a.Y == b.Y ? (a.Z > b.Z ? a : b) : System.Numerics.Vector3.Lerp( a, b, (bore.Y - a.Y) / (b.Y - a.Y) );
			if ( p.X <= (separateSight ? 0f : bore.X * 0.5f) || p.Z <= bore.Z ) return;
			if ( frontSight is null || p.Z > frontSight.Value.Z ) frontSight = p;
		}
	}

	internal static BinaryReader Read( MountedDrawable drawable, FragmentPose.BoneBinding[] bones = null, bool highOnly = false, bool visualOnly = false )
	{
		var model = drawable.Geometry;
		using var packet = new MountPacket();
		var writer = packet.Writer;
		int choices = model.VehicleExtraChoices.Length;
		writer.Write( choices > 1 ? ~model.TextureDictionaries.Length : model.TextureDictionaries.Length );
		foreach ( var dictionary in model.TextureDictionaries ) MountPacket.WriteText( writer, dictionary );
		if ( choices > 1 )
		{
			MountPacket.WriteText( writer, model.VehicleExtraGroup );
			writer.Write( choices );
		}
		if ( drawable.HighDetail is { Sections.Count: > 0 } high ) WriteSections( high, true );
		if ( !highOnly ) WriteSections( model, false );
		writer.Write( 0 );
		if ( !visualOnly ) drawable.Metadata.BaseStream.CopyTo( writer.BaseStream );
		return packet.Finish();

		void WriteSections( DrawableAsset source, bool highDetail )
		{
			var sourceBones = bones is null ? null : highDetail ? source.ReadVehicleBones() : bones;
			var remap = sourceBones is null ? null : Array.ConvertAll( sourceBones, b => Array.FindIndex( bones, target => target.Tag == b.Tag && target.Name == b.Name ) );
			Span<DrawableGeometry.Field> fields = stackalloc DrawableGeometry.Field[52];
			int previewLod = visualOnly && source.Sections.Count > 0 ? source.Sections.Min( section => section.Lod ) : 0;
			foreach ( var section in source.Sections )
			{
				if ( visualOnly && section.Lod != previewLod ) continue;
				var geometry = section.Geometry;
				var material = section.Material;
				bool decal = material.Bucket == 2;
				bool vehiclePaint = material.VehiclePaint;
				var paintVariant = VehiclePaintVariant.Find( material.Name );
				bool hasEffect = vehiclePaint || RetainsMaterialEffect( material.Name );
				var layout = fields[..geometry.ReadFields( fields )];
				var secondaryUv = Find( layout, 29 );
				var paintUv = material.Name switch
				{
					0x86598BEFu => secondaryUv,
					0x77F6EF2Au => Find( layout, 30 ),
					_ => default
				};
				bool hasPaintUv = vehiclePaint && paintUv.Format != 0;
				bool dirtUsesVertexUv = paintVariant.DirtUsesAuxiliaryUv || UsesVehicleDirtVertexUv( material.Name );
				var auxiliaryUv = VehicleDirtUvIndex( material.Name ) == 2 ? Find( layout, 30 ) : secondaryUv;
				bool terrain = material.Terrain is not null;
				bool usesDetailUv = IsVehicleDetail( material.Name ) && !string.IsNullOrEmpty( material.DetailNormal.Name );
				bool useAuxiliaryUv = terrain || (auxiliaryUv.Format != 0 &&
					(paintVariant.SpecularUv1 || usesDetailUv || (dirtUsesVertexUv && !string.IsNullOrEmpty( material.Dirt.Name ))));
				bool hasLivery = secondaryUv.Format != 0 && material.Livery.Name is { Length: > 0 };
				bool hasPalette = !string.IsNullOrEmpty( material.Palette.Name );
				bool specular = terrain || vehiclePaint || ModelRenderPacket.IsVehicleGlass( material.Name ) || !string.IsNullOrEmpty( material.Specular.Name );
				int lod = visualOnly ? 0 : section.Lod;
				float distance = section.Distance;
				if ( !visualOnly && drawable.VehicleDistances is { } distances )
				{
					if ( highDetail && lod != 0 ) continue;
					if ( !highDetail && drawable.HighDetail is { Sections.Count: > 0 } ) lod++;
					if ( lod > 0 ) distance = distances[highDetail || drawable.HighDetail is { Sections.Count: > 0 } ? lod - 1 : lod];
				}
				writer.Write( geometry.VertexCount );
				int flags = material.Bucket | (material.PrimaryPaint ? 0x100 : 0) | (specular ? 0x200 : 0)
					| (hasPalette ? WeaponPaletteFlag : 0) | (hasLivery ? VehicleLiveryFlag : 0) | (useAuxiliaryUv ? VehicleAuxiliaryUvFlag : 0)
					| (remap is { Length: > 0 } ? VehicleSkinFlag : 0) | (vehiclePaint ? VehiclePaintFlag : 0) | (hasEffect ? MaterialEffectFlag : 0)
					| (section.Panel != 0 ? VehiclePanelFlag : 0) | (hasPaintUv ? VehicleAlternatePaintUvFlag : 0) | lod << 12 | material.PaintSlot << PaintSlotShift | (int)(section.ExtraChoices << ExtraChoiceShift);
				writer.Write( flags );
				bool hasVertexColor = HasVertexColor( flags, material.Name );
				if ( lod > 0 ) writer.Write( distance );
				if ( section.Panel != 0 ) writer.Write( section.Panel );
				if ( decal )
				{
					writer.Write( material.Name );
					writer.Write( material.Preset );
					WriteVector( writer, material.DecalMask );
				}
				else if ( hasEffect ) writer.Write( material.Name );
				WriteTexture( writer, material.Diffuse );
				WriteTexture( writer, material.Normal );
				if ( terrain )
					foreach ( var texture in material.Terrain )
						WriteTexture( writer, texture );
				if ( hasLivery ) WriteTexture( writer, material.Livery );
				if ( hasPalette )
				{
					WriteTexture( writer, material.Palette );
					writer.Write( material.PaletteRow );
				}
				if ( HasSurfaceDetail( material.Name ) )
				{
					WriteTexture( writer, material.DetailNormal );
					WriteVector( writer, material.DetailSettings );
				}
				if ( HasVehicleDirt( flags, material.Name ) )
				{
					WriteTexture( writer, material.Dirt );
					WriteVector( writer, material.DirtColor );
				}
				if ( specular )
				{
					writer.Write( material.SpecularFalloff );
					WriteVector( writer, material.SpecularResponse );
					if ( vehiclePaint || HasTrimFresnel( material.Name ) ) writer.Write( material.GtaFresnel );
					if ( vehiclePaint )
					{
						WriteVector( writer, material.PaintWideSpecular ?? new System.Numerics.Vector4( 0f, 0f, 0f, -1f ) );
						WriteVector( writer, material.PaintSpecularSettings );
					}
					WriteTexture( writer, material.Specular );
				}
				var position = Find( layout, 0 );
				var normal = Find( layout, 4 );
				var tangent = Find( layout, 8 );
				var color = Find( layout, 24 );
				var terrainColor = terrain ? Find( layout, 25 ) : default;
				var uv = Find( layout, 28 );
				var transform = source.TransformAt( section.Transform );
				var vertices = geometry.Vertices;
				for ( int i = 0; i < geometry.VertexCount; i++ )
				{
					var vertex = vertices.Slice( i * geometry.Stride, geometry.Stride );
					WriteTransformed( writer, Decode( vertex, position ), transform, 1 );
					WriteTransformed( writer, Decode( vertex, normal ), transform, 0 );
					var coordinates = Decode( vertex, uv );
					writer.Write( coordinates.X );
					writer.Write( coordinates.Y );
					var direction = Decode( vertex, tangent );
					WriteTransformed( writer, direction, transform, 0 );
					writer.Write( direction.W );
					if ( hasVertexColor )
					{
						var tint = color.Format == 0 ? NumericsVector.One : Decode( vertex, color );
						if ( terrain )
						{
							var weights = Decode( vertex, terrainColor );
							tint = new NumericsVector( tint.X, weights.Y, weights.Z, color.Format == 0 ? 0f : tint.W );
						}
						writer.Write( ColorByte( tint.X ) );
						writer.Write( ColorByte( tint.Y ) );
						writer.Write( ColorByte( tint.Z ) );
						writer.Write( ColorByte( tint.W ) );
					}
					if ( useAuxiliaryUv || hasLivery )
					{
						var coordinates1 = terrain && secondaryUv.Format == 0 ? coordinates : Decode( vertex, useAuxiliaryUv ? auxiliaryUv : secondaryUv );
						writer.Write( coordinates1.X );
						writer.Write( coordinates1.Y );
					}
					if ( hasPaintUv )
					{
						var paintCoordinates = Decode( vertex, paintUv );
						writer.Write( paintCoordinates.X );
						writer.Write( paintCoordinates.Y );
					}
				}
				writer.Write( geometry.IndexCount );
				writer.Write( geometry.Indices );
				if ( remap is { Length: > 0 } )
					WriteSkin( writer, geometry, layout, section.RigidBone, remap );
			}
		}
	}

	static void WriteSkin( BinaryWriter writer, DrawableGeometry geometry, ReadOnlySpan<DrawableGeometry.Field> layout, int rigidBone, int[] remap )
	{
		var weights = Find( layout, 16 );
		var joints = Find( layout, 20 );
		bool weighted = weights.Format == 28 && joints.Format == 30;
		if ( weights.Format != 0 && !weighted ) throw new InvalidDataException( "Unsupported vehicle skin layout." );
		var palette = geometry.BonePalette;
		var vertices = geometry.Vertices;
		for ( int i = 0; i < geometry.VertexCount; i++ )
		{
			var v = vertices.Slice( i * geometry.Stride, geometry.Stride );
			writer.Write( weighted ? BinaryPrimitives.ReadUInt32LittleEndian( v[weights.Offset..] ) : 255u );
			for ( int j = 0; j < 4; j++ )
			{
				int bone = rigidBone;
				if ( weighted && v[weights.Offset + j] != 0 )
				{
					int joint = v[joints.Offset + j];
					bone = palette.IsEmpty ? joint : palette[joint];
				}
				else if ( j != 0 || weighted ) bone = 0;
				if ( (uint)bone >= remap.Length || remap[bone] < 0 ) throw new InvalidDataException( "Missing vehicle skin bone." );
				writer.Write( checked((ushort)remap[bone]) );
			}
		}
	}

	static void WriteTexture( BinaryWriter writer, DrawableAsset.Binding binding )
	{
		MountPacket.WriteText( writer, binding.Name ?? string.Empty );
		binding.Embedded.Write( writer );
	}

	static DrawableGeometry.Field Find( ReadOnlySpan<DrawableGeometry.Field> fields, byte slot )
	{
		foreach ( var field in fields )
			if ( field.Slot == slot ) return field;
		return default;
	}

	static NumericsVector Decode( ReadOnlySpan<byte> vertex, DrawableGeometry.Field field )
	{
		var data = vertex[field.Offset..];
		return field.Format switch
		{
			0 => default,
			2 => new( Single( data, 0 ), Single( data, 4 ), Single( data, 8 ), Single( data, 12 ) ),
			6 => new( Single( data, 0 ), Single( data, 4 ), Single( data, 8 ), 0 ),
			10 => new( Half( data, 0 ), Half( data, 2 ), Half( data, 4 ), Half( data, 6 ) ),
			16 => new( Single( data, 0 ), Single( data, 4 ), 0, 0 ),
			28 or 30 => new( data[0] / 255f, data[1] / 255f, data[2] / 255f, data[3] / 255f ),
			31 => new( (sbyte)data[0] / 127f, (sbyte)data[1] / 127f, (sbyte)data[2] / 127f, (sbyte)data[3] / 127f ),
			34 => new( Half( data, 0 ), Half( data, 2 ), 0, 0 ),
			41 => new( Single( data, 0 ), 0, 0, 0 ),
			_ => throw new InvalidDataException( $"Unsupported GTA vertex format {field.Format}." )
		};

		static float Single( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadSingleLittleEndian( data[offset..] );
		static float Half( ReadOnlySpan<byte> data, int offset ) => (float)BinaryPrimitives.ReadHalfLittleEndian( data[offset..] );
	}

	static void WriteVector( BinaryWriter writer, NumericsVector value )
	{
		writer.Write( value.X );
		writer.Write( value.Y );
		writer.Write( value.Z );
		writer.Write( value.W );
	}

	static void WriteTransformed( BinaryWriter writer, NumericsVector value, in NumericsMatrix transform, float w )
	{
		writer.Write( value.X * transform.M11 + value.Y * transform.M21 + value.Z * transform.M31 + w * transform.M41 );
		writer.Write( value.X * transform.M12 + value.Y * transform.M22 + value.Z * transform.M32 + w * transform.M42 );
		writer.Write( value.X * transform.M13 + value.Y * transform.M23 + value.Z * transform.M33 + w * transform.M43 );
	}

	static byte ColorByte( float value ) => (byte)(Math.Clamp( value, 0f, 1f ) * 255f + 0.5f);
}
