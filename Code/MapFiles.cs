using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace GTA3;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// An .ide definition: a model, its texture dictionary and how far away it's drawn (metres).
/// <paramref name="MapObject"/> for objs/tobj entries: the game gives those a frame of their own,
/// ignoring the ones in the .dff; cars, peds and weapons keep their frame hierarchy.
/// <paramref name="Flags"/>: see <see cref="ObjectFlags"/>. A tobj is drawn from hour
/// <paramref name="TimeOn"/> to <paramref name="TimeOff"/> (wrapping past midnight).
public sealed record ObjectDefinition( int Id, string Name, string Txd, float DrawDistance, bool Timed, bool MapObject, int Flags = 0, int TimeOn = 0, int TimeOff = 24 );

/// The .ide object flags the game draws by.
public static class ObjectFlags
{
	/// Alpha blended, drawn after everything solid: fences, gates, glass.
	public const int DrawLast = 4;
	/// Added on top as light: the night window glows and lit signs.
	public const int Additive = 8;
	/// Part of the subway: its halls and tunnels.
	public const int Subway = 16;
	/// Doesn't write depth: baked shadow decals laid over the ground.
	public const int NoDepthWrite = 64;
}

/// A light on a model (an .ide 2dfx entry of type 0): where it is on the model (metres), its
/// colour, how far away its corona shows, the range it lights (0: none), the corona's size, the
/// light pool it casts on the ground, when it's on (<see cref="Mode"/>: 0 always, 1 at night,
/// then flickering and flashing ones, each also at night) and its flags (2, 4: fog glow).
public sealed record ModelLight( int ModelId, Vector3 Offset, Rgba Colour, float Distance, float Range, float Size, float ShadowSize, float ShadowStrength, int Mode, int Flags );

/// An .ipl placement: a model by id and name, where it stands (metres) and how it's turned (stored inverted).
public readonly record struct Instance( int Id, string Name, Vector3 Position, Vector3 Scale, Quaternion Rotation );

/// GTA III's text map files: lines of comma-separated fields in named sections ending at "end".
public static class MapText
{
	internal static IEnumerable<(string Section, string[] Fields)> Lines( string text )
	{
		string section = null;
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw;
			int hash = line.IndexOf( '#' );
			if ( hash >= 0 ) line = line[..hash];
			line = line.Trim();
			if ( line.Length == 0 ) continue;

			if ( section is null ) { section = line.ToLowerInvariant(); continue; }
			if ( line.Equals( "end", StringComparison.OrdinalIgnoreCase ) ) { section = null; continue; }

			var fields = line.Split( new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
			yield return (section, fields);
		}
	}

	static float F( string s ) => float.Parse( s, NumberStyles.Float, CultureInfo.InvariantCulture );
	static int I( string s ) => int.Parse( s, CultureInfo.InvariantCulture );

	/// objs: id, name, txd, mesh count, a draw distance per mesh, flags. tobj adds on and off
	/// hours. cars, peds, weap and hier also start id, name, txd; those get no draw distance.
	public static List<ObjectDefinition> ReadIde( string text )
	{
		var result = new List<ObjectDefinition>();
		foreach ( var (section, f) in Lines( text ) )
		{
			if ( section is "cars" or "peds" or "weap" or "hier" && f.Length >= 3 )
			{
				if ( int.TryParse( f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id ) )
					result.Add( new ObjectDefinition( id, f[1].ToLowerInvariant(), f[2].ToLowerInvariant(), 0, false, false ) );
				continue;
			}

			if ( section is not ("objs" or "tobj") || f.Length < 5 ) continue;
			try
			{
				int meshes = I( f[3] );
				float distance = F( f[4] );
				// Some lines leave the mesh count out: id, name, txd, distance, flags.
				if ( f.Length == 5 || meshes > 3 ) distance = F( f[3] );
				bool timed = section == "tobj";
				// objs end with the flags; tobj with the flags, then the hours it's drawn from and to.
				int flags = timed ? I( f[^3] ) : I( f[^1] );
				int on = timed ? I( f[^2] ) : 0, off = timed ? I( f[^1] ) : 24;
				// Two sheets of lit office windows in Staunton have no hours, the game's own slip: they're lit all day there. They get
				// those of the ones on the buildings round them.
				if ( !timed && f[1].ToLowerInvariant() is ("comlights_top03" or "comlights02") )
					(timed, on, off) = (true, 19, f[1].EndsWith( "02" ) ? 4 : 6);
				result.Add( new ObjectDefinition( I( f[0] ), f[1].ToLowerInvariant(), f[2].ToLowerInvariant(), distance, timed, true, flags, on, off ) );
			}
			catch ( FormatException ) { }
		}
		return result;
	}

	/// 2dfx lights: id, x, y, z, r, g, b, 200, 0 (a light), corona texture, shadow texture,
	/// corona distance, light range, corona size, shadow size, shadow intensity, mode, wet
	/// reflection, lens flare, flags. Other 2dfx types (particles, ped attractors) are skipped.
	public static List<ModelLight> ReadLights( string text )
	{
		var result = new List<ModelLight>();
		foreach ( var (section, f) in Lines( text ) )
		{
			if ( section != "2dfx" || f.Length < 20 || f[8] != "0" ) continue;
			try
			{
				result.Add( new ModelLight( I( f[0] ), new Vector3( F( f[1] ), F( f[2] ), F( f[3] ) ),
					new Rgba( (byte)I( f[4] ), (byte)I( f[5] ), (byte)I( f[6] ), 255 ),
					F( f[11] ), F( f[12] ), F( f[13] ), F( f[14] ), F( f[15] ) / 255f, I( f[16] ), I( f[19] ) ) );
			}
			catch ( FormatException ) { }
		}
		return result;
	}

	/// 2dfx particles: id, x, y, z, r, g, b, a, 1 (particles), which effect, direction x, y, z, scale.
	public static List<ModelVent> ReadVents( string text )
	{
		var result = new List<ModelVent>();
		foreach ( var (section, f) in Lines( text ) )
		{
			if ( section != "2dfx" || f.Length < 14 || f[8] != "1" ) continue;
			try { result.Add( new ModelVent( I( f[0] ), new Vector3( F( f[1] ), F( f[2] ), F( f[3] ) ), I( f[9] ), new Vector3( F( f[10] ), F( f[11] ), F( f[12] ) ) * 200f, F( f[13] ) ) ); }
			catch ( FormatException ) { }
		}
		return result;
	}

	/// inst: id, name, x, y, z, scale x, y, z, rotation x, y, z, w.
	public static List<Instance> ReadIpl( string text )
	{
		var result = new List<Instance>();
		foreach ( var (section, f) in Lines( text ) )
		{
			if ( section != "inst" || f.Length < 12 ) continue;
			try
			{
				result.Add( new Instance( I( f[0] ), f[1].ToLowerInvariant(),
					new Vector3( F( f[2] ), F( f[3] ), F( f[4] ) ),
					new Vector3( F( f[5] ), F( f[6] ), F( f[7] ) ),
					new Quaternion( F( f[8] ), F( f[9] ), F( f[10] ), F( f[11] ) ) ) );
			}
			catch ( FormatException ) { }
		}
		return result;
	}

	/// water.dat: lines of water level, then the rectangle's left, bottom, right and top (metres).
	/// Lines starting with ';' are comments.
	public static List<(float Level, float MinX, float MinY, float MaxX, float MaxY)> ReadWater( string text )
	{
		var result = new List<(float, float, float, float, float)>();
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw.Trim();
			if ( line.Length == 0 || line.StartsWith( ';' ) ) continue;
			var f = line.Split( new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
			if ( f.Length < 5 ) continue;
			try { result.Add( (F( f[0] ), F( f[1] ), F( f[2] ), F( f[3] ), F( f[4] )) ); }
			catch ( FormatException ) { }
		}
		return result;
	}
}

/// The water the PC game draws (data/waterpro.dat): the heights of its water levels, and a
/// 128 x 128 grid of 32 m blocks over the world from -2048 to 2048 m, each naming a level or
/// none (top bit set).
public sealed class WaterGrid
{
	public const int Cells = 128;
	public const float CellSize = 32, Origin = -2048;

	public float[] Levels;

	/// Level index per block, [x, y]; -1 for no water.
	public int[,] Blocks = new int[Cells, Cells];

	public static WaterGrid Read( ReadOnlySpan<byte> data )
	{
		int count = Rw.I32( data, 0 );
		var grid = new WaterGrid { Levels = new float[Math.Clamp( count, 0, 48 )] };
		for ( int i = 0; i < grid.Levels.Length; i++ ) grid.Levels[i] = Rw.F32( data, 4 + i * 4 );

		int fine = 4 + 48 * 4 + 48 * 16 + 64 * 64;
		for ( int x = 0; x < Cells; x++ )
			for ( int y = 0; y < Cells; y++ )
			{
				int v = data[fine + x * Cells + y];
				grid.Blocks[x, y] = (v & 0x80) != 0 || v >= grid.Levels.Length ? -1 : v;
			}
		return grid;
	}

	/// As text, for a component property: the levels on the first line, then one line of blocks per y ('.' none, 'A' + level).
	public string Write()
	{
		var sb = new System.Text.StringBuilder();
		sb.AppendLine( string.Join( " ", Levels.Select( x => x.ToString( "0.###", CultureInfo.InvariantCulture ) ) ) );
		for ( int y = 0; y < Cells; y++ )
		{
			for ( int x = 0; x < Cells; x++ ) sb.Append( Blocks[x, y] < 0 ? '.' : (char)('A' + Blocks[x, y]) );
			sb.Append( '\n' );
		}
		return sb.ToString();
	}

	public static WaterGrid Parse( string text )
	{
		var lines = (text ?? "").Split( '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		if ( lines.Length < Cells + 1 ) return null;
		var grid = new WaterGrid { Levels = lines[0].Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( x => float.Parse( x, CultureInfo.InvariantCulture ) ).ToArray() };
		for ( int y = 0; y < Cells; y++ )
			for ( int x = 0; x < Cells && x < lines[y + 1].Length; x++ )
				grid.Blocks[x, y] = lines[y + 1][x] == '.' ? -1 : lines[y + 1][x] - 'A';
		return grid;
	}

	/// The blocks for which <paramref name="take"/> holds, as rectangles (block coordinates,
	/// max exclusive): runs along x per row, merged with identical runs in the rows above.
	public static List<(int X0, int Y0, int X1, int Y1)> Rectangles( Func<int, int, bool> take )
	{
		var done = new List<(int, int, int, int)>();
		var open = new Dictionary<(int, int), int>(); // run (x0, x1) -> its first row
		for ( int y = 0; y <= Cells; y++ )
		{
			var runs = new List<(int, int)>();
			for ( int x = 0; y < Cells && x < Cells; )
			{
				if ( !take( x, y ) ) { x++; continue; }
				int start = x;
				while ( x < Cells && take( x, y ) ) x++;
				runs.Add( (start, x) );
			}

			foreach ( var run in open.Keys.ToList() )
			{
				if ( runs.Contains( run ) ) continue;
				done.Add( (run.Item1, open[run], run.Item2, y) );
				open.Remove( run );
			}
			foreach ( var run in runs ) open.TryAdd( run, y );
		}
		return done;
	}
}

/// A collision shape, in the model's space (metres).
public sealed record ColShape( ColShapeKind Kind, Vector3 A, Vector3 B, float Radius, List<Vector3> Vertices, List<int> Indices );

public enum ColShapeKind { Sphere, Box, Mesh }

/// GTA III's collision files (.col): back-to-back COLL entries, each named after the model it's
/// for: spheres, boxes and a triangle mesh.
public static class Col
{
	/// Every entry's model name and where its data starts, without reading the shapes.
	public static List<(string Name, int Offset)> List( ReadOnlySpan<byte> data )
	{
		var result = new List<(string, int)>();
		for ( int at = 0; at + 32 <= data.Length; )
		{
			if ( data[at] != 'C' || data[at + 1] != 'O' || data[at + 2] != 'L' ) break;
			int size = (int)Rw.U32( data, at + 4 );
			result.Add( (Rw.Text( data, at + 8, 22 ).ToLowerInvariant(), at) );
			if ( size <= 0 ) break;
			at += 8 + size;
		}
		return result;
	}

	/// What the entry at <paramref name="at"/> is made of: the first surface number its spheres, then
	/// its boxes, then its triangles give, other than 0 (the default).
	public static int Surface( ReadOnlySpan<byte> data, int at )
	{
		int end = Math.Min( data.Length, at + 8 + (int)Rw.U32( data, at + 4 ) );
		int o = at + 32 + 40;
		int First( ReadOnlySpan<byte> d, int count, int size, int surface, ref int o )
		{
			int found = 0;
			for ( int i = 0; i < count && found == 0 && o + (i + 1) * size <= end; i++ ) found = d[o + i * size + surface];
			o += count * size;
			return found;
		}

		int count = Rw.I32( data, o ); o += 4;
		int result = First( data, count, 20, 16, ref o );
		if ( result != 0 || o + 4 > end ) return result;
		o += 4 + Rw.I32( data, o ) * 24;
		count = Rw.I32( data, o ); o += 4;
		result = First( data, count, 28, 24, ref o );
		if ( result != 0 || o + 4 > end ) return result;
		o += 4 + Rw.I32( data, o ) * 12;
		if ( o + 4 > end ) return 0;
		count = Rw.I32( data, o ); o += 4;
		return First( data, count, 16, 12, ref o );
	}

	/// The shapes of the entry at <paramref name="at"/>.
	public static List<ColShape> Read( ReadOnlySpan<byte> data, int at )
	{
		var shapes = new List<ColShape>();
		int end = at + 8 + (int)Rw.U32( data, at + 4 );
		int o = at + 32 + 40; // header, then radius, centre, min, max

		int spheres = Rw.I32( data, o ); o += 4;
		for ( int i = 0; i < spheres; i++, o += 20 )
			shapes.Add( new ColShape( ColShapeKind.Sphere, Rw.V3( data, o + 4 ), default, Rw.F32( data, o ), null, null ) );

		int lines = Rw.I32( data, o ); o += 4 + lines * 24;

		int boxes = Rw.I32( data, o ); o += 4;
		for ( int i = 0; i < boxes; i++, o += 28 )
			shapes.Add( new ColShape( ColShapeKind.Box, Rw.V3( data, o ), Rw.V3( data, o + 12 ), 0, null, null ) );

		int vertices = Rw.I32( data, o ); o += 4;
		var points = new List<Vector3>( vertices );
		for ( int i = 0; i < vertices; i++, o += 12 ) points.Add( Rw.V3( data, o ) );

		int faces = Rw.I32( data, o ); o += 4;
		var indices = new List<int>( faces * 3 );
		for ( int i = 0; i < faces && o + 16 <= end; i++, o += 16 )
		{
			int a = Rw.I32( data, o ), b = Rw.I32( data, o + 4 ), c = Rw.I32( data, o + 8 );
			if ( a < 0 || b < 0 || c < 0 || a >= vertices || b >= vertices || c >= vertices ) continue;
			// Wound clockwise seen from the front: swapped, or the faces point inwards and things
			// fall through roads and floors from above.
			indices.Add( a ); indices.Add( c ); indices.Add( b );
		}

		if ( indices.Count >= 3 )
			shapes.Add( new ColShape( ColShapeKind.Mesh, default, default, 0, points, indices ) );

		return shapes;
	}
}
