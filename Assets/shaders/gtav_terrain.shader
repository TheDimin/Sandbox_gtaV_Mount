HEADER
{
	Description = "GTA terrain with four blended layers";
}

FEATURES
{
	#include "sbox/common_features.slangh"
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
}

COMMON
{
	#include "sbox/shared.slangh"
}

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
	float4 vTerrainWeights : COLOR0 < Semantic( Color ); >;
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

VS
{
	#include "sbox/vertex.slangh"

	PixelInput MainVs( VertexInput i )
	{
		PixelInput o = ProcessVertex( i );
		o.vVertexColor = i.vTerrainWeights;
		o.vTextureCoords.zw = i.vTexCoord2;
		return FinalizeVertex( o );
	}
}

PS
{
	#include "sbox/pixel.slangh"

	CreateInputTexture2D( TextureColor0, Srgb, 8, "", "", "Terrain", Default3( 1.0, 1.0, 1.0 ) );
	Texture2D g_tColor0 < Channel( RGB, Box( TextureColor0 ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	CreateInputTexture2D( TextureColor1, Srgb, 8, "", "", "Terrain", Default3( 1.0, 1.0, 1.0 ) );
	Texture2D g_tColor1 < Channel( RGB, Box( TextureColor1 ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	CreateInputTexture2D( TextureColor2, Srgb, 8, "", "", "Terrain", Default3( 1.0, 1.0, 1.0 ) );
	Texture2D g_tColor2 < Channel( RGB, Box( TextureColor2 ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	CreateInputTexture2D( TextureColor3, Srgb, 8, "", "", "Terrain", Default3( 1.0, 1.0, 1.0 ) );
	Texture2D g_tColor3 < Channel( RGB, Box( TextureColor3 ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	CreateInputTexture2D( TextureNormal0, Linear, 8, "NormalizeNormals", "", "Terrain", Default3( 0.5, 0.5, 1.0 ) );
	Texture2D g_tNormal0 < Channel( RG, Box( TextureNormal0 ), Linear ); OutputFormat( BC5 ); SrgbRead( false ); >;
	CreateInputTexture2D( TextureNormal1, Linear, 8, "NormalizeNormals", "", "Terrain", Default3( 0.5, 0.5, 1.0 ) );
	Texture2D g_tNormal1 < Channel( RG, Box( TextureNormal1 ), Linear ); OutputFormat( BC5 ); SrgbRead( false ); >;
	CreateInputTexture2D( TextureNormal2, Linear, 8, "NormalizeNormals", "", "Terrain", Default3( 0.5, 0.5, 1.0 ) );
	Texture2D g_tNormal2 < Channel( RG, Box( TextureNormal2 ), Linear ); OutputFormat( BC5 ); SrgbRead( false ); >;
	CreateInputTexture2D( TextureNormal3, Linear, 8, "NormalizeNormals", "", "Terrain", Default3( 0.5, 0.5, 1.0 ) );
	Texture2D g_tNormal3 < Channel( RG, Box( TextureNormal3 ), Linear ); OutputFormat( BC5 ); SrgbRead( false ); >;
	CreateInputTexture2D( TextureLookup, Linear, 8, "", "", "Terrain", Default3( 0.0, 0.0, 0.0 ) );
	Texture2D g_tLookup < Channel( RGB, Box( TextureLookup ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

	float4 g_vTerrainLayers < Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float g_flUseTerrainColorMap < Default( 0.0 ); >;

	float g_flTerrainFalloff < Default( 32.0 ); >;

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		float2 uv = i.vTextureCoords.xy;
		float2 blend = saturate( i.vVertexColor.bg );
		if ( g_vTerrainLayers.w > 0.5 )
		{
			float2 lookup = g_tLookup.Sample( g_sAniso, i.vTextureCoords.zw ).bg;
			blend = lerp( lookup, blend, i.vVertexColor.a * (1.0 - g_flUseTerrainColorMap) );
		}

		float4 weight = float4( (1.0 - blend.x) * (1.0 - blend.y), blend.x * (1.0 - blend.y),
			(1.0 - blend.x) * blend.y, blend.x * blend.y );
		weight.yzw *= g_vTerrainLayers.xyz;
		weight.x = 1.0 - (weight.y + weight.z + weight.w);

		float3 albedo = g_tColor0.Sample( g_sAniso, uv ).rgb * weight.x;
		float2 normal = (g_tNormal0.Sample( g_sAniso, uv ).rg * 2.0 - 1.0) * weight.x;
		if ( g_vTerrainLayers.x > 0.5 )
		{
			albedo += g_tColor1.Sample( g_sAniso, uv ).rgb * weight.y;
			normal += (g_tNormal1.Sample( g_sAniso, uv ).rg * 2.0 - 1.0) * weight.y;
		}
		if ( g_vTerrainLayers.y > 0.5 )
		{
			albedo += g_tColor2.Sample( g_sAniso, uv ).rgb * weight.z;
			normal += (g_tNormal2.Sample( g_sAniso, uv ).rg * 2.0 - 1.0) * weight.z;
		}
		if ( g_vTerrainLayers.z > 0.5 )
		{
			albedo += g_tColor3.Sample( g_sAniso, uv ).rgb * weight.w;
			normal += (g_tNormal3.Sample( g_sAniso, uv ).rg * 2.0 - 1.0) * weight.w;
		}

		Material m = Material::Init( i );
		m.Albedo = albedo;
		float3 geometricNormal = normalize( i.vNormalWs.xyz );
		m.Normal = normalize( normal.x * i.vTangentUWs + normal.y * i.vTangentVWs +
			sqrt( saturate( 1.0 - dot( normal, normal ) ) ) * geometricNormal );
		m.Roughness = pow( 2.0 / (g_flTerrainFalloff + 2.0), 0.25 );
		return ShadingModelStandard::Shade( m );
	}
}
