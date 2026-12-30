using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

using NVector3 = System.Numerics.Vector3;

/// One texture dictionary (.txd), from an archive or a loose file. Its bytes are kept only while
/// something else holds them, so loading its textures in a row reads it once.
sealed class TxdSource
{
	readonly Func<byte[]> read;
	readonly object sync = new();
	WeakReference<byte[]> cached;

	public string Name { get; }

	public TxdSource( string name, Func<byte[]> read )
	{
		Name = name;
		this.read = read;
	}

	public byte[] Data()
	{
		lock ( sync )
		{
			if ( cached is null || !cached.TryGetTarget( out var data ) )
			{
				data = read();
				cached = new WeakReference<byte[]>( data );
			}
			return data;
		}
	}
}

/// Raw bytes of an archive entry, for files with no loader of their own.
sealed class ImgEntryLoader : ResourceLoader<GTA3Mount>
{
	readonly ImgArchive archive;
	readonly ImgEntry entry;

	public ImgEntryLoader( ImgArchive archive, ImgEntry entry )
	{
		this.archive = archive;
		this.entry = entry;
	}

	protected override object Load() => archive.Read( entry );
}

/// One texture of a .txd as an s&box <see cref="Texture"/>.
sealed class TxdTextureLoader : ResourceLoader<GTA3Mount>
{
	public TxdSource Source { get; }
	public string TextureName { get; }

	public TxdTextureLoader( TxdSource source, string name )
	{
		Source = source;
		TextureName = name;
	}

	protected override object Load() => Textures.Get( Source, TextureName )?.Texture ?? Defaults.White;
}

/// Decoded textures, one per dictionary and name, shared by every model that uses them.
static class Textures
{
	public sealed record Entry( Texture Texture, bool HasAlpha, bool SoftAlpha );

	static readonly Dictionary<(string, string), Entry> cache = new();

	/// The texture, or null if the dictionary has none of that name. Main thread (creates the texture).
	public static Entry Get( TxdSource source, string name )
	{
		var key = (source.Name, name);
		lock ( cache )
			if ( cache.TryGetValue( key, out var hit ) && (hit is null || hit.Texture.IsValid) ) return hit;

		Entry entry = null;
		var decoded = Txd.Decode( source.Data(), name );
		if ( decoded is not null && decoded.Width > 0 && decoded.Height > 0 )
		{
			var texture = Texture.Create( decoded.Width, decoded.Height, ImageFormat.RGBA8888 )
				.WithName( $"gta3_{source.Name}_{name}" )
				.WithData( decoded.Rgba )
				.WithMips()
				.Finish();
			entry = new Entry( texture, decoded.HasAlpha, decoded.SoftAlpha );
		}

		lock ( cache ) cache[key] = entry;
		return entry;
	}

	public static void Clear()
	{
		lock ( cache ) cache.Clear();
	}
}

/// 1x1 textures for material inputs GTA III has nothing for.
static class Defaults
{
	static Texture Solid( byte r, byte g, byte b, string name ) =>
		Texture.Create( 1, 1, ImageFormat.RGBA8888 ).WithName( name ).WithData( new byte[] { r, g, b, 255 } ).Finish();

	public static readonly Texture White = Solid( 255, 255, 255, "gta3_white" );
	public static readonly Texture FlatNormal = Solid( 128, 128, 255, "gta3_flat_normal" );
	public static readonly Texture Roughness = Solid( 200, 200, 200, "gta3_roughness" );
	public static readonly Texture Glossy = Solid( 25, 25, 25, "gta3_glossy" );
}

/// Materials by texture, colour and alpha, made once and shared.
static class Materials
{
	static readonly Dictionary<(string Txd, string Texture, uint Colour, CarPaint? Paint, bool Additive, bool Map), Material> cache = new();

	/// The map's own shader, which adds the light baked into the models' vertex colours as the game does: in
	/// this project's Assets, and in the mount's own Assets for the normal game. Without it there's just no baked light.
	const string MapShader = "shaders/gta3_map.shader";

	static bool? hasMapShader;
	static bool HasMapShader => hasMapShader ??= HasShader( MapShader );

	/// Whether one of the mount's own shaders is there. The normal game loads those in a mount's Assets folder but
	/// doesn't list them among the mounted files, so there they're taken to have come with the mount.
	internal static bool HasShader( string path )
	{
#if GTA3_IN_GAME
		return true;
#else
		return FileSystem.Mounted.FileExists( path + "_c" ) || FileSystem.Mounted.FileExists( path );
#endif
	}

	/// The breakable shop windows. The model holds only a flat, solid cyan, which the game never shows: it draws
	/// them as clear glass instead (<see cref="Glass"/>).
	public static bool IsGlass( string model ) => model.StartsWith( "glassfx" );

	const string GlassShader = "shaders/gta3_glass.shader";
	static Material pane, shard, raw;

	/// Every shop window's: clear, with a sheen that's the game's picture of a headlight's beam.
	static Material Glass
	{
		get
		{
			if ( pane is { IsValid: true } ) return pane;
			if ( !HasShader( GlassShader ) || GTA3Mount.Current?.EffectTexture( "headlight" ) is not { IsValid: true } sheen ) return Shard;
			pane = Material.Create( "gta3_window", GlassShader, true );
			pane.Set( "Color", sheen );
			pane.SetFeature( "F_TRANSLUCENT", 1 );
			pane.SetFeature( "F_RENDER_BACKFACES", 1 );
			return pane;
		}
	}

	/// A broken window's pieces, which have to be seen fall.
	internal static Material Shard
	{
		get
		{
			if ( shard is { IsValid: true } ) return shard;
			shard = Material.Create( "gta3_shard", "shaders/standard.shader", true );
			shard.Set( "Color", Defaults.White );
			shard.Set( "Normal", Defaults.FlatNormal );
			shard.Set( "Roughness", Defaults.Glossy );
			shard.Set( "AmbientOcclusion", Defaults.White );
			shard.SetFeature( "F_TRANSLUCENT", 1 );
			shard.SetFeature( "F_RENDER_BACKFACES", 1 );
			shard.Set( "OpacityScale", 0.3f );
			return shard;
		}
	}

	/// What's left of a neck.
	internal static Material Raw
	{
		get
		{
			if ( raw is { IsValid: true } ) return raw;
			raw = Material.Create( "gta3_raw", "shaders/standard.shader", true );
			raw.Set( "Color", GTA3Mount.Current?.EffectTexture( "bloodsplat2" ) ?? Defaults.White );
			raw.Set( "Normal", Defaults.FlatNormal );
			raw.Set( "Roughness", Defaults.Roughness );
			raw.Set( "AmbientOcclusion", Defaults.White );
			raw.SetFeature( "F_RENDER_BACKFACES", 1 );
			return raw;
		}
	}

	/// The sheen on the windows goes by which way the view is turned, as in the game.
	internal static void Turn( Vector3 view )
	{
		if ( pane is { IsValid: true } ) pane.Set( "Turn", new Vector2( MathF.Atan2( view.x, view.y ) / (MathF.PI * 2f), view.z * 0.4f ) );
	}

	static readonly Color DefaultPrimary = new( 0.55f, 0.08f, 0.08f );
	static readonly Color DefaultSecondary = new( 0.75f, 0.75f, 0.75f );

	/// Cars mark their paint with placeholder colours (green the first colour, magenta the
	/// second), replaced by the car's colours from carcols.dat; a plain paint without them.
	static Color Tint( Rgba c, CarPaint? paint )
	{
		if ( c.R == 60 && c.G == 255 && c.B == 0 ) return paint?.Primary ?? DefaultPrimary;
		if ( c.R == 255 && c.G == 0 && c.B == 175 ) return paint?.Secondary ?? DefaultSecondary;
		return new Color( c.R / 255f, c.G / 255f, c.B / 255f );
	}

	public static bool IsPaint( Rgba c ) => (c.R == 60 && c.G == 255 && c.B == 0) || (c.R == 255 && c.G == 0 && c.B == 175);

	/// Main thread. <paramref name="paint"/>: the car's colours, for its painted parts.
	/// <paramref name="additive"/>: the model is added on top as light (<see cref="ObjectFlags.Additive"/>).
	/// <paramref name="glass"/>: a shop window (<see cref="IsGlass"/>).
	/// <paramref name="map"/>: part of the map, with light baked into its vertex colours.
	public static Material Get( GTA3Mount host, string txd, DffMaterial source, CarPaint? paint = null, bool additive = false, bool glass = false, bool map = false )
	{
		if ( glass ) return Glass;
		uint colour = (uint)(source.Colour.R | source.Colour.G << 8 | source.Colour.B << 16 | source.Colour.A << 24);
		if ( !IsPaint( source.Colour ) ) paint = null;
		var key = (source.Texture is null ? "" : txd ?? "", source.Texture ?? "", colour, paint, additive, map &= HasMapShader);
		lock ( cache )
			if ( cache.TryGetValue( key, out var hit ) && hit.IsValid ) return hit;

		var texture = source.Texture is null ? null : host.FindTexture( source.Texture, txd );
		var name = paint is { } p ? $"gta3_{key.Item1}_{key.Item2}_{colour:x8}_{p.Hex}" : $"gta3_{key.Item1}_{key.Item2}_{colour:x8}";
		if ( additive ) name += "_add";
		if ( map ) name += "_map";
		var material = Material.Create( name, map ? MapShader : "shaders/standard.shader", true );
		material.Set( "Color", texture?.Texture ?? Defaults.White );
		if ( !map )
		{
			material.Set( "Normal", Defaults.FlatNormal );
			material.Set( "Roughness", Defaults.Roughness );
			material.Set( "AmbientOcclusion", Defaults.White );
		}

		var tint = Tint( source.Colour, paint );
		if ( tint != Color.White ) material.Set( "ColorTint", tint );

		// GTA III draws everything from both sides (it renders with backface culling off), and
		// some models rely on it: the El's track sides, station canopies, stairs.
		material.SetFeature( "F_RENDER_BACKFACES", 1 );

		// Light overlays (window glows, lit signs) add to what's behind. Fences, trees,
		// railings: cut out. Glass and dirt decals (see-through material colour, or soft alpha
		// in the texture) blend instead, as much as the colour's alpha says (car windows: 20%).
		if ( additive )
		{
			// Glowing as its texture whatever the lighting (it's light itself).
			material.SetFeature( "F_ADDITIVE_BLEND", 1 );
			material.SetFeature( "F_SELF_ILLUM", 1 );
			if ( !map )
			{
				material.Set( "SelfIllumMask", Defaults.White );
				material.Set( "SelfIllumAlbedoFactor", 1f );
				material.Set( "SelfIllumScale", 1f );
				material.Set( "SelfIllumBrightness", 0f );
			}
		}
		else if ( source.Colour.A < 250 || texture?.SoftAlpha == true )
		{
			material.SetFeature( "F_TRANSLUCENT", 1 );
			material.Set( "OpacityScale", source.Colour.A / 255f );
		}
		else if ( texture?.HasAlpha == true )
			material.SetFeature( "F_ALPHA_TEST", 1 );

		lock ( cache ) cache[key] = material;
		return material;
	}

	public static void Clear()
	{
		lock ( cache ) cache.Clear();
		hasMapShader = null;
		pane = shard = raw = null;
	}
}

/// The part of a model that's in one material.
static class MeshParts
{
	/// Just the vertices these triangles use, and the triangles by those. The whole model's for each of its
	/// materials filled the graphics card's memory with copies.
	public static (T[] Vertices, int[] Indices) Pick<T>( T[] vertices, List<int> indices )
	{
		var place = new int[vertices.Length];
		var used = new List<T>( Math.Min( vertices.Length, indices.Count ) );
		var order = new int[indices.Count];
		for ( int i = 0; i < order.Length; i++ )
		{
			int from = indices[i];
			if ( place[from] == 0 )
			{
				used.Add( vertices[from] );
				place[from] = used.Count;
			}
			order[i] = place[from] - 1;
		}
		return (used.ToArray(), order);
	}
}

/// A .dff from an archive as an s&box <see cref="Model"/>, with its collision from the .col files.
sealed class DffModelLoader : ResourceLoader<GTA3Mount>
{
	/// GTA III works in metres, s&box in inches.
	public const float Scale = 39.3701f;

	readonly ImgArchive archive;
	readonly ImgEntry entry;

	/// The model's name, as .ide and .ipl files use it (lower case, no extension).
	public string ModelName { get; }

	public DffModelLoader( ImgArchive archive, ImgEntry entry, string modelName )
	{
		this.archive = archive;
		this.entry = entry;
		ModelName = modelName;
	}

	/// A model that's one of several in a file outside the archive.
	public DffModelLoader( string modelName, Func<List<DffMesh>> read )
	{
		ModelName = modelName;
		this.read = read;
	}

	readonly Func<List<DffMesh>> read;

	/// Solid, as the shape that goes round it.
	public bool Hull { get; init; }

	/// The .dff's bytes. Any thread.
	internal byte[] ReadData() => archive.Read( entry );

	List<DffMesh> prepared;
	List<ColShape> preparedCollision;
	readonly object prepareLock = new();

	/// The water that was in the model, once it's been read: null for none.
	internal List<PoolPatch> Water { get; private set; }

	/// Reads the model ahead of loading it: any thread, so a map can read its models in parallel.
	public void Prepare()
	{
		lock ( prepareLock )
		{
			if ( prepared is not null ) return;
			try
			{
				prepared = read?.Invoke() ?? Dff.Read( archive.Read( entry ), Host.Definition( ModelName )?.MapObject != true );
				preparedCollision = Host.FindCollision( ModelName );
				MapSeams.Mend( ModelName, prepared, preparedCollision );
				Graffiti.Attach( prepared );
				Water = PoolPatch.Take( ModelName, prepared, preparedCollision );
			}
			catch ( Exception e )
			{
				Log.Warning( $"{RelativePath}: {e.Message}" );
				prepared = new List<DffMesh>();
				preparedCollision = new List<ColShape>();
			}
		}
	}

	protected override object Load()
	{
		Prepare();
		List<DffMesh> meshes;
		List<ColShape> collision;
		lock ( prepareLock )
		{
			(meshes, collision) = (prepared, preparedCollision);
			prepared = null;
			preparedCollision = null;
		}

		var txd = Host.TxdOf( ModelName );
		var parts = new List<Mesh>();
		foreach ( var mesh in meshes )
			parts.AddRange( CreateMeshes( mesh, txd ) );

		var builder = Model.Builder.WithName( Path );
		if ( parts.Count > 0 ) builder.AddMeshes( parts.ToArray() );
		if ( !PropShapes.Add( builder, ModelName ) ) AddCollision( builder, collision );
		if ( Hull )
		{
			// Something a person can carry.
			builder.AddCollisionHull( CarModelLoader.HullPoints( meshes.SelectMany( m => m.Positions ).Select( ToSbox ).ToList() ) );
			builder.WithMass( 4f );
		}
		return builder.Create();
	}

	IEnumerable<Mesh> CreateMeshes( DffMesh source, string txd )
	{
		if ( source.Positions.Length == 0 || source.Indices.Length < 3 ) yield break;

		var normals = source.Normals ?? ComputeNormals( source );
		bool additive = Host.Definition( ModelName ) is { } known && (known.Flags & ObjectFlags.Additive) != 0;
		bool glass = Materials.IsGlass( ModelName );
		var baked = source.Colours;
		var vertices = new Vertex[source.Positions.Length];
		var bounds = BBox.FromPositionAndSize( ToSbox( source.Positions[0] ), 0 );
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var p = ToSbox( source.Positions[i] );
			var n = normals[i];
			var uv = source.Uvs is { } uvs && i < uvs.Length ? uvs[i] : default;
			vertices[i] = new Vertex
			{
				Position = p,
				Normal = new Vector3( n.X, n.Y, n.Z ),
				Tangent = new Vector4( Tangent( n ), 1 ),
				TexCoord0 = new Vector4( uv.X, uv.Y, 0, 0 ),
				// Black is no baked light.
				Color = baked is not null && i < baked.Length ? new Color32( baked[i].R, baked[i].G, baked[i].B, 255 ) : new Color32( 0, 0, 0, 255 ),
			};
			bounds = bounds.AddPoint( p );
		}
		// A window's picture is laid over the whole pane, whichever way it's turned.
		if ( glass )
			for ( int i = 0; i < vertices.Length; i++ )
			{
				var at = (vertices[i].Position - bounds.Mins) / Vector3.Max( bounds.Size, 1f );
				vertices[i].TexCoord0 = new Vector4( bounds.Size.x > bounds.Size.y ? at.x : at.y, 1f - at.z, 0, 0 );
			}

		// One mesh per material, with just the vertices it uses.
		var byMaterial = new Dictionary<int, List<int>>();
		int triangles = source.Indices.Length / 3;
		for ( int t = 0; t < triangles; t++ )
		{
			int a = source.Indices[t * 3], b = source.Indices[t * 3 + 1], c = source.Indices[t * 3 + 2];
			if ( a >= vertices.Length || b >= vertices.Length || c >= vertices.Length ) continue;
			int m = t < source.TriangleMaterials.Length ? source.TriangleMaterials[t] : 0;
			if ( !byMaterial.TryGetValue( m, out var list ) ) byMaterial[m] = list = new List<int>();
			list.Add( a ); list.Add( b ); list.Add( c );
		}

		foreach ( var (index, indices) in byMaterial )
		{
			var info = index >= 0 && index < source.Materials.Count ? source.Materials[index] : new DffMaterial( Rgba.White, null, null );
			var mesh = new Mesh( Materials.Get( Host, txd, info, additive: additive, glass: glass, map: true ) );
			var (used, order) = MeshParts.Pick( vertices, indices );
			mesh.CreateVertexBuffer( used.Length, used.AsSpan() );
			mesh.CreateIndexBuffer( order.Length, order.AsSpan() );
			mesh.Bounds = bounds;
			yield return mesh;
		}
	}

	static Vector3 ToSbox( NVector3 v ) => new Vector3( v.X, v.Y, v.Z ) * Scale;

	internal static Vector3 Tangent( NVector3 n )
	{
		var axis = MathF.Abs( n.Z ) < 0.9f ? NVector3.UnitZ : NVector3.UnitX;
		var t = NVector3.Normalize( NVector3.Cross( axis, n ) );
		return new Vector3( t.X, t.Y, t.Z );
	}

	/// Most map models have no normals (the game lights them with baked vertex colours), so
	/// they're made from the triangles: each vertex gets the area-weighted average of the
	/// faces that use it. Corners keep their edges where the model already splits vertices.
	internal static NVector3[] ComputeNormals( DffMesh mesh )
	{
		var normals = new NVector3[mesh.Positions.Length];
		for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
		{
			int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
			if ( a >= normals.Length || b >= normals.Length || c >= normals.Length ) continue;
			var n = NVector3.Cross( mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a] );
			normals[a] += n; normals[b] += n; normals[c] += n;
		}

		for ( int i = 0; i < normals.Length; i++ )
			normals[i] = normals[i].LengthSquared() > 1e-12f ? NVector3.Normalize( normals[i] ) : NVector3.UnitZ;
		return normals;
	}

	static void AddCollision( ModelBuilder builder, List<ColShape> shapes )
	{
		if ( shapes is null ) return;

		foreach ( var shape in shapes )
		{
			switch ( shape.Kind )
			{
				case ColShapeKind.Mesh:
					{
						// GTA III's triangles collide from both sides; s&box's only from the front,
						// so thin walls, rails, stairs and floors seen from behind let you through.
						// Each triangle goes in twice, once each way round.
						var indices = new List<int>( shape.Indices.Count * 2 );
						indices.AddRange( shape.Indices );
						for ( int i = 0; i + 2 < shape.Indices.Count; i += 3 )
						{
							indices.Add( shape.Indices[i] );
							indices.Add( shape.Indices[i + 2] );
							indices.Add( shape.Indices[i + 1] );
						}
						builder.AddCollisionMesh( shape.Vertices.Select( ToSbox ).ToList(), indices );
						break;
					}
				case ColShapeKind.Sphere when shape.Radius > 0:
					builder.AddCollisionSphere( shape.Radius * Scale, ToSbox( shape.A ) );
					break;
				case ColShapeKind.Box:
					{
						var min = NVector3.Min( shape.A, shape.B );
						var max = NVector3.Max( shape.A, shape.B );
						// Some are quite flat: walls, doors and floors. Those get a little body, floors below their surface.
						const float Thin = 0.05f;
						var size = max - min;
						if ( size.X < Thin ) { min.X -= Thin / 2; max.X += Thin / 2; }
						if ( size.Y < Thin ) { min.Y -= Thin / 2; max.Y += Thin / 2; }
						if ( size.Z < Thin ) min.Z -= Thin;
						var corners = new List<Vector3>( 8 );
						for ( int i = 0; i < 8; i++ )
							corners.Add( ToSbox( new NVector3( (i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z ) ) );
						builder.AddCollisionHull( corners );
						break;
					}
			}
		}
	}
}
