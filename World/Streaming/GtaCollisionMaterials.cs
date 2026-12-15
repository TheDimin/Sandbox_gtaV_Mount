using System;
using System.Collections.Generic;
using Sandbox;

namespace GtaV;

public sealed class GtaCollisionMaterials : Component
{
	ushort[] materials;
	IReadOnlyList<string> names;

	internal void Initialize( ushort[] materials, IReadOnlyList<string> names )
	{
		this.materials = materials;
		this.names = names;
		GameObject.Tags.Add( "gtav-collision-materials" );
	}

	public string GetMaterialName( int triangle )
	{
		if ( materials is null || (uint)triangle >= (uint)materials.Length ) return null;
		int material = materials[triangle];
		return material < names.Count ? names[material] : null;
	}

	internal static ushort[] MatchCookedMesh( PhysicsBodyBuilder body, PhysicsGroupDescription physics, byte[] inputMaterials )
	{
#if GTAV_STOCK_ENGINE
		return null;
#else
		if ( body?.Meshes is not [{ } inputMesh] || physics.Parts is not [{ Meshes: [{ } cookedMesh] }] ) return null;
		using var stage = new StreamMeasurements.Stage( "collision.match_materials" );
		return MatchCookedTriangles( inputMesh.Vertices, inputMesh.Indices, inputMaterials, cookedMesh.GetVertices(), cookedMesh.GetIndices() );
#endif
	}

	internal static ushort[] MatchCookedTriangles( Vector3[] inputVertices, uint[] inputIndices, byte[] inputMaterials,
		Vector3[] cookedVertices, int[] cookedIndices )
	{
		var input = new Dictionary<Triangle, ushort>( inputMaterials.Length );
		for ( int i = 0; i < inputMaterials.Length; i++ )
		{
			int offset = i * 3;
			var key = Triangle.Create( inputVertices[inputIndices[offset]], inputVertices[inputIndices[offset + 1]], inputVertices[inputIndices[offset + 2]] );
			ushort material = inputMaterials[i];
			if ( !input.TryAdd( key, material ) && input[key] != material ) input[key] = ushort.MaxValue;
		}
		var result = new ushort[cookedIndices.Length / 3];
		for ( int i = 0; i < result.Length; i++ )
		{
			int offset = i * 3;
			var key = Triangle.Create( cookedVertices[cookedIndices[offset]], cookedVertices[cookedIndices[offset + 1]], cookedVertices[cookedIndices[offset + 2]] );
			result[i] = input.GetValueOrDefault( key, ushort.MaxValue );
		}
		return result;
	}

	readonly record struct Triangle( Vector3 A, Vector3 B, Vector3 C )
	{
		internal static Triangle Create( Vector3 a, Vector3 b, Vector3 c )
		{
			if ( Compare( a, b ) > 0 ) (a, b) = (b, a);
			if ( Compare( b, c ) > 0 ) (b, c) = (c, b);
			if ( Compare( a, b ) > 0 ) (a, b) = (b, a);
			return new( a, b, c );
		}

		static int Compare( Vector3 a, Vector3 b )
		{
			int order = a.x.CompareTo( b.x );
			if ( order != 0 ) return order;
			order = a.y.CompareTo( b.y );
			return order != 0 ? order : a.z.CompareTo( b.z );
		}
	}
}
