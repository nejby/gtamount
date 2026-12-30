using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

using NVector3 = System.Numerics.Vector3;

/// A default.ide cars line: id, model, txd, type (car, boat, train, heli, plane), handling id,
/// game name (a key into the game's text), class, frequency, level, comprules; cars add the
/// wheel model's id and the wheels' scale (their diameter, metres).
public sealed record CarDefinition( int Id, string Name, string Txd, string Type, string Handling, string GameName, int WheelId, float WheelScale );

/// A handling.cfg line, the parts a drivable car uses. Metres, kilograms, km/h.
public sealed record HandlingData( string Id, float Mass, NVector3 Dimensions, NVector3 CentreOfMass, float Traction,
	int Gears, float MaxVelocity, float Acceleration, char Drive, float BrakeDeceleration, float BrakeBias, float SteeringLock, int Flags = 0 )
{
	/// So low that people climb in and out of it another way.
	public bool Low => (Flags & 0x80) != 0;
	public bool Bus => (Flags & 0x40) != 0 || Id == "BUS";
}

/// A car's two colours: carcols.dat's replacements for the placeholder paint.
public readonly record struct CarPaint( Rgba First, Rgba Second )
{
	public Color Primary => new( First.R / 255f, First.G / 255f, First.B / 255f );
	public Color Secondary => new( Second.R / 255f, Second.G / 255f, Second.B / 255f );
	public string Hex => $"{First.R:x2}{First.G:x2}{First.B:x2}{Second.R:x2}{Second.G:x2}{Second.B:x2}";
}

/// The text files describing GTA III's vehicles.
public static class VehicleData
{
	static float F( string s ) => float.Parse( s, NumberStyles.Float, CultureInfo.InvariantCulture );

	public static List<CarDefinition> ReadCars( string ide )
	{
		var result = new List<CarDefinition>();
		foreach ( var (section, f) in MapText.Lines( ide ) )
		{
			if ( section != "cars" || f.Length < 6 ) continue;
			if ( !int.TryParse( f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id ) ) continue;
			int wheel = -1;
			float scale = 0.7f;
			if ( f.Length >= 12 && int.TryParse( f[10], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w ) )
			{
				wheel = w;
				scale = F( f[11] );
			}
			result.Add( new CarDefinition( id, f[1].ToLowerInvariant(), f[2].ToLowerInvariant(), f[3].ToLowerInvariant(), f[4].ToUpperInvariant(), f[5].ToUpperInvariant(), wheel, scale ) );
		}
		return result;
	}

	/// handling.cfg: id, mass, dimensions xyz, centre of mass xyz, % submerged, traction multiplier,
	/// traction loss, traction bias, gears, max velocity, engine acceleration, drive (F/R/4), engine
	/// type, brake deceleration, brake bias, ABS, steering lock, then suspension and the rest.
	public static Dictionary<string, HandlingData> ReadHandling( string text )
	{
		var result = new Dictionary<string, HandlingData>();
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw.Trim();
			if ( line.Length == 0 || !char.IsLetter( line[0] ) ) continue;
			var f = line.Split( new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length < 21 ) continue;
			try
			{
				result[f[0].ToUpperInvariant()] = new HandlingData( f[0].ToUpperInvariant(), F( f[1] ),
					new NVector3( F( f[2] ), F( f[3] ), F( f[4] ) ), new NVector3( F( f[5] ), F( f[6] ), F( f[7] ) ),
					F( f[9] ), (int)F( f[12] ), F( f[13] ), F( f[14] ), char.ToUpperInvariant( f[15][0] ), F( f[17] ), F( f[18] ), F( f[20] ),
					f.Length > 29 && int.TryParse( f[29], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags ) ? flags : 0 );
			}
			catch ( FormatException ) { }
		}
		return result;
	}

	/// carcols.dat: a palette ("col": r, g, b) and each car's colour pairs ("car": name, then pairs of palette indices).
	public static Dictionary<string, List<CarPaint>> ReadCarColours( string text )
	{
		var palette = new List<Rgba>();
		var result = new Dictionary<string, List<CarPaint>>();
		foreach ( var (section, f) in MapText.Lines( text ) )
		{
			if ( section == "col" && f.Length >= 3 )
			{
				if ( int.TryParse( f[0], out var r ) && int.TryParse( f[1], out var g ) && int.TryParse( f[2], out var b ) )
					palette.Add( new Rgba( (byte)r, (byte)g, (byte)b, 255 ) );
			}
			else if ( section == "car" && f.Length >= 3 )
			{
				var pairs = new List<CarPaint>();
				for ( int i = 1; i + 1 < f.Length; i += 2 )
				{
					if ( !int.TryParse( f[i], out var a ) || !int.TryParse( f[i + 1], out var b ) ) continue;
					if ( a < 0 || b < 0 || a >= palette.Count || b >= palette.Count ) continue;
					pairs.Add( new CarPaint( palette[a], palette[b] ) );
				}
				if ( pairs.Count > 0 ) result[f[0].ToLowerInvariant()] = pairs;
			}
		}
		return result;
	}

	/// A .gxt text file: "TKEY", its size, entries of (offset into TDAT, 8-character key), then
	/// "TDAT", its size, and zero-ended UTF-16 strings.
	public static Dictionary<string, string> ReadGxt( byte[] data )
	{
		var result = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		if ( data.Length < 16 || System.Text.Encoding.ASCII.GetString( data, 0, 4 ) != "TKEY" ) return result;
		int keys = BitConverter.ToInt32( data, 4 );
		int tdat = 8 + keys;
		if ( tdat + 8 > data.Length || System.Text.Encoding.ASCII.GetString( data, tdat, 4 ) != "TDAT" ) return result;
		int strings = tdat + 8;

		for ( int at = 8; at + 12 <= 8 + keys; at += 12 )
		{
			int offset = BitConverter.ToInt32( data, at );
			var key = System.Text.Encoding.ASCII.GetString( data, at + 4, 8 ).TrimEnd( '\0' );
			int start = strings + offset, end = start;
			while ( end + 1 < data.Length && (data[end] | data[end + 1]) != 0 ) end += 2;
			if ( start >= 0 && end <= data.Length ) result.TryAdd( key, System.Text.Encoding.Unicode.GetString( data, start, end - start ) );
		}
		return result;
	}
}

/// Where a car's wheels and driver go, from its .dff's dummies. GTA III space: metres, x right, y forward, z up.
sealed class CarLayout
{
	/// Front left, front right, rear left, rear right: the order s&box's vehicles use.
	public static readonly string[] Dummies = { "wheel_lf_dummy", "wheel_rf_dummy", "wheel_lb_dummy", "wheel_rb_dummy" };
	public static readonly string[] Corners = { "fl", "fr", "rl", "rr" };

	public NVector3[] Wheels = new NVector3[4];
	public NVector3 Seat;

	/// The back seat on the passenger's side, or null if the game's given it none.
	public NVector3? Back;

	/// How many sit in it, driver included.
	public int Seats = 2;

	/// The roof over each of them, as <see cref="Headroom"/>.
	public float[] Rooms = Array.Empty<float>();

	public float Room( int place ) => place < Rooms.Length ? Rooms[place] : Headroom;

	/// Where one of them sits, metres: 0 at the wheel, 1 beside that, then the rows behind, left first.
	public NVector3 Place( int place )
	{
		int row = place / 2;
		var at = row == 1 && Seats <= 4 && Back is { } back ? back : Seat with { Y = Seat.Y - 0.95f * row };
		return at with { X = MathF.Abs( at.X ) * (place % 2 == 0 ? -1f : 1f) };
	}

	/// By the game's own models, which have a back seat or not. The flatbed's is out on its bed.
	public static int SeatsOf( string car, bool back ) => car switch { "bus" or "coach" => 8, "rcbandit" => 1, "flatbed" => 2, _ => back ? 4 : 2 };

	/// How far above the driver's seat the roof is, metres; more than anyone's head if there's none.
	public float Headroom = 2f;

	/// The lowest thing over a point by at least half a metre, metres: the roof over a seat.
	public static float RoofAbove( IEnumerable<DffMesh> parts, NVector3 point )
	{
		float best = 2f;
		foreach ( var part in parts )
			for ( int i = 0; i + 2 < part.Indices.Length; i += 3 )
			{
				if ( part.Indices[i] >= part.Positions.Length || part.Indices[i + 1] >= part.Positions.Length || part.Indices[i + 2] >= part.Positions.Length ) continue;
				var a = part.Positions[part.Indices[i]] - point;
				var b = part.Positions[part.Indices[i + 1]] - point;
				var c = part.Positions[part.Indices[i + 2]] - point;
				float u = b.X * c.Y - b.Y * c.X, v = c.X * a.Y - c.Y * a.X, w = a.X * b.Y - a.Y * b.X, sum = u + v + w;
				if ( MathF.Abs( sum ) < 1e-8f || (u < 0 || v < 0 || w < 0) && (u > 0 || v > 0 || w > 0) ) continue;
				float height = (a.Z * u + b.Z * v + c.Z * w) / sum;
				if ( height > 0.5f && height < best ) best = height;
			}
		return best;
	}
	public NVector3 Min, Max;

	/// The steering wheel's middle and the rim's radius. Cars whose model has none get where the others have it.
	public NVector3 Steering;
	public float SteeringRadius = 0.165f;

	/// Which way the wheel faces: at the driver, and up a little.
	public NVector3 SteeringFace = new( 0f, -1f, 0f );

	/// Finds the steering wheel. It's part of the car's body, but its rims and spokes are pieces that touch nothing else:
	/// the rim is the round one in front of the driver.
	public void FindSteering( IEnumerable<DffMesh> parts, NVector3 seat, float furthest = 0.7f )
	{
		Steering = seat + new NVector3( 0f, 0.36f, 0.33f );
		foreach ( var part in parts )
			foreach ( var piece in Pieces( part ) )
			{
				var (min, max) = Box( part, piece );
				var size = max - min;
				var at = (min + max) / 2f - seat;
				if ( piece.Count < 8 || size.X is < 0.26f or > 0.45f || MathF.Abs( size.X - size.Z ) > 0.06f || size.Y > 0.2f ) continue;
				if ( MathF.Abs( at.X ) > 0.12f || at.Y < 0.1f || at.Y > furthest || at.Z is < 0.1f or > 0.65f ) continue;
				// There are two rims, the inner one a little smaller.
				if ( HasSteering && size.X * 0.5f <= SteeringRadius ) continue;
				HasSteering = true;
				Steering = seat + at;
				SteeringRadius = size.X * 0.5f;
				float yz = 0, zz = 0;
				foreach ( var v in piece ) { var d = part.Positions[v] - Steering; yz += d.Y * d.Z; zz += d.Z * d.Z; }
				SteeringFace = NVector3.Normalize( new NVector3( 0f, -1f, Math.Clamp( yz / MathF.Max( zz, 1e-6f ), 0f, 0.7f ) ) );
			}
	}

	/// If the model has a steering wheel of its own to turn.
	public bool HasSteering;

	/// The vertices of a mesh that are the steering wheel's: both rims and the spokes, not the column.
	public HashSet<int> SteeringVertices( DffMesh part )
	{
		var result = new HashSet<int>();
		if ( !HasSteering ) return result;
		foreach ( var piece in Pieces( part ) )
		{
			var (min, max) = Box( part, piece );
			var size = max - min;
			if ( ((min + max) / 2f - Steering).Length() < 0.06f && size.X <= SteeringRadius * 2.05f && size.Y < 0.16f && size.Z <= SteeringRadius * 2.2f ) result.UnionWith( piece );
		}
		return result;
	}

	static (NVector3 Min, NVector3 Max) Box( DffMesh part, List<int> piece )
	{
		NVector3 min = part.Positions[piece[0]], max = min;
		foreach ( var v in piece ) { min = NVector3.Min( min, part.Positions[v] ); max = NVector3.Max( max, part.Positions[v] ); }
		return (min, max);
	}

	/// The mesh's separate pieces: its vertices, grouped by the triangles that join them. Those in one place count as one.
	static IEnumerable<List<int>> Pieces( DffMesh part )
	{
		var positions = part.Positions;
		var same = new Dictionary<(int, int, int), int>();
		var group = new int[positions.Length];
		for ( int i = 0; i < positions.Length; i++ )
		{
			var p = positions[i] * 500f;
			var key = ((int)MathF.Round( p.X ), (int)MathF.Round( p.Y ), (int)MathF.Round( p.Z ));
			if ( !same.TryGetValue( key, out group[i] ) ) same[key] = group[i] = i;
		}
		int Root( int i )
		{
			while ( group[i] != i ) i = group[i] = group[group[i]];
			return i;
		}
		for ( int t = 0; t + 2 < part.Indices.Length; t += 3 )
		{
			int a = part.Indices[t], b = part.Indices[t + 1], c = part.Indices[t + 2];
			if ( a >= group.Length || b >= group.Length || c >= group.Length ) continue;
			group[Root( a )] = Root( b );
			group[Root( b )] = Root( c );
		}
		return Enumerable.Range( 0, positions.Length ).GroupBy( Root ).Select( g => g.ToList() );
	}

	/// What opens, dents or comes off (<see cref="CarBody"/>).
	public List<CarPart> Parts = new();

	/// One of each pair of lamps; the other mirrors it across the car.
	public NVector3 Headlight, Taillight;

	/// The wheel model's geometry, unscaled, and its size once scaled for this car (metres).
	public DffMesh Wheel;
	public float WheelRadius, WheelWidth;

	public static bool IsLeft( int corner ) => corner % 2 == 0;
}

/// A vertex bound to one bone: the car's body to its root, each wheel to its spin bone.
[StructLayout( LayoutKind.Sequential )]
struct CarVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord] public Vector2 TexCoord;
	[VertexLayout.BlendIndices] public Color32 BlendIndices;
	[VertexLayout.BlendWeight] public Color32 BlendWeights;
}

/// A car as a model s&box's four-wheeled vehicles can drive: its body (the undamaged parts) on
/// a root bone, and a wheel, from wheels.dff, on each corner's spin bone. Turned to face s&box's
/// forward (+x); GTA III's cars face +y.
sealed class CarModelLoader : ResourceLoader<GTA3Mount>
{
	/// How far the wheels' bones sit above the .dff's wheel dummies, inches: the suspension's travel
	/// with the car at rest (<see cref="CarPrefabLoader.SpringLength"/> less the springs' sag under
	/// the car's weight, which doesn't depend on its mass), so the car stands at GTA III's height.
	public const float RideHeight = 1.4f;

	const float Scale = DffModelLoader.Scale;

	public CarDefinition Car { get; }

	/// The materials that take the car's colours, and what they were made from.
	public Dictionary<Material, (string Txd, DffMaterial Material)> Painted { get; } = new();

	/// The car's parts as models of their own, by name.
	public Dictionary<string, CarPartLoader> PartLoaders { get; } = new();

	public CarModelLoader( CarDefinition car ) => Car = car;

	/// GTA III's space (x right, y forward) to s&box's (x forward, y left), in inches.
	public static Vector3 ToSbox( NVector3 v ) => new Vector3( v.Y, -v.X, v.Z ) * Scale;
	internal static Vector3 Direction( NVector3 v ) => new Vector3( v.Y, -v.X, v.Z );

	/// The parts the car is drawn with: the undamaged ones, and the first of its optional extras.
	static bool Keep( string frame )
	{
		var name = frame.ToLowerInvariant();
		return !name.StartsWith( "extra" ) || name == "extra1";
	}

	List<DffMesh> read;

	/// Reads the model ahead of loading it. Any thread.
	internal void Prepare()
	{
		Host.CarLayout( Car );
		read ??= Dff.Read( Host.FindModel( Car.Name ).ReadData() );
	}

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var layout = Host.CarLayout( Car );
		bool boat = Car.Type == "boat";
		if ( layout is null && !boat ) return builder.Create();

		var txd = Host.TxdOf( Car.Name );
		var paint = Host.CarPaintOf( Car.Name );
		builder.WithMass( Host.HandlingOf( Car )?.Mass ?? 1500f );

		builder.AddBone( "root", Vector3.Zero, Rotation.Identity, null );
		var lift = Vector3.Up * RideHeight;
		for ( int i = 0; i < 4 && !boat; i++ )
		{
			var at = ToSbox( layout.Wheels[i] ) + lift;
			builder.AddBone( $"wheel_{CarLayout.Corners[i]}", at, Rotation.Identity, "root" );
			builder.AddBone( $"wheel_{CarLayout.Corners[i]}_spin", at, Rotation.Identity, $"wheel_{CarLayout.Corners[i]}" );
		}

		// The Sandbox game turns the bone of this name with the steering.
		const byte steeringBone = 9;
		if ( !boat ) builder.AddBone( "steering_wheel", ToSbox( layout.Steering ), Rotation.Identity, "root" );

		var heap = new CarMeshes();
		var hull = new List<Vector3>();
		var pieces = (read ?? Dff.Read( Host.FindModel( Car.Name ).ReadData() )).Where( p => Keep( p.FrameName ) ).ToList();
		read = null;
		foreach ( var part in pieces ) hull.AddRange( part.Positions.Select( ToSbox ) );
		// The model's size is the whole car's, its bumpers and doors included.
		var size = BBox.FromPoints( hull );
		if ( !boat )
		{
			// The engine measures a model like this by its bones to tell if it's in view, and the others are all down at the
			// wheels: looking up from the driver's seat, the whole body went. These two only mark the car's corners.
			var whole = size;
			for ( int i = 0; i < 4; i++ ) whole = whole.AddBBox( BBox.FromPositionAndSize( ToSbox( layout.Wheels[i] ) + lift, layout.WheelRadius * 2f * Scale ) );
			builder.AddBone( "size_low", whole.Mins, Rotation.Identity, "root" );
			builder.AddBone( "size_high", whole.Maxs, Rotation.Identity, "root" );
		}
		foreach ( var part in pieces )
		{
			// Doors, bumpers and the like hang on the car as models of their own.
			if ( CarPart.NameOf( part.FrameName, out _ ) is null )
				Gather( heap, Host, part, txd, paint, 0, ToSbox, Direction, size, boat ? null : layout.SteeringVertices( part ), steeringBone );
		}

		// The game turns the left wheels round, so their outer face looks out.
		for ( int i = 0; i < 4 && !boat; i++ )
		{
			var centre = layout.Wheels[i];
			float flip = CarLayout.IsLeft( i ) ? -1 : 1;
			float s = Car.WheelScale;
			Gather( heap, Host, layout.Wheel, "generic", paint, (byte)(2 + i * 2),
				p => ToSbox( centre + new NVector3( p.X * flip, p.Y * flip, p.Z ) * s ) + lift,
				n => Direction( new NVector3( n.X * flip, n.Y * flip, n.Z ) ) );
		}

		var meshes = heap.Build().ToArray();
		if ( meshes.Length > 0 ) builder.AddMeshes( meshes );
		var points = HullPoints( hull );
		if ( points.Count >= 4 ) builder.AddCollisionHull( points );
		return builder.Create();
	}

	/// The body's outermost points in 32 directions: a hull that wraps the body closely. The
	/// engine's hull builder gives up on hulls of more than about 40 corners and makes none.
	internal static List<Vector3> HullPoints( List<Vector3> points )
	{
		var result = new HashSet<Vector3>();
		if ( points.Count == 0 ) return new List<Vector3>();
		const int count = 32;
		float golden = MathF.PI * (3 - MathF.Sqrt( 5 ));
		for ( int i = 0; i < count; i++ )
		{
			float z = 1 - 2 * (i + 0.5f) / count, r = MathF.Sqrt( 1 - z * z ), a = golden * i;
			var direction = new Vector3( MathF.Cos( a ) * r, MathF.Sin( a ) * r, z );
			var best = points[0];
			float most = float.MinValue;
			foreach ( var p in points )
			{
				float d = Vector3.Dot( p, direction );
				if ( d > most ) { most = d; best = p; }
			}
			result.Add( best );
		}
		return result.ToList();
	}

	internal IEnumerable<Mesh> CreateMeshes( GTA3Mount host, DffMesh source, string txd, CarPaint? paint, byte bone, Func<NVector3, Vector3> place, Func<NVector3, Vector3> turn )
	{
		var heap = new CarMeshes();
		Gather( heap, host, source, txd, paint, bone, place, turn );
		return heap.Build();
	}

	/// Puts a mesh's triangles with the others of the same material.
	void Gather( CarMeshes heap, GTA3Mount host, DffMesh source, string txd, CarPaint? paint, byte bone, Func<NVector3, Vector3> place, Func<NVector3, Vector3> turn, BBox? size = null, HashSet<int> moving = null, byte movingBone = 0 )
	{
		if ( source is null || source.Positions.Length == 0 || source.Indices.Length < 3 ) return;

		var normals = source.Normals ?? DffModelLoader.ComputeNormals( source );
		var vertices = new CarVertex[source.Positions.Length];
		var bounds = size ?? BBox.FromPositionAndSize( place( source.Positions[0] ), 0 );
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var p = place( source.Positions[i] );
			var n = turn( normals[i] ).Normal;
			var uv = source.Uvs is { } uvs && i < uvs.Length ? uvs[i] : default;
			var t = DffModelLoader.Tangent( new NVector3( n.x, n.y, n.z ) );
			vertices[i] = new CarVertex
			{
				Position = p,
				Normal = n,
				Tangent = new Vector4( t, 1 ),
				TexCoord = new Vector2( uv.X, uv.Y ),
				BlendIndices = new Color32( moving is not null && moving.Contains( i ) ? movingBone : bone, 0, 0, 0 ),
				BlendWeights = new Color32( 255, 0, 0, 0 ),
			};
			bounds = bounds.AddPoint( p );
		}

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
			var material = Materials.Get( host, txd, info, paint );
			if ( Materials.IsPaint( info.Colour ) ) Painted[material] = (txd, info);
			var (used, order) = MeshParts.Pick( vertices, indices );
			heap.Add( material, used, order, bounds );
		}
	}
}

/// What a car's drawn with, one mesh to a material. Each is drawn on its own, once more for each shadow: the four
/// wheels and the pieces of the body made four of what looks the same as one.
sealed class CarMeshes
{
	readonly Dictionary<Material, (List<CarVertex> Vertices, List<int> Indices)> parts = new();
	readonly List<Material> order = new();
	BBox? bounds;

	public void Add( Material material, CarVertex[] vertices, int[] indices, BBox around )
	{
		if ( !parts.TryGetValue( material, out var part ) )
		{
			parts[material] = part = (new(), new());
			order.Add( material );
		}
		int first = part.Vertices.Count;
		part.Vertices.AddRange( vertices );
		foreach ( int i in indices ) part.Indices.Add( first + i );
		bounds = bounds is { } so_far ? so_far.AddBBox( around ) : around;
	}

	public IEnumerable<Mesh> Build()
	{
		foreach ( var material in order )
		{
			var (vertices, indices) = parts[material];
			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
			mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
			mesh.Bounds = bounds.Value;
			yield return mesh;
		}
	}
}

/// A drivable car for the spawn menu: the car's model with a body, a seat, and the Sandbox game's
/// four-wheeled vehicle, camera and sounds, tuned from handling.cfg. The game's components are
/// reached by name, since this assembly doesn't reference the game; without them it's a prop.
sealed class CarPrefabLoader : ResourceLoader<GTA3Mount>
{
	readonly CarDefinition car;
	readonly CarModelLoader model;
	PrefabFile built;

	const float Scale = DffModelLoader.Scale;

	/// Both axles' spring length, inches. The buggy's differ (its rear wheels are bigger), which
	/// tips a car with equal wheels onto its nose. Its springs sag about 7.6 inches at rest.
	public const float SpringLength = 9f;

	public CarPrefabLoader( CarDefinition car, CarModelLoader model )
	{
		this.car = car;
		this.model = model;
	}

	protected override object Load()
	{
		GTA3Mount.ExposeTypes();
		var layout = Host.CarLayout( car );
		var handling = Host.HandlingOf( car );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", Host.CarTitle( car ) );

		using ( builder.Scope() )
		{
			var root = new GameObject( true, car.Name );
			root.Tags.Add( CityDetail.AboveTag );
			root.NetworkMode = NetworkMode.Object;

			var renderer = root.AddComponent<SkinnedModelRenderer>();
			renderer.Model = Model.Load( model.Path );
			renderer.UseAnimGraph = false;
			renderer.CreateBoneObjects = true;

			var collider = root.AddComponent<ModelCollider>();
			collider.Model = renderer.Model;
			root.AddComponent<Rigidbody>();

			foreach ( var part in layout?.Parts ?? new List<CarPart>() )
			{
				var go = new GameObject( root, true, $"part_{part.Name}" );
				go.LocalPosition = CarModelLoader.ToSbox( part.Hinge );
				go.AddComponent<ModelRenderer>().Model = Model.Load( model.PartLoaders[part.Name].Path );
			}
			// Before the seat, so that using the boot or bonnet isn't getting in.
			root.AddComponent<CarBody>().Car = car.Name;

			if ( layout is not null && handling is not null )
				AddDriving( root, layout, handling );
		}

		built = builder.Create();
		return built;
	}

	protected override void Shutdown()
	{
		if ( built is not null ) PrefabBuilder.Destroy( built );
		built = null;
		base.Shutdown();
	}

	/// From the hips of someone sitting to the top of their head, and down to their feet, inches.
	const float SittingHeight = 36f, ChairHeight = 18f;

	/// How the buggy's driver holds its wheel and rests a foot on a pedal, from the car.
	internal static readonly Rotation HandTurn = new( 0.6964f, -0.06165f, -0.12276f, 0.70438f ), FootTurn = new( 0.683f, -0.183f, 0.183f, 0.683f );

	/// The coach's windows can't be seen through: whoever's in it looks out from just in front of its windscreen. Null for the rest.
	internal static Vector3? BlindEye( string car, CarLayout layout ) => car == "coach" ? CarModelLoader.ToSbox( new NVector3( 0f, layout.Max.Y + 0.12f, layout.Seat.Z + 0.75f ) ) : null;

	void AddDriving( GameObject root, CarLayout layout, HandlingData h )
	{
		// The driver sits on the left, opposite the passenger's seat dummy.
		var seatAt = new NVector3( -MathF.Abs( layout.Seat.X ), layout.Seat.Y, layout.Seat.Z );
		var seat = new GameObject( root, true, "driver_seat" );
		var sit = new GameObject( seat, true, "sit" );
		// As the Sandbox game's buggy has its driver: on a chair, hands on the wheel and feet at the pedals. The game's cars
		// are lower than s&box's people are tall, so they sit deeper in the seat and lean back, to have the head under the roof.
		var hips = CarModelLoader.ToSbox( seatAt );
		var reach = CarModelLoader.ToSbox( layout.Steering ) - hips;
		float room = layout.Headroom * Scale;
		// Sports cars have the wheel closer, and the driver further back for it.
		float close = Math.Clamp( (13f - reach.x) / 4.5f, 0f, 1f );
		SitDown( sit, hips, room, 4f + 8f * close, 3.5f * close );
		var eye = new GameObject( seat, true, "eye" );
		// Under the roof, not in it: the game's cars are lower than s&box's people are tall.
		eye.LocalPosition = BlindEye( car.Name, layout ) ?? CarModelLoader.ToSbox( seatAt ) + Vector3.Up * Math.Min( 28f, layout.Headroom * Scale - 5f );

		var exits = new GameObject( seat, true, "exit" );
		GameObject Exit( string name, NVector3 at )
		{
			var go = new GameObject( exits, true, name );
			go.LocalPosition = CarModelLoader.ToSbox( at );
			return go;
		}
		float ground = layout.Wheels.Min( w => w.Z ) - layout.WheelRadius;
		var left = Exit( "left", new NVector3( layout.Min.X - 0.8f, seatAt.Y, ground ) );
		var right = Exit( "right", new NVector3( layout.Max.X + 0.8f, seatAt.Y, ground ) );
		var back = Exit( "back", new NVector3( 0, layout.Min.Y - 1.2f, ground ) );

		var chair = root.AddComponent<BaseChair>();
		chair.SeatPosition = sit;
		chair.EyePosition = eye;
		chair.ExitPoints = new[] { left, right, back };
		chair.SitPose = BaseChair.AnimatorSitPose.Chair;
		chair.TooltipTitle = "Drive";
		chair.TooltipIcon = "directions_car";

		var buggy = BuggyComponents();
		var vehicle = Create( root, "FourWheelVehicle", buggy );
		if ( vehicle is null ) return;
		Set( vehicle, "Seat", chair );
		HoldWheel( vehicle, seat, layout, hips );
		Tune( vehicle, layout, h );

		var camera = Create( root, "VehicleCamera", buggy );
		if ( camera is not null )
		{
			float size = Math.Clamp( h.Dimensions.Y / 3.6f, 0.8f, 2.5f );
			Set( camera, "Distance", 230f * size );
			Set( camera, "Height", 120f * MathF.Sqrt( size ) );
		}

		var sounds = Create( root, "VehicleSounds", buggy );
		if ( sounds is not null )
		{
			Set( sounds, "Vehicle", vehicle );
			Set( sounds, "ShiftPops", false );
			// The car has its own (CarSounds). The game's component stays for its horn key, which it syncs.
			foreach ( var name in new[] { "BackfireSound", "HornSound", "SkidSound", "SuspensionSound" } ) Set( sounds, name, null );
			foreach ( var list in new[] { "States", "CrashSounds" } )
				if ( Get( sounds, list ) is System.Collections.IEnumerable entries )
					foreach ( var entry in entries ) Set( entry, "Sound", null );
			root.AddComponent<CarSounds>().Car = car.Name;
		}

		root.AddComponent<CarPaintJob>().Car = car.Name;
		if ( car.Name == "dodo" ) root.AddComponent<PlaneWings>();
		if ( car.Name == "rhino" ) ArmTank( root, sounds );
		var lights = root.AddComponent<CarLights>();
		lights.Headlight = CarModelLoader.ToSbox( layout.Headlight );
		lights.Taillight = CarModelLoader.ToSbox( layout.Taillight );
	}

	/// The tank: its gun, armour that knocks, bullets and blasts hardly dent, and the horn on the other mouse button, as the
	/// first one fires.
	void ArmTank( GameObject root, Component sounds )
	{
		root.AddComponent<TankGun>();
		if ( root.GetComponent<CarBody>( true ) is { } shell ) shell.DamageScale = 0.01f;
		if ( sounds is null || Get( sounds, "Horn" ) is not { } horn ) return;
		Set( horn, "Action", "Attack2" );
		Set( sounds, "Horn", horn );
	}

	/// Where somebody sits: leaning back so many degrees, that far behind the seat's middle, and as deep in it as it takes to have their head under the roof.
	internal static void SitDown( GameObject sit, Vector3 hips, float room, float lean, float behind )
	{
		var leaning = Rotation.FromPitch( -lean );
		float sink = Math.Clamp( SittingHeight * MathF.Cos( lean.DegreeToRadian() ) + 1f - room, 0f, 9f );
		sit.LocalRotation = leaning;
		sit.LocalPosition = hips + new Vector3( -behind, 0f, -sink ) - leaning.Up * ChairHeight;
	}

	/// The driver's hands on the wheel, which turn with it, and feet at the pedals: the vehicle puts them there.
	static void HoldWheel( Component vehicle, GameObject seat, CarLayout layout, Vector3 hips )
	{
		GameObject Rest( string property, GameObject parent, Vector3 at, Rotation turn )
		{
			var go = new GameObject( parent, true, property );
			go.LocalPosition = at;
			go.LocalRotation = turn;
			Set( vehicle, property, go );
			return go;
		}

		var wheel = new GameObject( seat, true, "wheel" );
		wheel.LocalPosition = CarModelLoader.ToSbox( layout.Steering );
		wheel.AddComponent<SteeringHold>();
		float rim = layout.SteeringRadius * Scale + 1f;
		// The wrists are behind the rim, with the fingers round it.
		Rest( "LeftHand", wheel, new Vector3( -3f, rim, -0.5f ), HandTurn );
		Rest( "RightHand", wheel, new Vector3( -3f, -rim, -0.5f ), HandTurn );

		// On the floor in front of them, the left one always: else it hangs out under the car, a chair being higher than its seat.
		Rest( "LeftFoot", seat, hips + new Vector3( 22f, 5f, -8f ), FootTurn );
		Rest( "RightFoot", seat, hips + new Vector3( 22f, -4f, -8f ), FootTurn );
		Rest( "BrakeFoot", seat, hips + new Vector3( 21f, -1f, -7f ), FootTurn );
		Set( vehicle, "ClutchFootThreshold", 0f );
		// The seat leans already.
		Set( vehicle, "DriverTilt", 0f );
		Set( vehicle, "SteeringWheelAxis", CarModelLoader.Direction( layout.SteeringFace ) );
	}

	/// How much harder a car would have to be pulled sideways than its tyres can, to tip it.
	const float RollMargin = 1.6f;

	/// The tyres' grip: the buggy's, more or less of it by GTA III's traction.
	static float Grip( HandlingData h ) => 1.337f * Math.Clamp( h.Traction / 0.85f, 0.7f, 1.4f );

	/// The handling figures as the vehicle's tuning, starting from the Sandbox buggy's. Speeds go
	/// from GTA III's km/h to the vehicle's mph, a little slower; the engine is as strong as the
	/// buggy's for its weight and GTA III's acceleration; drive and brakes split as the handling says.
	static void Tune( Component vehicle, CarLayout layout, HandlingData h )
	{
		var body = Get( vehicle, "Body" );
		Set( body, "MassOverride", h.Mass );

		// handling.cfg puts the weight at about half the car's height, and the game keeps cars on their wheels its
		// own way. Here that rolls three cars in four on a hard turn: a car tips once its tyres pull harder than half
		// its track over the height of its weight, so the weight goes low enough that the tyres slide first.
		float grip = Grip( h );
		float track = MathF.Min( MathF.Abs( layout.Wheels[1].X - layout.Wheels[0].X ), MathF.Abs( layout.Wheels[3].X - layout.Wheels[2].X ) );
		float road = layout.Wheels.Min( w => w.Z ) - layout.WheelRadius;
		var centre = h.CentreOfMass;
		centre.Z = MathF.Min( centre.Z, road + track * 0.5f / (grip * RollMargin) );
		Set( body, "MassCenterOverride", CarModelLoader.ToSbox( centre ) );

		var engine = Get( vehicle, "Engine" );
		float maxSpeed = h.MaxVelocity * 0.621f * 0.8f;
		Set( engine, "MaxSpeed", maxSpeed );
		Set( engine, "BoostMaxSpeed", maxSpeed );
		Set( engine, "MaxReverseSpeed", Math.Min( 20f, maxSpeed * 0.25f ) );
		Set( engine, "Horsepower", Math.Clamp( h.Acceleration * h.Mass * 0.014f, 120f, 1200f ) );

		var steering = Get( vehicle, "Steering" );
		Set( steering, "DegreesSlow", Math.Clamp( h.SteeringLock, 20f, 50f ) );

		float front = h.Drive switch { 'F' => 1f, 'R' => 0f, _ => 0.5f };
		float brakeFront = Math.Clamp( h.BrakeBias, 0.2f, 0.8f );
		float radius = layout.WheelRadius * Scale;
		float width = Math.Max( 4f, layout.WheelWidth * Scale );

		foreach ( var (name, torque, brake) in new[] { ("FrontAxle", front, brakeFront), ("RearAxle", 1f - front, 1f - brakeFront) } )
		{
			var axle = Get( vehicle, name );
			Set( axle, "WheelRadius", radius );
			Set( axle, "TyreWidth", width );
			Set( axle, "TorqueFactor", torque );
			Set( axle, "BrakeFactor", brake );
			Set( axle, "Friction", grip );
			Set( axle, "SpringAdditionalLength", SpringLength );
		}
	}

	/// The Sandbox buggy's components as saved, to start each car's settings from, by type name.
	static Dictionary<string, JsonObject> BuggyComponents()
	{
		var result = new Dictionary<string, JsonObject>();
		try
		{
			var prefab = ResourceLibrary.Get<PrefabFile>( "vehicles/buggy/buggy.prefab" );
			if ( prefab?.RootObject?["Components"] is JsonArray components )
				foreach ( var c in components.OfType<JsonObject>() )
					if ( c["__type"]?.GetValue<string>() is { } type ) result.TryAdd( type, c );
		}
		catch ( Exception e ) { Log.Warning( $"GTA III cars: couldn't read the buggy's settings: {e.Message}" ); }
		return result;
	}

	/// Adds a Sandbox game component by type name, with the buggy's settings for it: its values,
	/// not its links to the buggy's own objects. Null if the game isn't loaded.
	static Component Create( GameObject go, string typeName, Dictionary<string, JsonObject> buggy )
	{
		var type = TypeLibrary.GetType( typeName );
		if ( type is null ) return null;
		var component = go.Components.Create( type, true );
		if ( component is null || !buggy.TryGetValue( typeName, out var saved ) ) return component;

		foreach ( var (key, value) in saved )
		{
			if ( key.StartsWith( "__" ) || key.StartsWith( "On" ) || key == "Flags" || value is null ) continue;
			if ( value is JsonObject o && o.ContainsKey( "_type" ) ) continue;
			var property = GameApi.Property( component, key );
			if ( property is null || !property.CanWrite ) continue;
			try { property.SetValue( component, Json.FromNode( value, property.PropertyType ) ); }
			catch ( Exception ) { }
		}
		return component;
	}

	static object Get( object target, string name ) => GameApi.Get( target, name );

	static void Set( object target, string name, object value )
	{
		var property = GameApi.Property( target, name );
		if ( property is null || !property.CanWrite )
		{
			Log.Warning( $"GTA III cars: {target?.GetType().Name} has no {name}" );
			return;
		}
		property.SetValue( target, value );
	}
}

/// What the driver's hands are on: goes round with the car's steering wheel, a bone the vehicle turns.
[Title( "GTA III Steering Wheel" ), Category( "GTA III" ), Icon( "sports_motorsports" )]
public sealed class SteeringHold : Component
{
	SkinnedModelRenderer car;
	GameObject bone;

	protected override void OnPreRender() => Follow();
	protected override void OnUpdate() => Follow();

	void Follow()
	{
		if ( !car.IsValid() ) car = GetComponentInParent<SkinnedModelRenderer>();
		if ( !car.IsValid() || car.Model is not { } model || !model.Bones.HasBone( "steering_wheel" ) ) return;
		if ( !bone.IsValid() ) bone = car.GetBoneObject( model.Bones.GetBone( "steering_wheel" ).Index );
		if ( bone.IsValid() ) WorldRotation = bone.WorldRotation;
	}
}
