// Grand Theft Auto III's shop windows: clear, a little darker than what's behind them, with a faint sheen that slides across
// as the view turns. The game draws none of them past 40 metres.
import sbox.surface.v1;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard )]
public struct Gta3Glass : ISurface
{
	[Group( "Translucent" ), Feature, Blend( BlendMode.Alpha )] bool Translucent;
	[Group( "Rendering" ), Feature, TwoSided] bool RenderBackfaces;

	Texture2D Color;

	/// Where on the picture the view has turned to.
	[Group( "Glass" )] float2 Turn = float2( 0, 0 );

	/// How much of the view it takes away, and how bright the sheen is.
	[Group( "Glass" ), Range( 0, 1 )] float Dark = 0.6;
	[Group( "Glass" ), Range( 0, 1 )] float Sheen = 0.12;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float3 picture = i.Sample( Color, i.Uv.xy * 0.2 + Turn ).rgb;
		float distance = length( i.Camera - i.Position );
		o.Albedo = 0;
		o.Unlit = true;
		o.Specular = false;
		o.Emission = picture * Sheen;
		o.Opacity = Dark * ( 1.0 - saturate( ( distance - 1181.0 ) / 394.0 ) );
	}
}
