#if GTAV_STOCK_ENGINE
using System;
using System.Runtime.InteropServices;
using ColorFormat = GtaV.StockVertexFormat;
using Sandbox;

namespace GtaV;

internal enum StockVertexFormat
{
	COLOR_FORMAT_R32G32B32A32_FLOAT = 2,
	COLOR_FORMAT_R32G32B32_FLOAT = 6,
	COLOR_FORMAT_R16G16B16A16_FLOAT = 10,
	COLOR_FORMAT_R16G16B16A16_UINT = 12,
	COLOR_FORMAT_R32G32_FLOAT = 16,
	COLOR_FORMAT_R8G8B8A8_UNORM = 28,
	COLOR_FORMAT_R16G16_FLOAT = 34,
}

internal readonly record struct RawVertexField( string Semantic, int Index, int Offset, ColorFormat Format );

internal static class StockMeshUpload
{
	[StructLayout( LayoutKind.Sequential, Pack = 1 )]
	struct SkinVertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord( 0 )] public Vector4 Uv;
		[VertexLayout.Color] public Color32 Color;
		[VertexLayout.TexCoord( 1 )] public Vector2 DetailUv;
		[VertexLayout.BlendWeight] public Color32 Weights;
		[VertexLayout.BlendIndices] public Color32 Indices;
	}

	internal static void CreateRawVertexBuffer( this Mesh mesh, int stride, int count, ReadOnlySpan<byte> data, ReadOnlySpan<RawVertexField> fields )
	{
		var result = new SkinVertex[count];
		for ( int i = 0; i < count; i++ )
		{
			ref var vertex = ref result[i];
			vertex.Color = Color32.White;
			var row = data.Slice( checked(i * stride), stride );
			foreach ( var field in fields )
			{
				var value = row[field.Offset..];
				switch ( field.Semantic )
				{
					case "position": vertex.Position = MemoryMarshal.Read<Vector3>( value ); break;
					case "normal": vertex.Normal = MemoryMarshal.Read<Vector3>( value ); break;
					case "tangent": vertex.Tangent = ReadVector( value, field.Format ); break;
					case "color" when field.Index == 0: vertex.Color = MemoryMarshal.Read<Color32>( value ); break;
					case "texcoord" when field.Index == 0: vertex.Uv = ReadVector( value, field.Format ); break;
					case "texcoord" when field.Index == 1:
						var uv = ReadVector( value, field.Format );
						vertex.DetailUv = new Vector2( uv.x, uv.y );
						break;
					case "blendweight": vertex.Weights = MemoryMarshal.Read<Color32>( value ); break;
					case "blendindices":
						var indices = MemoryMarshal.Cast<byte, ushort>( value[..8] );
						vertex.Indices = new Color32( checked((byte)indices[0]), checked((byte)indices[1]),
							checked((byte)indices[2]), checked((byte)indices[3]) );
						break;
				}
			}
		}
		mesh.CreateVertexBuffer<SkinVertex>( count, result.AsSpan() );
	}

	static Vector4 ReadVector( ReadOnlySpan<byte> data, ColorFormat format ) => format switch
	{
		ColorFormat.COLOR_FORMAT_R32G32B32A32_FLOAT => MemoryMarshal.Read<Vector4>( data ),
		ColorFormat.COLOR_FORMAT_R32G32_FLOAT => new( MemoryMarshal.Read<float>( data ), MemoryMarshal.Read<float>( data[4..] ), 0, 0 ),
		ColorFormat.COLOR_FORMAT_R16G16_FLOAT => new( (float)MemoryMarshal.Read<Half>( data ), (float)MemoryMarshal.Read<Half>( data[2..] ), 0, 0 ),
		ColorFormat.COLOR_FORMAT_R16G16B16A16_FLOAT => new( (float)MemoryMarshal.Read<Half>( data ), (float)MemoryMarshal.Read<Half>( data[2..] ),
			(float)MemoryMarshal.Read<Half>( data[4..] ), (float)MemoryMarshal.Read<Half>( data[6..] ) ),
		_ => throw new NotSupportedException( $"Stock vertex upload does not support {format}." ),
	};

	internal static void CreateRawIndexBuffer( this Mesh mesh, ReadOnlySpan<ushort> data )
	{
		var indices = new int[data.Length];
		for ( int i = 0; i < indices.Length; i++ ) indices[i] = data[i];
		mesh.CreateIndexBuffer( indices.Length, indices.AsSpan() );
	}
}
#endif
