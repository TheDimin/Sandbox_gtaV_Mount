#if GTAV_STOCK_ENGINE
using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using Sandbox;

namespace GtaV;

internal static class StockModelBuilder
{
	sealed record Groups( IReadOnlyList<string> Names, uint DefaultMask );
	static readonly ConditionalWeakTable<ModelBuilder, Groups> groups = new();

	internal static void AddDeferredMaterialGroup( this ModelBuilder builder, string name, Func<Material[]> build, Color? swatch = null )
		=> builder.AddMaterialGroup( name ).AddMaterials( build() );

	internal static void AddMeshForLodMask( this ModelBuilder builder, Mesh mesh, int mask )
	{
		for ( int level = 0; level < 8; level++ )
			if ( (mask & (1 << level)) != 0 ) builder.AddMesh( mesh, level );
	}

	internal static void WithExplicitMeshGroups( this ModelBuilder builder, IReadOnlyList<string> names, uint defaults )
		=> groups.Add( builder, new( names, defaults ) );

	internal static void AddMeshWithGroupMask( this ModelBuilder builder, Mesh mesh, int lod, uint mask )
	{
		if ( groups.TryGetValue( builder, out var group ) )
		{
			for ( int index = 0; index < group.Names.Count && index < 32; index++ )
				if ( (mask & (1u << index)) != 0 )
				{
					var name = group.Names[index];
					int separator = name.LastIndexOf( "_@", StringComparison.Ordinal );
					if ( separator > 0 && int.TryParse( name.AsSpan( separator + 2 ), out int choice ) && choice >= 0 )
						builder.AddMesh( mesh, lod, name[..separator], choice );
					else
						builder.AddMesh( mesh, lod, name, (group.DefaultMask & (1u << index)) != 0 ? 0 : 1 );
					return;
				}
		}
		if ( lod < 0 ) builder.AddMesh( mesh );
		else builder.AddMesh( mesh, lod );
	}
}
#endif
