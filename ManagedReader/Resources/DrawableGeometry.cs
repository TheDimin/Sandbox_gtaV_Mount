using System;
using System.IO;
using System.Runtime.InteropServices;
using static GtaV.ManagedReader.MetaResource;

namespace GtaV.ManagedReader;

internal readonly struct DrawableGeometry
{
	internal readonly record struct Field( byte Slot, int Offset, byte Format )
	{
		internal string Semantic => (Slot / 4) switch
		{
			0 => "position", 1 => "normal", 2 => "tangent", 3 => "binormal",
			4 => "blendweight", 5 => "blendindices", 6 => "color", _ => "texcoord",
		};
		internal int Index => Slot < 28 ? Slot % 4 : Slot - 28;
	}

	readonly RscResource resource;
	readonly ulong declaration, vertexData, indexData;
	readonly ulong bonePalette;
	readonly ushort boneCount;
	readonly bool enhanced;
	readonly byte[] selectedVertices, selectedIndices;
	internal ReadOnlySpan<byte> Vertices => selectedVertices is not null ? selectedVertices : resource.Array( vertexData, VertexCount, Stride );
	internal ReadOnlySpan<byte> Indices => selectedIndices is not null ? selectedIndices : resource.Array( indexData, IndexCount, sizeof(ushort) );
	internal ReadOnlySpan<ushort> BonePalette => MemoryMarshal.Cast<byte, ushort>( resource.Array( bonePalette, boneCount, sizeof(ushort) ) );
	internal int VertexCount { get; }
	internal int IndexCount { get; }
	internal int Stride { get; }
	internal bool IsEmpty => VertexCount == 0 || IndexCount == 0;

	internal DrawableGeometry( RscResource resource, ulong pointer, bool enhanced )
	{
		this.resource = resource;
		this.enhanced = enhanced;
		var geometry = resource.At( pointer, 0x74 );
		bonePalette = Pointer( geometry, 0x68 );
		boneCount = Short( geometry, 0x72 );
		ulong vertexBuffer = Pointer( geometry, 0x18 ), indexBuffer = Pointer( geometry, 0x38 );
		if ( vertexBuffer != 0 )
		{
			var buffer = resource.At( vertexBuffer, enhanced ? 0x40 : 0x38 );
			if ( enhanced )
			{
				Stride = Short( buffer, 12 );
				VertexCount = checked((int)Word( buffer, 8 ));
				declaration = Pointer( buffer, 0x38 );
				vertexData = Pointer( buffer, 0x18 );
			}
			else
			{
				Stride = Short( buffer, 8 );
				if ( Stride == 0 ) Stride = Short( geometry, 0x70 );
				VertexCount = checked((int)Word( buffer, 0x18 ));
				if ( VertexCount == 0 ) VertexCount = Short( geometry, 0x60 );
				declaration = Pointer( buffer, 0x30 );
				vertexData = Pointer( buffer, 0x10 );
				if ( vertexData == 0 ) vertexData = Pointer( buffer, 0x20 );
			}
			if ( Vertices.IsEmpty && VertexCount != 0 ) throw new InvalidDataException( "The geometry has no vertex data." );
		}
		if ( indexBuffer != 0 )
		{
			var buffer = resource.At( indexBuffer, enhanced ? 0x20 : 0x18 );
			if ( enhanced && Short( buffer, 12 ) != sizeof(ushort) )
				throw new InvalidDataException( "Unknown geometry index format." );
			uint count = Word( buffer, 8 );
			if ( count == 0 ) count = Word( geometry, 0x58 );
			indexData = Pointer( buffer, enhanced ? 0x18 : 0x10 );
			IndexCount = indexData != 0 ? checked((int)count) : 0;
			_ = Indices.Length;
		}
	}

	DrawableGeometry( in DrawableGeometry source, byte[] vertices, byte[] indices )
	{
		this = source;
		selectedVertices = vertices;
		selectedIndices = indices;
		VertexCount = vertices.Length / Stride;
		IndexCount = indices.Length / sizeof(ushort);
	}

	internal DrawableGeometry SelectPanel( in FragmentPose pose, int rigidBone, uint variant )
	{
		var visible = new bool[pose.BoneCount];
		for ( int i = 0; i < visible.Length; i++ ) visible[i] = pose.IncludesPanelBone( i, variant );
		return SelectBones( visible, rigidBone, pose.IncludesPanelBone( -1, variant ) );
	}

	internal DrawableGeometry SelectBones( ReadOnlySpan<bool> visible, int rigidBone, bool includeUnbound = true )
	{
		Span<Field> fields = stackalloc Field[52];
		int count = ReadFields( fields );
		int joints = -1, weights = -1;
		foreach ( var field in fields[..count] )
		{
			if ( field.Slot == 20 ) joints = field.Offset;
			if ( field.Slot == 16 ) weights = field.Offset;
		}
		if ( joints < 0 ) return ((uint)rigidBone < visible.Length ? visible[rigidBone] : includeUnbound) ? this : default;

		var palette = BonePalette;
		Span<bool> doorBones = stackalloc bool[256];
		for ( int i = 0; i < doorBones.Length; i++ )
		{
			int bone = palette.IsEmpty ? i : i < palette.Length ? palette[i] : -1;
			doorBones[i] = (uint)bone < visible.Length ? visible[bone] : includeUnbound;
		}
		if ( !doorBones.Contains( false ) ) return this;

		var vertices = Vertices;
		var source = MemoryMarshal.Cast<byte, ushort>( Indices );
		var belongs = new bool[VertexCount];
		bool allVisible = true;
		for ( int i = 0; i < VertexCount; i++ )
		{
			var vertex = vertices.Slice( i * Stride, Stride );
			int best = 0;
			for ( int j = 1; weights >= 0 && j < 4; j++ )
				if ( vertex[weights + j] > vertex[weights + best] ) best = j;
			belongs[i] = doorBones[vertex[joints + best]];
			allVisible &= belongs[i];
		}
		if ( allVisible ) return this;

		using var compact = new MemoryStream();
		using var triangles = new MemoryStream();
		using var writer = new BinaryWriter( triangles );
		var remap = new int[VertexCount];
		Array.Fill( remap, -1 );
		for ( int i = 0; i < source.Length; i += 3 )
		{
			int votes = 0;
			foreach ( ushort index in source.Slice( i, 3 ) )
				if ( belongs[index] ) votes++;
			if ( votes < 2 ) continue;
			foreach ( ushort index in source.Slice( i, 3 ) )
			{
				if ( remap[index] < 0 )
				{
					remap[index] = checked((int)(compact.Length / Stride));
					compact.Write( vertices.Slice( index * Stride, Stride ) );
				}
				writer.Write( checked((ushort)remap[index]) );
			}
		}
		return triangles.Length == 0 ? default : new DrawableGeometry( this, compact.ToArray(), triangles.ToArray() );
	}

	internal int ReadFields( Span<Field> fields )
	{
		if ( declaration == 0 ) throw new InvalidDataException( "The geometry has no vertex declaration." );
		return enhanced ? ReadEnhancedFields( fields, resource.At( declaration, 320 ) )
			: ReadLegacyFields( fields, resource.At( declaration, 16 ) );
	}

	int ReadEnhancedFields( Span<Field> fields, ReadOnlySpan<byte> declaration )
	{
		if ( ((Word( declaration, 312 ) >> 2) & 0xFF) != Stride )
			throw new InvalidDataException( "The vertex stride does not match the Enhanced declaration." );
		int count = 0;
		for ( int slot = 0; slot < 52; slot++ )
		{
			byte format = declaration[260 + slot];
			if ( format == 0 ) continue;
			int offset = checked((int)Word( declaration, slot * sizeof(uint) ));
			if ( declaration[208 + slot] != Stride || offset > Stride - FormatSize( format ) )
				throw new InvalidDataException( "An Enhanced vertex field is outside its interleaved stream." );
			fields[count++] = new Field( (byte)slot, offset, format );
		}
		return count;
	}

	int ReadLegacyFields( Span<Field> fields, ReadOnlySpan<byte> declaration )
	{
		ReadOnlySpan<byte> slots = [0, 16, 20, 4, 24, 25, 28, 29, 30, 31, 32, 33, 34, 35, 8, 12];
		uint mask = Word( declaration, 0 );
		ulong types = Pointer( declaration, 8 );
		int count = 0, offset = 0;
		for ( int i = 0; i < slots.Length; i++ )
		{
			if ( (mask & (1u << i)) == 0 ) continue;
			int slot = slots[i];
			byte format = ((types >> (4 * i)) & 15) switch
			{
				1 => 34,
				2 => 41,
				3 => 10,
				5 => 16,
				6 => 6,
				7 => 2,
				8 or 9 => i == 2 ? (byte)30 : (byte)28,
				10 => 31,
				_ => throw new InvalidDataException( "Unknown Legacy vertex field format." ),
			};
			fields[count++] = new Field( (byte)slot, offset, format );
			offset += FormatSize( format );
		}
		if ( offset != Stride ) throw new InvalidDataException( "The vertex stride does not match the Legacy declaration." );
		return count;
	}

	static int FormatSize( byte format ) => format switch
	{
		2 => 16,
		6 => 12,
		10 or 16 => 8,
		28 or 30 or 31 or 34 or 41 => 4,
		_ => throw new InvalidDataException( $"Unknown vertex format {format}." ),
	};
}
