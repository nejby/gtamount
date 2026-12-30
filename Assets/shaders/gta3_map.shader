// Grand Theft Auto III's map: a texture, lit by the scene plus the light baked into the model's vertex colours, which the
// game adds to its ambient light (lamp light on walls, bright corners, lit tunnels). Shows most when the sun is down.
import sbox.surface.v1;

public struct Gta3Baked
{
	public float4 Color : COLOR0;
}

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.Color ), ShaderFlag( "NeedsLightProbe" )]
public struct Gta3Map : ISurface
{
	typealias Varyings = Gta3Baked;

	[Group( "Translucent" ), Feature, AlphaTest] bool AlphaTest;
	[Group( "Translucent" ), Feature, Blend( BlendMode.Alpha )] bool Translucent;
	[Group( "Translucent" ), Feature, Blend( BlendMode.Additive )] bool AdditiveBlend;
	[Group( "Light" ), Feature] bool SelfIllum;
	[Group( "Rendering" ), Feature, TwoSided] bool RenderBackfaces;

	[Opacity] Texture2D Color;
	[Group( "Color", 10, 20 ), Color] float3 ColorTint = float3( 1, 1, 1 );
	[Group( "Translucent" ), Range( 0.01, 0.99 )] float AlphaTestReference = 0.5;
	[Group( "Translucent" ), Range( 0, 1 )] float OpacityScale = 1;
	[Group( "Light" ), Range( 0, 1 )] float Shine = 0;

	/// How much of the baked light shows by day and by night.
	[Group( "Light" ), Range( 0, 4 )] float BakedDay = 0.35;
	[Group( "Light" ), Range( 0, 4 )] float BakedNight = 0.6;

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float4 color = i.Sample( Color, i.Uv );
		o.Albedo = color.rgb * SrgbGammaToLinear( ColorTint ) * i.VertexTint.rgb;
		o.Opacity = i.VertexTint.a;
		if ( AlphaTest || Translucent ) o.Opacity *= color.a;
		if ( Translucent ) o.Opacity *= OpacityScale;
		o.AlphaTestReference = AlphaTestReference;
		o.Additive = AdditiveBlend;
		o.Metalness = 0;
		o.Roughness = lerp( 0.92, 0.08, Shine );

		if ( SelfIllum )
		{
			o.Emission = o.Albedo;
			return;
		}
		float day = saturate( dot( i.SunColor, float3( 0.3, 0.6, 0.1 ) ) * 2.0 );
		o.Emission = o.Albedo * i.Varyings.Color.rgb * lerp( BakedNight, BakedDay, day );
	}
}
