// Grand Theft Auto III's pools, ponds and fountains: the picture of water the game lays still in them, here drifting and
// swaying, lit like what's round it, with a little of the bottom showing through.
import sbox.surface.v1;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard )]
public struct Gta3Pool : ISurface
{
	[Group( "Rendering" ), Feature, TwoSided] bool RenderBackfaces;

	Texture2D Color;

	/// How far it drifts in a second, in pictures, and how much it sways.
	[Group( "Water" ), Range( 0, 1 )] float Drift = 0.02;
	[Group( "Water" ), Range( 0, 1 )] float Sway = 0.035;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 place = i.Uv.xy;
		float angle = i.Time * 1.5339;   // once round in 4096 ms, like the game's sea
		float2 uv = place + frac( i.Time * Drift * float2( 1.0, 0.6 ) );
		uv += Sway * float2( sin( angle + place.y * 6.2832 ), cos( angle * 0.8 + place.x * 6.2832 ) );
		o.Albedo = i.Sample( Color, uv ).rgb;
		o.Metalness = 0;
		o.Roughness = 0.18;
		o.Opacity = 1;
		// From under it: the daylight coming through.
		if ( !i.FrontFace )
		{
			o.Normal = float3( 0, 0, 1 );
			o.Roughness = 1;
			o.Emission = o.Albedo * saturate( dot( i.SunColor, float3( 0.3, 0.6, 0.1 ) ) ) * 0.8;
		}
	}
}
