using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The city's lamps at night beyond what <see cref="MapLights"/> does up close: the pools of light under them (in the
/// game a glow laid over the ground, particle.txd's shad_exp), and their glow from right across the map, which the game
/// only draws for a hundred metres. Both are a few big meshes, so thousands of lamps cost next to nothing. The pools are
/// laid on the ground by tracing down around each lamp, a few milliseconds a frame after the city's loaded.
sealed class NightGlow
{
	const float Metre = DffModelLoader.Scale;
	const string Shader = "shaders/gta3_glow.shader";

	/// Points along each side of a pool, and how far below its lamp the ground may be, metres (the game's own).
	const int Side = 6;
	const float Deepest = 15f;

	/// How big a piece of the city's pools goes in a mesh, metres.
	const float District = 400f;

	/// How long to trace for in a frame, milliseconds.
	const double Budget = 2.0;

	/// Frames to leave the city's collision to get ready.
	const int WaitFrames = 20;

	sealed class Pools
	{
		public readonly List<Vertex> Vertices = new();
		public readonly List<int> Indices = new();
		public Mesh Mesh;
		public ModelRenderer Renderer;
	}

	readonly GameObject root;
	readonly PlacedLight[] lights;
	readonly Queue<int> waiting;
	readonly Dictionary<(int, int), Pools> districts = new();
	/// Where each lamp's pool is in its district's mesh.
	readonly Dictionary<int, (Pools District, int First, int Count)> pools = new();
	readonly Material poolMaterial, glowMaterial;
	readonly ModelRenderer glows;
	readonly float[] heights = new float[Side * Side];
	int frames;
	bool built, shown = true;

	/// How many lamps have a pool.
	public int Count => pools.Count;

	public static NightGlow Create( GameObject parent, PlacedLight[] lights, int[] lamps, GTA3Mount host )
	{
		if ( !Materials.HasShader( Shader ) ) return null;
		var (pool, glow) = (host.EffectTexture( "shad_exp" ), host.EffectTexture( "coronastar" ));
		return pool is null || glow is null ? null : new NightGlow( parent, lights, lamps, pool, glow );
	}

	NightGlow( GameObject parent, PlacedLight[] lights, int[] lamps, Texture pool, Texture glow )
	{
		this.lights = lights;
		root = new GameObject( parent, true, "Night glow" );
		root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		root.WorldTransform = global::Transform.Zero;

		Material Make( string name, Texture texture, bool billboard )
		{
			var material = Material.Create( name, Shader, true );
			material.Set( "Color", texture );
			material.SetFeature( "F_ADDITIVE_BLEND", 1 );
			material.SetFeature( "F_RENDER_BACKFACES", 1 );
			if ( billboard ) material.SetFeature( "F_BILLBOARD", 1 );
			return material;
		}
		poolMaterial = Make( "gta3_light_pools", pool, false );
		glowMaterial = Make( "gta3_far_lamps", glow, true );

		waiting = new Queue<int>( lamps.Where( i => lights[i].Pool > 0f && IsSteady( lights[i].Mode ) ) );
		glows = FarLamps();
	}

	/// On all night, and only then.
	static bool IsSteady( int mode ) => mode is 1 or 3 or 11;

	/// All the lamps' glows, in one mesh: the shader turns them to the camera.
	ModelRenderer FarLamps()
	{
		var vertices = new List<Vertex>();
		var indices = new List<int>();
		var bounds = new BBox();
		foreach ( var l in lights )
		{
			if ( !IsSteady( l.Mode ) || l.Size <= 0f || l.Distance <= 0f ) continue;
			float half = MathF.Max( l.Size, 0.5f ) * 1.25f * Metre;
			bounds = vertices.Count == 0 ? new BBox( l.Position, l.Position ) : bounds.AddPoint( l.Position );
			Quad( vertices, indices, (x, y) => new Vertex
			{
				Position = l.Position,
				Normal = Vector3.Up,
				Tangent = new Vector4( 1, 0, 0, 1 ),
				TexCoord0 = new Vector4( x * half, y * half, 0, 0 ),
				Color = new Color32( l.Colour.r, l.Colour.g, l.Colour.b, (byte)Math.Clamp( l.Distance / 4f, 1f, 255f ) ),
			} );
		}
		return vertices.Count == 0 ? null : Draw( "Far lamps", glowMaterial, vertices, indices, bounds.Grow( 20f * Metre ), out _ );
	}

	static void Quad( List<Vertex> vertices, List<int> indices, Func<float, float, Vertex> corner )
	{
		int first = vertices.Count;
		vertices.Add( corner( -1, -1 ) );
		vertices.Add( corner( 1, -1 ) );
		vertices.Add( corner( 1, 1 ) );
		vertices.Add( corner( -1, 1 ) );
		indices.AddRange( new[] { first, first + 1, first + 2, first, first + 2, first + 3 } );
	}

	ModelRenderer Draw( string name, Material material, List<Vertex> vertices, List<int> indices, BBox bounds, out Mesh mesh )
	{
		mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.Bounds = bounds;
		var renderer = new GameObject( root, true, name ).Components.Create<ModelRenderer>( false );
		renderer.Model = Model.Builder.AddMesh( mesh ).Create();
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		renderer.Enabled = shown;
		return renderer;
	}

	/// Every frame. <paramref name="fogEnd"/>: how far one can see, inches.
	public void Update( float dark, float fogEnd )
	{
		if ( !built ) Lay();
		bool show = dark > 0.01f;
		if ( show != shown )
		{
			shown = show;
			if ( glows.IsValid() ) glows.Enabled = show;
			foreach ( var d in districts.Values ) if ( d.Renderer.IsValid() ) d.Renderer.Enabled = show;
		}
		if ( !show ) return;
		poolMaterial.Set( "Strength", 1.6f * dark );
		glowMaterial.Set( "Strength", 2.5f * dark );
		glowMaterial.Set( "Reach", fogEnd * 1.4f );
	}

	/// Finds the ground under the lamps that are left, for as long as a frame allows; the last makes the meshes.
	void Lay()
	{
		if ( ++frames < WaitFrames ) return;
		var timer = System.Diagnostics.Stopwatch.StartNew();
		while ( waiting.Count > 0 )
		{
			Lay( waiting.Dequeue() );
			if ( timer.Elapsed.TotalMilliseconds > Budget ) return;
		}

		built = true;
		foreach ( var d in districts.Values )
			if ( d.Vertices.Count > 0 )
				d.Renderer = Draw( "Light pools", poolMaterial, d.Vertices, d.Indices, BBox.FromPoints( d.Vertices.Select( v => v.Position ) ).Grow( 10f * Metre ), out d.Mesh );
	}

	void Lay( int index )
	{
		var l = lights[index];
		// The game draws it this many metres either way of the lamp.
		float half = l.Pool * Metre, step = half * 2f / (Side - 1);
		for ( int i = 0; i < heights.Length; i++ )
			heights[i] = Ground( l.Position + new Vector3( i % Side * step - half, i / Side * step - half, 0 ) );

		var found = heights.Where( h => h > float.MinValue ).OrderBy( h => h ).ToArray();
		if ( found.Length < 4 ) return;
		float middle = found[found.Length / 2];

		var cell = ((int)MathF.Floor( l.Position.x / (District * Metre) ), (int)MathF.Floor( l.Position.y / (District * Metre) ));
		if ( !districts.TryGetValue( cell, out var district ) ) districts[cell] = district = new Pools();
		int first = district.Vertices.Count;
		for ( int i = 0; i < heights.Length; i++ )
			district.Vertices.Add( new Vertex
			{
				Position = new Vector3( l.Position.x + i % Side * step - half, l.Position.y + i / Side * step - half, (heights[i] > float.MinValue ? heights[i] : middle) + 1.5f ),
				Normal = Vector3.Up,
				Tangent = new Vector4( 1, 0, 0, 1 ),
				TexCoord0 = new Vector4( i % Side / (Side - 1f), i / Side / (Side - 1f), 0, 0 ),
				Color = Shade( l ),
			} );

		// Not up walls, nor over the edge of a bridge.
		float steepest = step * 0.7f;
		for ( int y = 0; y < Side - 1; y++ )
			for ( int x = 0; x < Side - 1; x++ )
			{
				int a = y * Side + x, b = a + 1, c = a + Side + 1, d = a + Side;
				float low = MathF.Min( MathF.Min( heights[a], heights[b] ), MathF.Min( heights[c], heights[d] ) );
				float high = MathF.Max( MathF.Max( heights[a], heights[b] ), MathF.Max( heights[c], heights[d] ) );
				if ( low == float.MinValue || high - low > steepest ) continue;
				district.Indices.AddRange( new[] { first + a, first + b, first + c, first + a, first + c, first + d } );
			}
		pools[index] = (district, first, heights.Length);
	}

	static Color32 Shade( in PlacedLight l ) => new( l.Colour.r, l.Colour.g, l.Colour.b, (byte)(Math.Clamp( l.PoolStrength, 0f, 1f ) * 255f) );

	/// The height of the ground below, or the lowest number if there's none within reach.
	float Ground( Vector3 from )
	{
		var to = from + Vector3.Down * (Deepest * Metre);
		// Past the posts, bins and signs: they may fall, and the light is on the street.
		for ( int i = 0; i < 4; i++ )
		{
			var hit = root.Scene.Trace.Ray( from, to ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag, StreetProp.Tag ).IgnoreDynamic().Run();
			if ( !hit.Hit || hit.StartedSolid ) return float.MinValue;
			if ( hit.Normal.z > 0.5f || hit.Normal.z < -0.5f ) return hit.EndPosition.z;
			from = hit.EndPosition + Vector3.Down * 4f;
			if ( from.z <= to.z ) break;
		}
		return float.MinValue;
	}

	/// Puts a lamp's pool out, or back.
	public void SetBroken( int index, bool broken )
	{
		if ( !pools.TryGetValue( index, out var pool ) ) return;
		var changed = new Vertex[pool.Count];
		for ( int i = 0; i < pool.Count; i++ )
		{
			var v = pool.District.Vertices[pool.First + i];
			v.Color = broken ? new Color32( 0, 0, 0, 255 ) : Shade( lights[index] );
			pool.District.Vertices[pool.First + i] = changed[i] = v;
		}
		pool.District.Mesh?.SetVertexBufferData( changed.AsSpan(), pool.First );
	}

	public void Destroy() => root?.Destroy();
}
