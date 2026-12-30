// Grand Theft Auto III's lamps at night, many to a mesh: the pools of light they cast on the ground, and (Billboard) their
// glow from further off than the game's own coronas are drawn. Both add light to what's behind them; the vertex colour is
// the lamp's, and its alpha how bright a pool is, or how far the game draws a corona.
import sbox.surface.v1;

public struct Gta3Glow
{
	public float4 Color : COLOR0;
	public float2 Corner : TEXCOORD6;   // where on its picture
}

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.Color )]
public struct Gta3GlowSurface : ISurface
{
	typealias Varyings = Gta3Glow;

	[Group( "Translucent" ), Feature, Blend( BlendMode.Additive )] bool AdditiveBlend;
	[Group( "Rendering" ), Feature, TwoSided] bool RenderBackfaces;

	/// A glow facing the camera: every vertex is at the lamp, its uv the corner it is, in inches.
	[Group( "Glow" ), Feature] bool Billboard;

	Texture2D Color;

	[Group( "Glow" ), Range( 0, 10 )] float Strength = 1;

	/// Pools: how much is left of them close by, where the lamps have real lights, and where those end, inches.
	[Group( "Glow" ), Range( 0, 1 )] float NearShare = 0.4;
	[Group( "Glow" ), Range( 0, 10000 )] float NearEnd = 3500;

	/// Glows: gone by this far, inches, and never smaller than this share of the distance.
	[Group( "Glow" ), Range( 0, 200000 )] float Reach = 120000;
	[Group( "Glow" ), Range( 0, 0.02 )] float Smallest = 0.005;

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
		values.Corner = v.Uv;
		float3 away = v.Camera - v.Position;
		float distance = max( length( away ), 1.0 );
		float3 view = away / distance;

		if ( Billboard )
		{
			// The vertex alpha is how far the game's own corona goes, in fours of metres: this takes over as that fades.
			float own = values.Color.a * 255.0 * 4.0 * 39.37;
			float shown = saturate( ( distance / own - 0.7 ) / 0.3 ) * ( 1.0 - smoothstep( Reach * 0.4, Reach, distance ) );
			float3 right = normalize( cross( float3( 0, 0, 1 ), view ) + float3( 0.0001, 0, 0 ) );
			float3 up = cross( view, right );
			float2 corner = sign( v.Uv );
			float size = max( abs( v.Uv.x ), distance * Smallest );
			// Kept from growing, it'd be too bright: a lamp a mile off is a spark.
			shown *= lerp( 0.55, 1.0, saturate( abs( v.Uv.x ) / size ) );
			if ( shown <= 0.0 ) size = 0;
			v.Position += ( right * corner.x + up * corner.y ) * size + view * min( 30.0 + distance * 0.002, distance * 0.5 );
			values.Corner = corner * 0.5 + 0.5;
			values.Color.rgb *= shown;
			return;
		}

		// Towards the camera, which doesn't move it on screen, so the ground it lies on doesn't show through: more of it
		// far off, where the ground is a rougher stand-in.
		v.Position += view * min( 1.0 + distance * lerp( 0.001, 0.004, saturate( ( distance - 8000.0 ) / 8000.0 ) ), distance * 0.5 );
		values.Color.rgb *= values.Color.a * lerp( NearShare, 1.0, saturate( ( distance / NearEnd - 0.6 ) / 0.4 ) );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		o.Albedo = 0;
		o.Unlit = true;
		o.Specular = false;
		o.Additive = AdditiveBlend;
		o.Fog = !Billboard;
		o.Emission = i.Sample( Color, i.Varyings.Corner ).rgb * i.Varyings.Color.rgb * Strength;
		o.Opacity = 1;
	}
}
