using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

using NVector2 = System.Numerics.Vector2;
using NVector3 = System.Numerics.Vector3;

/// A pool, pond or fountain. The game only has a still picture of water in it, part of the ground's model, that can be
/// walked under; here that's taken out of the model, and made into water: <see cref="PoolWater"/>. In the model's own space, metres.
sealed class PoolPatch
{
	public NVector3[] Points;
	public NVector2[] Uvs;
	public int[] Indices;

	/// The picture it has in the game.
	public DffMaterial Picture;

	/// Where the water comes up to.
	public float Level;

	/// How far the water goes down, at the most.
	public float Deep;

	/// What to do with each model's water: how far up it goes, to just under the rim (the picture's nearly at the pools'
	/// bottom); how much deeper the bed is made, for those too shallow to swim in, and from how far under the picture on that counts;
	/// and how far down the water reaches.
	readonly record struct Kind( float Raise, float Dig, float Below, float Deep );

	static readonly Dictionary<string, Kind> kinds = new()
	{
		// The villas' pools in Shoreside Vale.
		["shedge1"] = new( 1.0f, 0f, 0f, 2.4f ),
		["shedge2"] = new( 1.0f, 0f, 0f, 2.4f ),
		["shedge3"] = new( 1.0f, 0f, 0f, 2.4f ),
		["shedge4"] = new( 1.0f, 0f, 0f, 2.4f ),
		["shedge5"] = new( 0.92f, 0f, 0f, 2.4f ),
		["shedge6"] = new( 0.8f, 0f, 0f, 2.4f ),
		// The pond in Belleville Park.
		["com_park1b"] = new( 0f, 1.5f, 0.35f, 3f ),
		// On the roof of the casino, and of the skyscraper with the garden.
		["casino_garden"] = new( 0.14f, 1.7f, -0.06f, 1.9f ),
		["tshrorckgrdn"] = new( 0f, 0f, 0f, 0.6f ),
		// Fountains.
		["artgallerground"] = new( 0.1f, 0f, 0f, 0.6f ),
		["subway_monument"] = new( 0.2f, 0f, 0f, 0.7f ),
		["kb_scrap_5"] = new( 0f, 0f, 0f, 0.6f ),
	};

	public static bool Has( string model ) => kinds.ContainsKey( model );

	/// Takes the water out of a model, and digs its collision out where it's to be deeper. Null if it has none. Any thread.
	public static List<PoolPatch> Take( string model, List<DffMesh> meshes, List<ColShape> collision )
	{
		if ( !kinds.TryGetValue( model, out var kind ) ) return null;
		var found = new List<PoolPatch>();
		foreach ( var mesh in meshes )
		{
			bool IsWater( int t )
			{
				int m = t < mesh.TriangleMaterials.Length ? mesh.TriangleMaterials[t] : -1;
				return m >= 0 && m < mesh.Materials.Count && mesh.Materials[m].Texture is { } name
					&& (name.Contains( "water_pattern", StringComparison.OrdinalIgnoreCase ) || name.Contains( "waterpattern", StringComparison.OrdinalIgnoreCase ));
			}

			// Pieces that touch are one pool.
			static (int, int, int) At( NVector3 v ) => ((int)MathF.Round( v.X * 50f ), (int)MathF.Round( v.Y * 50f ), (int)MathF.Round( v.Z * 5f ));
			var pools = new List<(HashSet<(int, int, int)> Corners, List<int> Triangles)>();
			var kept = new List<int>();
			for ( int t = 0; t < mesh.Indices.Length / 3; t++ )
			{
				if ( !IsWater( t ) ) { kept.Add( t ); continue; }
				var corners = Enumerable.Range( 0, 3 ).Select( i => At( mesh.Positions[mesh.Indices[t * 3 + i]] ) ).ToHashSet();
				var triangles = new List<int> { t };
				foreach ( var other in pools.Where( p => p.Corners.Overlaps( corners ) ).ToArray() )
				{
					corners.UnionWith( other.Corners );
					triangles.AddRange( other.Triangles );
					pools.Remove( other );
				}
				pools.Add( (corners, triangles) );
			}
			if ( pools.Count == 0 ) continue;

			foreach ( var (_, triangles) in pools )
			{
				var index = new Dictionary<int, int>();
				var indices = new List<int>();
				foreach ( int t in triangles.Order() )
					for ( int i = 0; i < 3; i++ )
					{
						int v = mesh.Indices[t * 3 + i];
						if ( !index.TryGetValue( v, out int n ) ) index[v] = n = index.Count;
						indices.Add( n );
					}
				var points = index.OrderBy( p => p.Value ).Select( p => mesh.Positions[p.Key] ).ToArray();
				float level = points.Average( p => p.Z );
				Dig( kind, points, indices, level, collision );
				found.Add( new PoolPatch
				{
					Points = points.Select( p => p with { Z = level + kind.Raise } ).ToArray(),
					Uvs = index.OrderBy( p => p.Value ).Select( p => mesh.Uvs is { } uvs && p.Key < uvs.Length ? uvs[p.Key] : default ).ToArray(),
					Indices = indices.ToArray(),
					Picture = mesh.Materials[mesh.TriangleMaterials[triangles[0]]],
					Level = level + kind.Raise,
					Deep = kind.Deep,
				} );
			}
			mesh.Indices = kept.SelectMany( t => new[] { mesh.Indices[t * 3], mesh.Indices[t * 3 + 1], mesh.Indices[t * 3 + 2] } ).ToArray();
			mesh.TriangleMaterials = kept.Select( t => t < mesh.TriangleMaterials.Length ? mesh.TriangleMaterials[t] : 0 ).ToArray();
		}
		return found.Count > 0 ? found : null;
	}

	/// Whether a place is over one of the triangles, or within a couple of centimetres.
	static bool Over( NVector3 at, NVector3[] points, List<int> indices )
	{
		for ( int i = 0; i + 2 < indices.Count; i += 3 )
		{
			bool left = true, right = true;
			for ( int e = 0; e < 3; e++ )
			{
				var a = points[indices[i + e]];
				var b = points[indices[i + (e + 1) % 3]];
				float dx = b.X - a.X, dy = b.Y - a.Y, long_ = MathF.Sqrt( dx * dx + dy * dy );
				if ( long_ < 0.001f ) continue;
				float off = (dx * (at.Y - a.Y) - dy * (at.X - a.X)) / long_;
				if ( off < -0.02f ) left = false;
				if ( off > 0.02f ) right = false;
			}
			if ( left || right ) return true;
		}
		return false;
	}

	static void Dig( Kind kind, NVector3[] points, List<int> indices, float level, List<ColShape> collision )
	{
		if ( kind.Dig <= 0f || collision is null ) return;
		foreach ( var shape in collision )
			for ( int i = 0; i < (shape.Vertices?.Count ?? 0); i++ )
				if ( shape.Vertices[i].Z < level - kind.Below && shape.Vertices[i].Z > level - 4f && Over( shape.Vertices[i], points, indices ) )
					shape.Vertices[i] -= new NVector3( 0f, 0f, kind.Dig );
	}
}

/// The water in a pool, pond or fountain, on the object whose model the game has it in: the game's own picture of it, moving, to swim in.
[Title( "GTA III Pool" ), Category( "GTA III" ), Icon( "pool" )]
public sealed class PoolWater : Component, Component.ExecuteInEditor
{
	const string Shader = "shaders/gta3_pool.shader";
	const float Metre = DffModelLoader.Scale;

	/// The model it's part of.
	[Property] public string Kind { get; set; }

	/// One stretch of water: how high it is, metres, its surface, and the corners of the triangles it's made of, inches.
	internal sealed record Water( float Level, float Deep, GameObject Surface, BBox Bounds, Vector3[] Corners )
	{
		/// Whether it's there, seen from above.
		public bool Covers( Vector3 at )
		{
			if ( at.x < Bounds.Mins.x || at.y < Bounds.Mins.y || at.x > Bounds.Maxs.x || at.y > Bounds.Maxs.y ) return false;
			for ( int i = 0; i + 2 < Corners.Length; i += 3 )
			{
				static float Side( Vector3 a, Vector3 b, Vector3 p ) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
				float d = Side( Corners[i], Corners[i + 1], at ), e = Side( Corners[i + 1], Corners[i + 2], at ), f = Side( Corners[i + 2], Corners[i], at );
				if ( d >= 0f && e >= 0f && f >= 0f || d <= 0f && e <= 0f && f <= 0f ) return true;
			}
			return false;
		}
	}

	/// All there are.
	internal static readonly List<Water> All = new();

	/// The one that's at a place, or null: from a little over its surface down to its bed.
	internal static Water At( Vector3 place )
	{
		foreach ( var water in All )
		{
			float under = water.Level * Metre - place.z;
			if ( under > -3f * Metre && under < (water.Deep + 0.6f) * Metre && water.Covers( place ) ) return water;
		}
		return null;
	}

	static readonly Dictionary<string, Material> materials = new();

	static Material MaterialOf( GTA3Mount host, string txd, DffMaterial picture )
	{
		var key = $"{txd}/{picture.Texture}";
		if ( materials.TryGetValue( key, out var made ) && made.IsValid ) return made;
		var material = Material.Create( $"gta3_pool_{txd}_{picture.Texture}", Shader, true );
		material.Set( "Color", host.FindTexture( picture.Texture, txd )?.Texture ?? Defaults.White );
		// To be seen from under it too.
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		return materials[key] = material;
	}

	const int WaitFrames = 20;
	int frames;

	static Vector3 Inches( NVector3 v ) => new Vector3( v.X, v.Y, v.Z ) * Metre;

	readonly List<GameObject> made = new();
	readonly List<Water> mine = new();

	protected override void OnEnabled()
	{
		frames = 0;
		if ( GTA3Mount.Current is not { } host || host.FindModel( Kind ) is not { } loader ) return;
		foreach ( var patch in loader.Water ?? new() )
		{
			var go = new GameObject( GameObject, true, "Pool" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var renderer = go.Components.Create<ModelRenderer>();
			renderer.Model = Surface( patch, MaterialOf( host, host.TxdOf( Kind ), patch.Picture ) );
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			made.Add( go );

			var world = WorldTransform;
			var corners = patch.Indices.Select( i => world.PointToWorld( Inches( patch.Points[i] ) ) ).ToArray();
			var water = new Water( corners[0].z / Metre, patch.Deep, go, BBox.FromPoints( corners ), corners );
			mine.Add( water );
			All.Add( water );

		}
	}

	/// What makes it water to swim in comes a few frames later, as the sea's does: the Sandbox game puts a box of its own on
	/// all water there is when the map's just loaded, and that would be in the way.
	protected override void OnUpdate()
	{
		if ( frames > WaitFrames || Scene.IsEditor || ++frames <= WaitFrames || GTA3Mount.Current?.FindModel( Kind )?.Water is not { } patches ) return;
		for ( int p = 0; p < made.Count && p < patches.Count; p++ )
		{
			var patch = patches[p];
			var under = new GameObject( made[p], true, "Swim trigger" );
			under.Tags.Add( "water" );
			// Under each triangle.
			var shape = Model.Builder.WithName( $"gta3_pool_{Kind}_swim" );
			for ( int i = 0; i + 2 < patch.Indices.Length; i += 3 )
			{
				var hull = new List<Vector3>();
				for ( int k = 0; k < 3; k++ )
				{
					var at = Inches( patch.Points[patch.Indices[i + k]] );
					hull.Add( at );
					hull.Add( at + Vector3.Down * patch.Deep * Metre );
				}
				shape.AddCollisionHull( hull );
			}
			var collider = under.Components.Create<ModelCollider>();
			collider.IsTrigger = true;
			collider.Static = true;
			collider.Model = shape.Create();
#pragma warning disable CS0618
			under.Components.Create<WaterVolume>().IgnoreTags.Add( "boat" );
#pragma warning restore CS0618
		}
	}

	protected override void OnDisabled()
	{
		foreach ( var water in mine ) All.Remove( water );
		mine.Clear();
		foreach ( var go in made ) go.Destroy();
		made.Clear();
	}

	static Model Surface( PoolPatch patch, Material material )
	{
		var vertices = patch.Points.Select( ( p, i ) => new SimpleVertex( new Vector3( p.X, p.Y, p.Z ) * Metre, Vector3.Up, Vector3.Forward, new Vector2( patch.Uvs[i].X, patch.Uvs[i].Y ) ) ).ToArray();
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Length, vertices.AsSpan() );
		mesh.CreateIndexBuffer( patch.Indices.Length, patch.Indices.AsSpan() );
		mesh.Bounds = BBox.FromPoints( vertices.Select( v => v.position ) );
		return Model.Builder.WithName( "gta3_pool" ).AddMesh( mesh ).Create();
	}
}
