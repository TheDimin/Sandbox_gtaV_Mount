import sbox.surface.v1;
#include "gtav_panel_damage.hlsl"
#include "gtav_vehicle_dirt.hlsl"

[Attribute( "VehicleFrontDent" )] float4 g_vFrontDent;
[Attribute( "VehicleRearDent" )] float4 g_vRearDent;
[Attribute( "VehicleLeftDent" )] float4 g_vLeftDent;
[Attribute( "VehicleRightDent" )] float4 g_vRightDent;
[Attribute( "VehicleRoofDent" )] float4 g_vRoofDent;
[Attribute( "GtaMountedVehicleDirt" )] float4 g_vMountedVehicleDirt;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.SecondaryUv ), Translucent,
	Blend( BlendMode.Premultiplied ), ShaderFlag( "translucent" ), ShaderFlag( "NeedsLightProbe" ),
	ShaderFlag( "bWantsFBCopyTexture" )]
public struct VehicleGlass : ISurface
{
	[Engine( EngineResource.FrameBufferCopy )] Texture2D Background;
	[Sampler( Filter.Trilinear, Address.Clamp )] SamplerState BackgroundSampler;
	[Opacity, Srgb] Texture2D Color;
	Texture2D Specular;
	Texture2D GlassDirt;
	[Color] float3 ColorTint = float3( 1, 1, 1 );
	float4 GtaGlassTint = float4( 1, 1, 1, 0 );
	float OpacityScale = 0.55;
	float TintOpacity = 0.0;
	float InnerGlass = 0.0;
	float ReflectionWeight = 1.0;
	bool GlassSpecularMap = false;
	[Group( "Dirt" )] bool GlassDirtMap = false;
	[Group( "Dirt" ), Range( 0, 1 )] float GlassDirtLevel = 0;
	[Group( "Dirt" ), Range( 0, 1 )] float GlassDirtWetness = 0;
	[Group( "Dirt" ), Range( 0, 1 )] float GlassDirtTintScale = 1;
	float4 GlassDirtColor = float4( 0.231372, 0.223529, 0.203921, 0.0 );

	public float3 Displace( VertexSurfaceInput v )
	{
		return DeformVehiclePanel( v.Position, g_vFrontDent, g_vRearDent, g_vLeftDent, g_vRightDent, g_vRoofDent );
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput m )
	{
		float4 color = i.Sample( Color, i.Uv );
		float3 view = i.Orthographic ? -i.CameraDirection : normalize( -i.PositionFromOrigin );
		float grazing = pow( 1.0 - saturate( abs( dot( i.Normal, view ) ) ), 5.0 );
		float reflectance = lerp( 0.04, 0.0, InnerGlass );
		float reflectionWeight = saturate( ReflectionWeight ) * lerp( 1.0, 0.05, InnerGlass );
		if ( GlassSpecularMap ) reflectionWeight *= i.Sample( Specular, i.Uv ).r;
		float reflection = lerp( reflectance, 1.0, grazing ) * reflectionWeight;
		float coverage = saturate( color.a * (OpacityScale + GtaGlassTint.a) );
		float3 tint = lerp( 1.0, saturate( ColorTint ), saturate( OpacityScale ) );
		tint *= lerp( 1.0, saturate( GtaGlassTint.rgb ), color.a );
		float3 transmission = (1.0 - reflection) * (1.0 - saturate( TintOpacity ))
			* lerp( 1.0, saturate( color.rgb ), coverage ) * tint;

		float dirtCoverage = 0.0;
		float dirtSpecular = 1.0;
		float3 dirtSettings = VehicleDirtSettings( float3( GlassDirtLevel, GlassDirtWetness, GlassDirtTintScale ), g_vMountedVehicleDirt );
		[branch]
		if ( GlassDirtMap && dirtSettings.x > 0.0 )
		{
			float level = min( saturate( dirtSettings.x ), lerp( 1.0, 0.2, InnerGlass ) );
			float3 mask = i.Sample( GlassDirt, i.Uv2 ).rgb;
			dirtCoverage = lerp( mask.r, mask.b, saturate( dirtSettings.y ) ) * level;
			dirtSpecular = 1.0 - mask.g * level;
			transmission *= 1.0 - dirtCoverage;
		}

		float common = min( transmission.r, min( transmission.g, transmission.b ) );
		float3 behind = Background.SampleLevel( BackgroundSampler, i.ScreenUv * i.FrameBufferUvScale, 0 ).rgb;
		m.Emission = behind * max( transmission - common, 0.0 );
		m.Opacity = 1.0 - common;
		m.Albedo = GlassDirtColor.rgb * (dirtSettings.z * dirtCoverage);

		float exponent = lerp( 510.0, 512.0, InnerGlass );

		float halfWidthCosSq = exp2( -2.0 / exponent );
		m.Roughness = pow( (1.0 - halfWidthCosSq) / (sqrt( 2.0 ) - halfWidthCosSq), 0.25 );
		m.Roughness = lerp( 1.0, m.Roughness, saturate( reflectionWeight * dirtSpecular ) );

		m.ScreenReflections = false;
	}
}
