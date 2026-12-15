float PanelChipNoise( float3 p )
{
	float3 cell = floor( p );
	float3 f = smoothstep( 0.0, 1.0, frac( p ) );
	float seed = dot( cell, float3( 1.0, 57.0, 113.0 ) );
	float4 corners = float4( seed, seed + 57.0, seed + 113.0, seed + 170.0 );
	float4 samples = lerp( frac( sin( corners ) * 43758.5453 ),
		frac( sin( corners + 1.0 ) * 43758.5453 ), f.x );
	return lerp( lerp( samples.x, samples.y, f.y ), lerp( samples.z, samples.w, f.y ), f.z );
}

float PanelScuff( float3 position, float4 dent, float3 stretch )
{
	if ( dent.w <= 0 ) return 0;

	float radius = 10.0 + min( dent.w * 0.45, 5.0 );
	float3 delta = position - dent.xyz;
	float distance = length( delta / stretch ) / radius;
	if ( distance >= 1.0 ) return 0;

	float grain = PanelChipNoise( position * 0.36 );
	float clusters = PanelChipNoise( position * 0.13 );
	float paintLoss = 0.68 * grain + 0.32 * clusters - distance * 0.55;
	float chips = smoothstep( 0.36, 0.59, paintLoss );
	float core = 0.5 * (1.0 - smoothstep( 0.06, 0.32, distance ));
	return max( core, chips ) * (1.0 - smoothstep( 0.66, 1.0, distance ));
}

float VehiclePanelScuff( float3 position, float4 front, float4 rear, float4 left, float4 right, float4 roof )
{
	float ends = max( PanelScuff( position, front, float3( 1.3, 1.0, 0.8 ) ),
		PanelScuff( position, rear, float3( 1.3, 1.0, 0.8 ) ) );
	float sides = max( PanelScuff( position, left, float3( 1.0, 1.3, 0.8 ) ),
		PanelScuff( position, right, float3( 1.0, 1.3, 0.8 ) ) );
	return max( max( ends, sides ), PanelScuff( position, roof, float3( 1.0, 1.3, 0.8 ) ) );
}

float VehicleContactScuff( float3 position, float4 hit, float3 axis )
{
	if ( hit.w <= 0.0 ) return 0.0;
	float3 offset = position - hit.xyz;
	if ( dot( offset, offset ) > hit.w * hit.w ) return 0.0;
	float3 along = axis * dot( offset, axis );
	float width = dot( axis, axis ) > 0.5 ? 2.8 : 1.0;
	float distance = (length( along ) + width * length( offset - along )) / hit.w;
	if ( distance >= 1.0 ) return 0.0;

	float grain = PanelChipNoise( position * 0.72 );
	float chips = smoothstep( 0.30, 0.64, grain - distance * 0.34 );
	return max( chips, 0.5 * (1.0 - smoothstep( 0.0, 0.38, distance )) )
		* (1.0 - smoothstep( 0.55, 1.0, distance ));
}
