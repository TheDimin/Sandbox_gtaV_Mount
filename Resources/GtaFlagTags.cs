using System;
using Sandbox;
using Sandbox.Rendering;

namespace GtaV;

internal static class GtaFlagTags
{
	static readonly string[] Archetype =
	[
		"wet-road-reflection", "dont-fade", "draw-last", "prop-climbable-by-ai",
		"suppress-hd-txds", "fixed", "dont-write-zbuffer", "tough-for-bullets",
		"generic", "has-animation", "has-uv-animation", "shadow-only",
		"damage-model", "dont-cast-shadows", "cast-texture-shadows", "dont-collide-with-flyer",
		"tree", "object", "override-physics-bounds", "autostart-animation",
		"pre-reflected-water-proxy", "drawable-water-reflection-proxy", "no-ai-cover", "no-player-cover",
		"ladder-deprecated", "has-cloth", "door-physics", "fixed-for-navigation",
		"dont-avoid-by-peds", "use-ambient-scale", "debug", "alpha-shadow"
	];

	static readonly string[] Placement =
	[
		"full-matrix", "low-priority", "no-local-collision", "lod-in-parent-map",
		"lod-adopt-me", "fixed", "interior-lod", null, null, null, null, null, null, null, null,
		"lod-alt-fade", "unused", "no-water-contact", "no-ped-spawn", "light-static-shad",
		"light-dynamic-shad", "light-ignore-time", "no-shadow-render", "shadow-render-only",
		"no-reflection", "reflection-only", "no-water-refl", "water-refl-only",
		"no-mirror-refl", "mirror-refl-only", null, null
	];

	static readonly string[] ArchetypeTags = BuildTags( "gta-archetype", Archetype );
	static readonly string[] PlacementTags = BuildTags( "gta-placement", Placement );

	internal static void AddArchetype( GameObject obj, uint flags ) => Add( obj, flags, ArchetypeTags );
	internal static void AddPlacement( GameObject obj, uint flags, uint archetype = 0 )
	{
		Add( obj, flags, PlacementTags );
		if ( (flags & ReflectionFlags) == 0 ) return;

#if !GTAV_STOCK_ENGINE
		var phases = RenderPhases( flags, archetype );
		if ( (phases & Phase.Camera) == 0 ) obj.Tags.Add( RenderViewExclusion.Camera );
		if ( (phases & Phase.Mirror) == 0 ) obj.Tags.Add( RenderViewExclusion.Mirror );
		if ( (phases & Phase.Water) == 0 ) obj.Tags.Add( RenderViewExclusion.Water );
		if ( (phases & Phase.Environment) == 0 ) obj.Tags.Add( RenderViewExclusion.Environment );
#endif
	}

	internal static bool UsesDefaultRenderPhases( uint placement, uint archetype ) =>
		RenderPhases( placement, archetype ) == RenderPhases( 0, 0 );

	internal static bool IsReflectionProxy( uint placement, uint archetype ) =>
		(placement & ReflectionFlags) != 0 && (RenderPhases( placement, archetype ) & (Phase.Camera | Phase.Shadow)) == 0;

	internal static void ApplyShadows( ModelRenderer renderer, uint archetype, uint placement )
	{
		if ( !renderer.IsValid() ) return;
		var phases = RenderPhases( placement, archetype );
		if ( (phases & Phase.Shadow) == 0 ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		else if ( (phases & Phase.Camera) == 0 ) renderer.RenderType = ModelRenderer.ShadowRenderType.ShadowsOnly;
	}

	const uint NoShadows = 1u << 22, OnlyShadows = 1u << 23;
	const uint NoReflections = 1u << 24, OnlyReflections = 1u << 25;
	const uint NoWater = 1u << 26, OnlyWater = 1u << 27;
	const uint NoMirror = 1u << 28, OnlyMirror = 1u << 29;
	const uint ReflectionFlags = NoReflections | OnlyReflections | NoWater | OnlyWater | NoMirror | OnlyMirror;
	const uint VisibilityFlags = ReflectionFlags | NoShadows | OnlyShadows;

	[Flags]
	enum Phase
	{
		Camera = 1,
		Shadow = 2,
		Mirror = 4,
		Water = 8,
		Environment = 16,
		Reflections = Mirror | Environment,
		All = Camera | Shadow | Reflections | Water
	}

	static Phase RenderPhases( uint flags, uint archetype )
	{
		if ( (archetype & (1u << 13)) != 0 ) flags |= NoShadows;
		if ( (archetype & (1u << 11)) != 0 ) flags |= OnlyShadows;

		switch ( flags & VisibilityFlags )
		{
			case OnlyWater | OnlyMirror: return Phase.Water | Phase.Mirror;
			case NoReflections | OnlyMirror: return Phase.All & ~Phase.Environment;
			case NoReflections | NoShadows | OnlyMirror: return Phase.All & ~(Phase.Environment | Phase.Shadow);
		}

		var phases = Phase.All;
		phases = Apply( phases, flags, NoShadows, OnlyShadows, Phase.Shadow );
		phases = Apply( phases, flags, NoReflections, OnlyReflections, Phase.Reflections );
		phases = Apply( phases, flags, NoWater, OnlyWater, Phase.Water );
		return Apply( phases, flags, NoMirror, OnlyMirror, Phase.Mirror );
	}

	static Phase Apply( Phase phases, uint flags, uint exclude, uint only, Phase view )
		=> (flags & exclude) != 0 ? phases & ~view : (flags & only) != 0 ? phases & view : phases;

	static string[] BuildTags( string prefix, string[] names )
	{
		var tags = new string[32];
		for ( int bit = 0; bit < tags.Length; bit++ )
		{
			string name = names[bit] is { } known ? $"{prefix}-{known}" : null;
			tags[bit] = name.IsValidTag() ? name : $"{prefix}-bit-{bit}";
		}
		return tags;
	}

	static void Add( GameObject obj, uint flags, string[] tags )
	{
		while ( flags != 0 )
		{
			obj.Tags.Add( tags[System.Numerics.BitOperations.TrailingZeroCount( flags )] );
			flags &= flags - 1;
		}
	}
}
