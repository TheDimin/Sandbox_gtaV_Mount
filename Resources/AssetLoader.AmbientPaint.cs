using System;
using System.Collections.Generic;
using System.Linq;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal sealed partial class AssetLoader
{
	const string GraphicsSeparator = " | Graphics ";

	(string Id, string Path, string Prefix)[] VehicleGraphics( List<(Material Material, MaterialKey Key)> slots )
	{
		var overlays = slots.Select( slot => slot.Key.Livery ).Where( binding => binding.Path is not null || binding.Embedded is { Length: > 0 } ).ToArray();
		if ( overlays.Length == 0 ) return [];
		var choices = new List<(string, string, string)> { ("Off", null, null) };
		string prefix = overlays.Select( binding => binding.Path )
			.FirstOrDefault( path => path?.Contains( "_sign_", StringComparison.OrdinalIgnoreCase ) == true );
		if ( prefix is null ) return choices.ToArray();
		prefix = prefix[..(prefix.LastIndexOf( "_sign_", StringComparison.OrdinalIgnoreCase ) + 6)];
		string model = entry.Name.Split( '/' )[1];
		if ( !Host.HasVehicleLivery( model ) ) return choices.ToArray();
		const int maxLiveries = 30;
		for ( int i = 1; i <= maxLiveries; i++ )
		{
			string path = $"{prefix}{i}.vtex";
			if ( Host.GetByPath( path ) is not AssetLoader ) break;
			choices.Add( ($"Livery {i}", path, prefix) );
		}
		return choices.ToArray();
	}

	void AddPaintAndGraphicsGroup( ModelBuilder builder, string name, List<(Material Material, MaterialKey Key)> slots,
		Func<Material[]> build, (string Id, string Path, string Prefix)[] graphics, string pearlRamp = null, Color? swatch = null )
	{
		if ( name == "Original" ) builder.AddMaterialGroup( name ).AddMaterials( build() );
		else builder.AddDeferredMaterialGroup( name, build, swatch );
		foreach ( var choice in graphics )
		{
			builder.AddDeferredMaterialGroup( name + GraphicsSeparator + choice.Id, () =>
			{
				var materials = build();
				for ( int i = 0; i < materials.Length; i++ )
				{
					var material = materials[i];
					var key = slots[i].Key;
					bool hasOverlay = key.Livery.IsBound;
					if ( hasOverlay && (choice.Path is null || key.Livery.Path?.StartsWith( choice.Prefix, StringComparison.OrdinalIgnoreCase ) == true) )
					{
						if ( material == slots[i].Material )
							material = material.CreateCopy( $"{material.ResourcePath}/graphics/{choice.Id}" );
						BindPendingPaintTexture( key.Color, material, "g_tColor" );
						BindPendingPaintTexture( key.Normal, material, "g_tNormal" );
						BindPendingPaintTexture( key.DetailNormal, material, "g_tPaintOverlayNormal" );
						BindPendingPaintTexture( key.Dirt, material, "g_tPaintDirt" );
						BindPendingPaintTexture( key.Specular, material, "g_tSpecular" );
						if ( UsesPaintRamps( key ) ) BindPearlRamp( material, pearlRamp );
						material.Set( "g_bPaintLivery", choice.Path is not null ? 1 : 0 );
						material.Set( "g_tLivery", Texture.Transparent );
						if ( choice.Path is not null ) ApplySurface( new( choice.Path, null ), material, "g_tLivery" );
					}
					materials[i] = material;
				}
				return materials;
			} );
		}
	}

	void AddAmbientPaints( ModelBuilder builder, List<(Material Material, MaterialKey Key)> slots, bool hasOriginal = false,
		(string Id, string Path, string Prefix)[] graphics = null )
	{
		if ( slots is null ) return;
		graphics ??= [];
		bool hasPaint = slots.Any( slot => PaintSlot( slot.Key ) != 0 );
		if ( !hasPaint && graphics.Length == 0 ) return;
		var appearance = Host.ReadVehicleAppearance();
		string model = entry.Kind == Kind.VehicleBody
			? entry.Name.Split( '/' )[1]
			: System.IO.Path.GetFileName( entry.Name );
		var combinations = appearance.Combinations( ArchiveIndex.HashName( model ) );
		if ( combinations.Length == 0 || !hasPaint )
		{
			if ( !hasOriginal && graphics.Length > 0 )
				AddPaintAndGraphicsGroup( builder, "Original", slots, () => slots.Select( slot => slot.Material ).ToArray(), graphics );
			return;
		}
		string factoryRamp = PearlRampPath( appearance, combinations[0] );

		if ( entry.Kind != Kind.VehicleBody ) ApplyFactoryPaint( slots, appearance, combinations, model );
		if ( !hasOriginal )
		{
			AddPaintAndGraphicsGroup( builder, "Original", slots, () => slots.Select( slot => slot.Material ).ToArray(), graphics, factoryRamp );
		}

		foreach ( var (group, id, row) in VehicleAppearance.PaintGroups( combinations ) )
		{
			string pearlRamp = PearlRampPath( appearance, row );
			AddPaintAndGraphicsGroup( builder, group, slots, () =>
			{
				var materials = new Material[slots.Count];
				for ( int i = 0; i < slots.Count; i++ )
				{
					var (material, key) = slots[i];
					if ( appearance.PaintColor( row, PaintSlot( key ) ) is { } rgb )
					{
						material = material.CreateCopy( $"gtav/ambient-paint/{entry.Name}/{id}_{i}.vmat" );
						BindPendingPaintTexture( key.Color, material, "g_tColor" );
						BindPendingPaintTexture( key.Normal, material, "g_tNormal" );
						BindPendingPaintTexture( key.DetailNormal, material, ModelRenderPacket.IsVehicleDetail( key.Effect ) ? "g_tTrimDetailNormal" : "g_tPaintOverlayNormal" );
						if ( (key.Flags & ModelRenderPacket.VehiclePaintFlag) != 0 )
							BindPendingPaintTexture( key.Dirt, material, "g_tPaintDirt" );
						else if ( (key.Flags & ModelRenderPacket.VehicleAuxiliaryUvFlag) != 0 )
							BindPendingPaintTexture( key.Dirt, material, ModelRenderPacket.IsVehicleGlass( key.Effect ) ? "g_tGlassDirt" : "g_tTrimDirt" );
						BindPendingPaintTexture( key.Specular, material, "g_tSpecular" );
						BindPendingPaintTexture( key.Livery, material, "g_tLivery" );
						material.Set( "g_vColorTint", PaintTint( rgb ) );
						ApplyMetallicFinish( material, key, appearance.MetallicFinish( row, PaintSlot( key ) ) );
						ApplyPearlSelection( material, key, appearance, row, pearlRamp );
					}
					materials[i] = material;
				}
				return materials;
			}, graphics, pearlRamp, appearance.PaintColor( row, 1 ) is { } swatchRgb ? Color.FromRgb( swatchRgb ) : null );
		}
	}

	void AddWheelPaints( ModelBuilder builder, List<(Material Material, MaterialKey Key)> slots )
	{
		var wheelPaintTag = (StringToken)"GtaWheelPaint";
		var paintable = slots.Select( slot => slot.Material.Attributes.GetInt( wheelPaintTag ) == 1 ).ToArray();
		if ( !paintable.Any( tagged => tagged ) ) return;
		var appearance = Host.ReadVehicleAppearance();
		var combinations = appearance.Combinations( ArchiveIndex.HashName( entry.Name.Split( '/' )[1] ) );
		if ( combinations.Length == 0 ) return;
		var stock = appearance.WheelColor( combinations[0] );
		var originals = slots.Select( slot => slot.Material ).ToArray();
		for ( int i = 0; i < originals.Length; i++ )
		{
			if ( paintable[i] && stock is { } rgb ) originals[i].Set( "g_vColorTint", PaintTint( rgb ) );
		}

		var variations = VehicleAppearance.PaintGroups( combinations )
			.Select( group => (group.Name, group.Id, Wheel: appearance.WheelColor( group.Colors )) )
			.Where( row => row.Wheel != stock ).ToArray();
		if ( variations.Length == 0 ) return;
		builder.AddMaterialGroup( "Original" ).AddMaterials( originals );
		foreach ( var variation in variations )
		{
			builder.AddDeferredMaterialGroup( variation.Name, () =>
			{
				var materials = (Material[])originals.Clone();
				for ( int i = 0; i < materials.Length; i++ )
				{
					if ( !paintable[i] ) continue;
					var (original, key) = slots[i];
					var material = original.CreateCopy( $"{original.ResourcePath}/paint/{variation.Id}" );
					material.Attributes.Set( "GtaWheelPaint", 1 );
					material.Set( "g_vColorTint", variation.Wheel is { } rgb ? PaintTint( rgb ) : Vector4.One );
					BindPendingPaintTexture( key.Color, material, "g_tColor" );
					BindPendingPaintTexture( key.Normal, material, "g_tNormal" );
					BindPendingPaintTexture( key.Specular, material, "g_tSpecular" );
					if ( (key.Flags & ModelRenderPacket.VehicleAuxiliaryUvFlag) != 0 ) BindPendingPaintTexture( key.Dirt, material, "g_tTrimDirt" );
					materials[i] = material;
				}
				return materials;
			} );
		}
	}

	void ApplyFactoryPaint( List<(Material Material, MaterialKey Key)> slots, VehicleAppearance appearance, byte[][] combinations, string model )
	{
		if ( combinations.Length == 0 ) return;
		string pearlRamp = PearlRampPath( appearance, combinations[0] );
		bool factoryPrimary = combinations.All( row => row[0] == combinations[0][0] ) || Host.UsesFactoryPaint( model );
		foreach ( var (material, key) in slots )
		{
			int slot = PaintSlot( key );
			ApplyPearlSelection( material, key, appearance, combinations[0], pearlRamp );
			ApplyMetallicFinish( material, key, appearance.MetallicFinish( combinations[0], slot ) );
			if ( (slot > 1 || factoryPrimary) && appearance.PaintColor( combinations[0], slot ) is { } rgb )
				material.Set( "g_vColorTint", PaintTint( rgb ) );
		}
	}

	static void ApplyMetallicFinish( Material material, MaterialKey key, VehiclePaint.Metallic? finish )
	{
		if ( (key.Flags & ModelRenderPacket.VehiclePaintFlag) == 0 ) return;
		var response = key.SpecResponse;
		response.w = finish?.Intensity ?? response.w;
		material.Set( "g_vSpecResponse", response );
		material.Set( "g_flSpecFalloff", finish?.Falloff ?? key.SpecFalloff );
		material.Set( "g_flGtaSpecularFresnel", finish?.Fresnel ?? key.GtaFresnel );
	}

	void ApplyPearlSelection( Material material, MaterialKey key, VehicleAppearance appearance, byte[] colors, string ramp )
	{
		if ( !UsesPaintRamps( key ) ) return;
		if ( appearance.PaintColor( colors, 3 ) is { } pearl )
			material.Set( "g_vPaintPearlescentColor", PaintTint( pearl ) );
		BindPearlRamp( material, ramp );
		BindPaintRamp( material, PaintRampPath( appearance.DiffuseRamp( colors, PaintSlot( key ) ) ), "g_bPaintDiffuseRamp", "g_tPaintDiffuseRamp" );
	}

	string PearlRampPath( VehicleAppearance appearance, byte[] colors ) => PaintRampPath( appearance.SpecularRamp( colors ) );

	string PaintRampPath( string name ) =>
		string.IsNullOrWhiteSpace( name ) ? null : Host.FindTextureAsset( "vehicle_paint_ramps", name.ToLowerInvariant() )?.Path;

	void BindPearlRamp( Material material, string path ) => BindPaintRamp( material, path, "g_bPaintPearlRamp", "g_tPaintPearlRamp" );

	void BindPaintRamp( Material material, string path, string toggle, string texture )
	{
		material.Set( toggle, path is null ? 0 : 1 );
		if ( path is not null )
		{
			material.Set( texture, Texture.Transparent );
			ApplySurface( new( path, null ), material, texture );
		}
	}

	static int PaintSlot( MaterialKey key ) => (key.Flags & ModelRenderPacket.PaintSlotMask) >> ModelRenderPacket.PaintSlotShift;

	static bool UsesPaintRamps( MaterialKey key ) =>
		(key.Flags & ModelRenderPacket.VehiclePaintFlag) != 0 && PaintSlot( key ) is >= 1 and <= 4;

	static bool IsPrimaryPaint( MaterialKey key ) =>
		(key.Flags & (0x100 | ModelRenderPacket.VehiclePaintFlag)) == (0x100 | ModelRenderPacket.VehiclePaintFlag);

	static Vector4 PaintTint( uint rgb ) =>
		new( ToLinear( (byte)(rgb >> 16) ), ToLinear( (byte)(rgb >> 8) ), ToLinear( (byte)rgb ), 1 );

	static float ToLinear( byte channel )
	{
		float value = channel / 255f;
		return value <= 0.04045f ? value / 12.92f : MathF.Pow( (value + 0.055f) / 1.055f, 2.4f );
	}
}
