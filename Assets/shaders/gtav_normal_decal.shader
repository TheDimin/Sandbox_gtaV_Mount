import sbox.surface.v1;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Translucent,
	NoDepthWrite, DepthBias( 1, 0 ), Blend( BlendMode.Multiply ), ShaderFlag( "overlay" ),
	ShaderFlag( "NeedsLightProbe" ), ShaderFlag( "DoNotCastShadows" )]
public struct GtaNormalDecal : ISurface
{
	Texture2D Normal;
	float HasNormal = 0;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float4 texel = i.Sample( Normal, i.Uv );
		float2 xy = texel.xy * 2 - 1;
		o.Normal = TransformNormal( float3( xy, sqrt( saturate( 1 - dot( xy, xy ) ) ) ), i.Normal, i.TangentU, i.TangentV );
		o.Albedo = 1;
		o.Opacity = saturate( HasNormal * texel.a * i.VertexTint.a );
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		SurfaceOutput flat = o;
		flat.Normal = i.Normal;
		SurfaceLight baseLight = lighting.LightMaterialWithSpecular( flat, 0 );
		SurfaceLight decalLight = lighting.LightMaterialWithSpecular( o, 0 );
		float3 baseDiffuse = baseLight.Diffuse + baseLight.IndirectDiffuse;
		float3 decalDiffuse = decalLight.Diffuse + decalLight.IndirectDiffuse;
		float3 modulation = (decalDiffuse + 0.001) / (baseDiffuse + 0.001);
		return float4( lerp( 1, modulation, o.Opacity ), 1 );
	}
}
