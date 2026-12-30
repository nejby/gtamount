// Grand Theft Auto III's water: one small picture of ripples laid over all of it, drifting, flat and opaque, in the light
// of the hour. The game doesn't shade it, so neither does this: the colour it's to be comes from the hour's (MapWater).
import sbox.surface.v1;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard )]
public struct Gta3Water : ISurface
{
	[Group( "Rendering" ), Feature, TwoSided] bool RenderBackfaces;

	Texture2D Color;

	/// What the picture's multiplied by: the hour's light, linear.
	[Group( "Water" )] float3 Light = float3( 1, 1, 1 );

	/// How far one picture reaches, inches: 32 metres in the game.
	[Group( "Water" ), Range( 1, 10000 )] float Tile = 1259.84;

	/// How far it drifts in a second, in pictures, and how much it sways.
	[Group( "Water" ), Range( 0, 1 )] float Drift = 0.012;
	[Group( "Water" ), Range( 0, 1 )] float Sway = 0.02;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 place = i.Position.xy / Tile;
		float angle = i.Time * 1.5339;   // once round in 4096 ms, as the game counts it
		float2 uv = float2( place.x, -place.y ) + frac( i.Time * Drift * float2( 1.0, 0.7 ) );
		uv += Sway * float2( sin( angle + place.y * 6.2832 ), cos( angle + place.x * 6.2832 ) );
		o.Albedo = 0;
		o.Unlit = true;
		o.Specular = false;
		o.Roughness = 1;
		o.Metalness = 0;
		o.Emission = i.Sample( Color, uv ).rgb * Light;
		o.Opacity = 1;
	}
}
