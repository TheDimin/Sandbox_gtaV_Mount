#if GTAV_STOCK_ENGINE
using ColorFormat = GtaV.StockVertexFormat;
#endif
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using GtaV.ManagedReader;
using NativeEngine;
using Sandbox;

namespace GtaV;

internal sealed partial class AssetLoader
{
	Model BuildTrevor()
	{
		var builder = Model.Builder.WithName( Path );
		Transform[] bindPose = null;

		var materials = new Dictionary<MaterialKey, Material>();
		var parts = new List<List<(Mesh Mesh, int Lod, float Distance)>>();
		Host.ReadTrevor( entry.Kind, (TrevorGarment)entry.Member, (int)entry.File, AddSkeleton, AddPart, AddAnimation, entry.Name, entry.WeaponId, entry.MagazineComponent );
		int lodCount = parts.SelectMany( part => part ).Max( section => section.Lod ) + 1;
		for ( int lod = 1; lod < lodCount; lod++ )
		{
			float distance = parts.SelectMany( part => part ).Where( section => section.Lod == lod )
				.Select( section => section.Distance ).Where( distance => distance > 0 && float.IsFinite( distance ) )
				.DefaultIfEmpty( 0 ).Min();
			if ( distance > 0 ) builder.WithLodDistance( lod, distance * PacketReader.UnitsPerMetre );
		}

		foreach ( var meshes in parts )
		{
			var sourceLevels = meshes.Select( section => section.Lod ).Distinct().Order().ToArray();
			foreach ( var section in meshes )
			{
				int level = Array.IndexOf( sourceLevels, section.Lod );
				int first = level == 0 ? 0 : section.Lod;
				int end = level + 1 < sourceLevels.Length ? sourceLevels[level + 1] : lodCount;
				builder.AddMeshForLodMask( section.Mesh, ((1 << end) - 1) ^ ((1 << first) - 1) );
			}
		}
		return builder.Create();

		void AddSkeleton( FragmentPose.BoneBinding[] source )
		{
			bindPose = CharacterAnimation.BuildBindPose( source );
			for ( int i = 0; i < source.Length; i++ )
			{
				var bone = source[i];
				var bind = bindPose[i];
				builder.AddBone( bone.Name, bind.Position, bind.Rotation, bone.Parent < 0 ? null : source[bone.Parent].Name );
			}
			if ( entry.Kind is not (Kind.CharacterGarment or Kind.WeaponHands) )
				TrevorRagdoll.Add( builder, source, bindPose );
		}

		void AddAnimation( FragmentPose.BoneBinding[] source, string name, AnimationDictionary.Segment segment, AnimationFrames.Animation animation )
		{
			if ( entry.Kind == Kind.WeaponHands )
				CharacterAnimation.AddSequence( builder, source, name, segment, animation, CharacterAnimation.ModelBasis, looping: false );
			else
				CharacterAnimation.Add( builder, source, name, segment, animation );
		}

		void AddPart( DrawableAsset drawable, CitizenBoneMap map, byte[] diffuse, Func<string, byte[]> resolveTexture )
		{
			var part = drawable.ReadSkinSkeleton();
			var textures = new Dictionary<DrawableAsset.Binding, TextureBinding>();
			var meshes = new List<(Mesh Mesh, int Lod, float Distance)>();
			parts.Add( meshes );
			Span<DrawableGeometry.Field> sourceFields = stackalloc DrawableGeometry.Field[52];
			var layout = new RawVertexField[sourceFields.Length];
			foreach ( var section in drawable.Sections )
			{
				var geometry = section.Geometry;
				int fieldCount = geometry.ReadFields( sourceFields );
				int position = -1, normal = -1, tangent = -1;
				for ( int i = 0; i < fieldCount; i++ )
				{
					var field = sourceFields[i];
					if ( field is { Slot: 0, Format: 6 } ) position = field.Offset;
					if ( field is { Slot: 4, Format: 6 } ) normal = field.Offset;
					if ( field is { Slot: 8, Format: 2 } ) tangent = field.Offset;
					layout[i] = field is { Slot: 20, Format: 30 }
						? new( field.Semantic, field.Index, geometry.Stride, ColorFormat.COLOR_FORMAT_R16G16B16A16_UINT )
						: new( field.Semantic, field.Index, field.Offset, (ColorFormat)field.Format );
				}
				if ( position < 0 || normal < 0 )
					throw new InvalidDataException( "A GTA character mesh requires float positions and normals." );

				var vertices = map.RemapVertices( part, geometry );
				int stride = geometry.Stride + CitizenBoneMap.IndexBytes;
				for ( int offset = 0; offset < vertices.Length; offset += stride )
				{
					ConvertCoordinates( vertices.AsSpan( offset + position, 12 ), PacketReader.UnitsPerMetre, 1 );
					ConvertCoordinates( vertices.AsSpan( offset + normal, 12 ), 1, 0 );
					if ( tangent >= 0 )
						ConvertCoordinates( vertices.AsSpan( offset + tangent, 12 ), 1, 0 );
				}

				var authored = section.Material;
				var key = new MaterialKey( authored.Bucket, authored.Name, authored.Preset, authored.DecalMask,
					diffuse is null ? Resolve( authored.Diffuse ) : new TextureBinding( null, diffuse ), Resolve( authored.Normal ), Resolve( authored.Specular ),
					authored.SpecularFalloff, authored.SpecularResponse );
				if ( !materials.TryGetValue( key, out var material ) )
				{
					bool skin = authored.Diffuse.Name?.StartsWith( "head_", StringComparison.OrdinalIgnoreCase ) == true
						|| authored.Diffuse.Name?.StartsWith( "hand_", StringComparison.OrdinalIgnoreCase ) == true;
					material = Material.FromShader( "shaders/gtav_world.shader" ).CreateCopy( $"gtav/characters/{entry.Name}_{materials.Count}.vmat" );
					material.Set( "g_flRoughnessScaleFactor", skin ? 1f : 1.2f );
					material.Set( "g_flDefaultRoughness", skin ? 0.62f : 0.85f );
					material.Set( "g_flDefaultReflectance", skin ? 0.04f : 0.025f );
					material.Set( "g_flMinimumRoughness", skin ? 0.58f : 0.76f );
					material.Set( "g_flReflectanceScale", skin ? 0.14f : 0.08f );
					material.Set( "g_flUseDefaultSurface", key.Specular == default ? 1f : 0f );
					material.Set( "g_flSpecFalloff", key.SpecFalloff );
					material.Set( "g_vSpecResponse", key.SpecResponse );
					ApplySurface( key.Color, material, "g_tColor" );
					ApplySurface( key.Normal, material, "g_tNormal" );
					ApplySurface( key.Specular, material, "g_tSpecular" );
					materials.Add( key, material );
				}
				if ( authored.Diffuse.Name?.StartsWith( "uppr_", StringComparison.OrdinalIgnoreCase ) == true )
					material.SetFeature( "F_RENDER_BACKFACES", 1 );
				var mesh = new Mesh( "character", material )
				{
					Bounds = new BBox(
						new Vector3( -section.Max.Y, section.Min.X, section.Min.Z + 1 ) * PacketReader.UnitsPerMetre,
						new Vector3( -section.Min.Y, section.Max.X, section.Max.Z + 1 ) * PacketReader.UnitsPerMetre )
				};
				mesh.CreateRawVertexBuffer( stride, geometry.VertexCount, vertices, layout.AsSpan( 0, fieldCount ) );
				mesh.CreateRawIndexBuffer( MemoryMarshal.Cast<byte, ushort>( geometry.Indices ) );
				meshes.Add( (mesh, section.Lod, section.Distance) );
			}

			TextureBinding Resolve( DrawableAsset.Binding binding )
			{
				if ( textures.TryGetValue( binding, out var texture ) ) return texture;
				texture = ResolveUncached( binding );
				textures.Add( binding, texture );
				return texture;
			}

			TextureBinding ResolveUncached( DrawableAsset.Binding binding )
			{
				if ( binding.Embedded.Length > 0 )
				{
					var bytes = new byte[binding.Embedded.Length];
					binding.Embedded.CopyTo( bytes );
					return new( null, bytes );
				}
				if ( string.IsNullOrEmpty( binding.Name ) ) return default;
				foreach ( var dictionary in drawable.TextureDictionaries )
					if ( Host.FindTextureAsset( dictionary, binding.Name ) is { } texture )
						return new( texture.Path, null );
				return resolveTexture( binding.Name ) is { Length: > 0 } authored ? new( null, authored ) : default;
			}
		}
	}

	static void ConvertCoordinates( Span<byte> vector, float scale, float height )
	{
		float x = BinaryPrimitives.ReadSingleLittleEndian( vector );
		float y = BinaryPrimitives.ReadSingleLittleEndian( vector[4..] );
		float z = BinaryPrimitives.ReadSingleLittleEndian( vector[8..] );
		BinaryPrimitives.WriteSingleLittleEndian( vector, -y * scale );
		BinaryPrimitives.WriteSingleLittleEndian( vector[4..], x * scale );
		BinaryPrimitives.WriteSingleLittleEndian( vector[8..], (z + height) * scale );
	}
}
