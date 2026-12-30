using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace GTA3;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// RenderWare binary streams, as GTA III stores its models (.dff) and texture dictionaries
/// (.txd): nested chunks of a 12-byte header (type, size, library version) and their data.
static class Rw
{
	public const uint Struct = 0x01, String = 0x02, Extension = 0x03, Texture = 0x06, Material = 0x07,
		MaterialList = 0x08, FrameList = 0x0E, Geometry = 0x0F, Clump = 0x10, Atomic = 0x14,
		TextureNative = 0x15, TextureDictionary = 0x16, GeometryList = 0x1A, BinMesh = 0x50E, NodeName = 0x253F2FE;

	/// A chunk: its type, where its data starts and how long it is, and the RenderWare version (0x34003 style).
	public readonly record struct Chunk( uint Type, int Data, int Size, uint Version )
	{
		public int End => Data + Size;
	}

	public static Chunk Read( ReadOnlySpan<byte> data, int at )
	{
		if ( at < 0 || at + 12 > data.Length ) throw new InvalidDataException( "chunk header past the end" );
		var type = U32( data, at );
		var size = (int)U32( data, at + 4 );
		var library = U32( data, at + 8 );
		if ( size < 0 || at + 12 + size > data.Length ) size = Math.Max( 0, data.Length - at - 12 );
		return new Chunk( type, at + 12, size, UnpackVersion( library ) );
	}

	/// The chunks directly inside <paramref name="parent"/>.
	public static List<Chunk> Children( ReadOnlySpan<byte> data, Chunk parent )
	{
		var list = new List<Chunk>();
		for ( int at = parent.Data; at + 12 <= parent.End; )
		{
			var chunk = Read( data, at );
			list.Add( chunk );
			at = chunk.End;
		}
		return list;
	}

	/// Library ids from 3.1 on pack the version; older files store it plainly.
	static uint UnpackVersion( uint library ) =>
		(library & 0xFFFF0000) != 0 ? (((library >> 14) & 0x3FF00) + 0x30000) | ((library >> 16) & 0x3F) : library << 8;

	public static uint U32( ReadOnlySpan<byte> d, int at ) => BinaryPrimitives.ReadUInt32LittleEndian( d[at..] );
	public static int I32( ReadOnlySpan<byte> d, int at ) => BinaryPrimitives.ReadInt32LittleEndian( d[at..] );
	public static ushort U16( ReadOnlySpan<byte> d, int at ) => BinaryPrimitives.ReadUInt16LittleEndian( d[at..] );
	public static float F32( ReadOnlySpan<byte> d, int at ) => BinaryPrimitives.ReadSingleLittleEndian( d[at..] );
	public static Vector3 V3( ReadOnlySpan<byte> d, int at ) => new( F32( d, at ), F32( d, at + 4 ), F32( d, at + 8 ) );

	/// A zero-terminated ASCII string in a fixed field (or a String chunk's data).
	public static string Text( ReadOnlySpan<byte> d, int at, int length )
	{
		length = Math.Min( length, d.Length - at );
		if ( length <= 0 ) return "";
		var field = d.Slice( at, length );
		int end = field.IndexOf( (byte)0 );
		return Encoding.ASCII.GetString( end < 0 ? field : field[..end] ).Trim();
	}
}

/// One texture in a .txd: its pixels, decoded to RGBA8, largest level only (the GPU makes the mips).
/// <param name="SoftAlpha">Much of its alpha is in between see-through and solid (glass, dirt
/// decals): blended rather than cut out, or the glass vanishes and leaves a hole.</param>
public sealed record TxdTexture( string Name, string Mask, int Width, int Height, bool HasAlpha, byte[] Rgba, bool SoftAlpha = false );

/// GTA III's texture dictionaries: Direct3D 8 rasters (platform 8).
public static class Txd
{
	/// The names of the textures in a dictionary, without decoding them.
	public static List<string> Names( ReadOnlySpan<byte> data )
	{
		var names = new List<string>();
		foreach ( var native in Natives( data ) )
		{
			var s = Rw.Children( data, native ).Find( x => x.Type == Rw.Struct );
			if ( s.Size >= 40 ) names.Add( Rw.Text( data, s.Data + 8, 32 ).ToLowerInvariant() );
		}
		return names;
	}

	/// Decodes the texture called <paramref name="name"/>, or null if there's none.
	public static TxdTexture Decode( ReadOnlySpan<byte> data, string name )
	{
		foreach ( var native in Natives( data ) )
		{
			var s = Rw.Children( data, native ).Find( x => x.Type == Rw.Struct );
			if ( s.Size < 88 ) continue;
			if ( !Rw.Text( data, s.Data + 8, 32 ).Equals( name, StringComparison.OrdinalIgnoreCase ) ) continue;
			return DecodeNative( data.Slice( s.Data, s.Size ) );
		}
		return null;
	}

	static List<Rw.Chunk> Natives( ReadOnlySpan<byte> data )
	{
		var root = Rw.Read( data, 0 );
		if ( root.Type != Rw.TextureDictionary ) throw new InvalidDataException( "not a texture dictionary" );
		return Rw.Children( data, root ).FindAll( x => x.Type == Rw.TextureNative );
	}

	const uint Format1555 = 0x100, Format565 = 0x200, Format4444 = 0x300, FormatLum8 = 0x400, Format8888 = 0x500, Format888 = 0x600, Format555 = 0xA00;
	const uint Palette8 = 0x2000, Palette4 = 0x4000;

	static TxdTexture DecodeNative( ReadOnlySpan<byte> d )
	{
		uint platform = Rw.U32( d, 0 );
		if ( platform != 8 && platform != 9 ) throw new NotSupportedException( $"raster platform {platform}" );

		var name = Rw.Text( d, 8, 32 ).ToLowerInvariant();
		var mask = Rw.Text( d, 40, 32 ).ToLowerInvariant();
		uint format = Rw.U32( d, 72 );
		bool alphaFlag = Rw.U32( d, 76 ) != 0;
		int width = Rw.U16( d, 80 ), height = Rw.U16( d, 82 );
		int compression = d[87];
		int at = 88;

		// Direct3D 9 rasters (some patched files) name the format by FourCC instead.
		if ( platform == 9 )
		{
			uint fourCc = Rw.U32( d, 76 );
			compression = fourCc switch { 0x31545844 => 1, 0x33545844 => 3, 0x35545844 => 5, _ => 0 };
			alphaFlag = (d[87] & 1) != 0;
		}

		byte[] palette = null;
		bool four = false;
		if ( (format & Palette8) != 0 ) { palette = d.Slice( at, 1024 ).ToArray(); at += 1024; }
		else if ( (format & Palette4) != 0 )
		{
			// Sixteen colours, two dots to a byte; or, in the CD's files, room for thirty-two and a byte each.
			four = d[84] == 4;
			palette = d.Slice( at, four ? 64 : 128 ).ToArray();
			at += palette.Length;
		}

		int size = (int)Rw.U32( d, at );
		at += 4;
		var pixels = d.Slice( at, Math.Min( size, d.Length - at ) );
		var rgba = new byte[width * height * 4];
		bool hasAlpha = false;

		if ( compression != 0 )
		{
			Dxt.Decode( pixels, width, height, compression, rgba );
			hasAlpha = compression != 1 || alphaFlag;
		}
		else if ( palette is not null )
		{
			for ( int i = 0; i < width * height; i++ )
			{
				int index = four ? (pixels[i / 2] >> (i % 2 == 0 ? 0 : 4)) & 0xF : (i < pixels.Length ? pixels[i] : 0);
				if ( index * 4 >= palette.Length ) index = 0;
				rgba[i * 4] = palette[index * 4];
				rgba[i * 4 + 1] = palette[index * 4 + 1];
				rgba[i * 4 + 2] = palette[index * 4 + 2];
				rgba[i * 4 + 3] = palette[index * 4 + 3];
			}
			hasAlpha = (format & 0xF00) == Format8888 || (format & 0xF00) == Format1555;
		}
		else
		{
			var kind = format & 0xF00;
			int bytes = kind is Format8888 or Format888 ? 4 : kind == FormatLum8 ? 1 : 2;
			for ( int i = 0; i < width * height && (i + 1) * bytes <= pixels.Length; i++ )
			{
				var p = pixels.Slice( i * bytes );
				byte r, g, b, a = 255;
				switch ( kind )
				{
					case Format8888: b = p[0]; g = p[1]; r = p[2]; a = p[3]; break;
					case Format888: b = p[0]; g = p[1]; r = p[2]; break;
					case FormatLum8: r = g = b = p[0]; break;
					case Format565: { int v = p[0] | p[1] << 8; r = (byte)((v >> 11 & 31) * 255 / 31); g = (byte)((v >> 5 & 63) * 255 / 63); b = (byte)((v & 31) * 255 / 31); break; }
					case Format4444: { int v = p[0] | p[1] << 8; a = (byte)((v >> 12 & 15) * 17); r = (byte)((v >> 8 & 15) * 17); g = (byte)((v >> 4 & 15) * 17); b = (byte)((v & 15) * 17); break; }
					default: { int v = p[0] | p[1] << 8; a = kind == Format555 || (v & 0x8000) != 0 ? (byte)255 : (byte)0; r = (byte)((v >> 10 & 31) * 255 / 31); g = (byte)((v >> 5 & 31) * 255 / 31); b = (byte)((v & 31) * 255 / 31); break; }
				}
				rgba[i * 4] = r; rgba[i * 4 + 1] = g; rgba[i * 4 + 2] = b; rgba[i * 4 + 3] = a;
			}
			hasAlpha = kind is Format8888 or Format1555 or Format4444;
		}

		// Many textures are flagged as having alpha but are opaque throughout: treat those as opaque.
		if ( hasAlpha )
		{
			hasAlpha = false;
			for ( int i = 3; i < rgba.Length; i += 4 )
				if ( rgba[i] < 250 ) { hasAlpha = true; break; }
		}

		bool soft = false;
		if ( hasAlpha )
		{
			// Decals, graffiti, dirt and baked shadows have almost no solid pixels; glass, mesh and
			// shop doors are mostly in between with hardly any clear (or solid) area. Foliage, ivy
			// and fences are solid and clear with soft edges: those are cut out, so they sort and
			// cast shadows.
			int partial = 0, clear = 0, solid = 0;
			for ( int i = 3; i < rgba.Length; i += 4 )
			{
				if ( rgba[i] < 24 ) clear++;
				else if ( rgba[i] < 232 ) partial++;
				else solid++;
			}
			float total = MathF.Max( 1, partial + clear + solid );
			float p = partial / total, c = clear / total, o = solid / total;
			soft = p > 0.02f && (o < 0.05f || (p >= 0.35f && (c < 0.1f || o < 0.1f)));
		}

		return new TxdTexture( name, mask, width, height, hasAlpha, rgba, soft );
	}
}

/// DXT1/DXT3/DXT5 block decoding to RGBA8.
static class Dxt
{
	public static void Decode( ReadOnlySpan<byte> src, int width, int height, int type, byte[] dst )
	{
		int blockBytes = type == 1 ? 8 : 16;
		int bw = Math.Max( 1, (width + 3) / 4 ), bh = Math.Max( 1, (height + 3) / 4 );
		Span<byte> colours = stackalloc byte[16];
		Span<byte> alphas = stackalloc byte[16];

		for ( int by = 0; by < bh; by++ )
		for ( int bx = 0; bx < bw; bx++ )
		{
			int at = (by * bw + bx) * blockBytes;
			if ( at + blockBytes > src.Length ) return;
			var block = src.Slice( at, blockBytes );
			var colour = type == 1 ? block : block[8..];

			alphas.Fill( 255 );
			if ( type == 3 )
				for ( int i = 0; i < 16; i++ ) alphas[i] = (byte)(((block[i / 2] >> (i % 2 * 4)) & 0xF) * 17);
			else if ( type == 5 )
			{
				int a0 = block[0], a1 = block[1];
				ulong bits = 0;
				for ( int i = 0; i < 6; i++ ) bits |= (ulong)block[2 + i] << (8 * i);
				for ( int i = 0; i < 16; i++ )
				{
					int code = (int)(bits >> (3 * i) & 7);
					alphas[i] = (byte)(code == 0 ? a0 : code == 1 ? a1
						: a0 > a1 ? ((8 - code) * a0 + (code - 1) * a1) / 7
						: code == 6 ? 0 : code == 7 ? 255 : ((6 - code) * a0 + (code - 1) * a1) / 5);
				}
			}

			int c0 = colour[0] | colour[1] << 8, c1 = colour[2] | colour[3] << 8;
			Span<int> r = stackalloc int[4], g = stackalloc int[4], b = stackalloc int[4], a = stackalloc int[4];
			Unpack( c0, out r[0], out g[0], out b[0] );
			Unpack( c1, out r[1], out g[1], out b[1] );
			a[0] = a[1] = a[2] = a[3] = 255;
			if ( c0 > c1 || type != 1 )
			{
				r[2] = (2 * r[0] + r[1]) / 3; g[2] = (2 * g[0] + g[1]) / 3; b[2] = (2 * b[0] + b[1]) / 3;
				r[3] = (r[0] + 2 * r[1]) / 3; g[3] = (g[0] + 2 * g[1]) / 3; b[3] = (b[0] + 2 * b[1]) / 3;
			}
			else
			{
				r[2] = (r[0] + r[1]) / 2; g[2] = (g[0] + g[1]) / 2; b[2] = (b[0] + b[1]) / 2;
				r[3] = g[3] = b[3] = 0; a[3] = 0;
			}

			uint indices = (uint)(colour[4] | colour[5] << 8 | colour[6] << 16 | colour[7] << 24);
			for ( int i = 0; i < 16; i++ )
			{
				int x = bx * 4 + i % 4, y = by * 4 + i / 4;
				if ( x >= width || y >= height ) continue;
				int code = (int)(indices >> (2 * i) & 3);
				int o = (y * width + x) * 4;
				dst[o] = (byte)r[code]; dst[o + 1] = (byte)g[code]; dst[o + 2] = (byte)b[code];
				dst[o + 3] = type == 1 ? (byte)a[code] : alphas[i];
			}
		}
	}

	static void Unpack( int c, out int r, out int g, out int b )
	{
		r = (c >> 11 & 31) * 255 / 31;
		g = (c >> 5 & 63) * 255 / 63;
		b = (c & 31) * 255 / 31;
	}
}

/// A material: its colour, and its texture's name and alpha mask's, if textured.
public sealed record DffMaterial( Rgba Colour, string Texture, string Mask );

/// One drawable piece of a model, in the model's space.
public sealed class DffMesh
{
	public string FrameName;
	public Vector3[] Positions;
	public Vector3[] Normals;
	public Vector2[] Uvs;
	public Rgba[] Colours;
	/// Triangles as index triples, and each triangle's material.
	public int[] Indices;
	public int[] TriangleMaterials;
	public List<DffMaterial> Materials = new();
}

public readonly record struct Rgba( byte R, byte G, byte B, byte A )
{
	public static readonly Rgba White = new( 255, 255, 255, 255 );
}

/// GTA III's models: RenderWare clumps of frames, geometries and atomics (a geometry on a frame).
public static class Dff
{
	/// The model's pieces, moved into the model's space by their frames. Where a model holds
	/// several detail levels (atomics named _l0, _l1, ...), only the most detailed is kept, and
	/// vehicles' damaged and low-detail parts (_dam, _vlo, _lo) are left out.
	/// <param name="useFrames">Place each piece by its frame. False for map objects: the game gives
	/// those a new frame and ignores the file's (the El's track pieces sit on turned ones).</param>
	/// <param name="damaged">Keep vehicles' damaged parts too.</param>
	public static List<DffMesh> Read( ReadOnlySpan<byte> data, bool useFrames = true, bool damaged = false )
	{
		var clump = Rw.Read( data, 0 );
		if ( clump.Type != Rw.Clump ) throw new InvalidDataException( "not a clump" );

		var children = Rw.Children( data, clump );
		var frames = ReadFrames( data, children.Find( x => x.Type == Rw.FrameList ) );
		var geometryList = children.Find( x => x.Type == Rw.GeometryList );
		var geometries = new List<DffMesh>();
		foreach ( var g in Rw.Children( data, geometryList ) )
			if ( g.Type == Rw.Geometry ) geometries.Add( ReadGeometry( data, g ) );

		var result = new List<DffMesh>();
		var atomics = new List<(int Frame, int Geometry)>();
		foreach ( var a in children )
		{
			if ( a.Type != Rw.Atomic ) continue;
			var s = Rw.Children( data, a ).Find( x => x.Type == Rw.Struct );
			if ( s.Size < 8 ) continue;
			atomics.Add( ((int)Rw.U32( data, s.Data ), (int)Rw.U32( data, s.Data + 4 )) );
		}

		// Old files have no atomics' geometry index list; one geometry per atomic in order.
		int LevelOf( string name )
		{
			int u = name.LastIndexOf( "_l", StringComparison.OrdinalIgnoreCase );
			return u >= 0 && u + 3 == name.Length && char.IsDigit( name[^1] ) ? name[^1] - '0' : -1;
		}

		var names = atomics.Select( x => x.Frame >= 0 && x.Frame < frames.Count ? frames[x.Frame].Name : "" ).ToList();
		var levels = names.Select( LevelOf ).Where( x => x >= 0 ).ToList();
		int best = levels.Count > 0 ? levels.Min() : -1;

		for ( int i = 0; i < atomics.Count; i++ )
		{
			var (frame, geometry) = atomics[i];
			if ( geometry < 0 || geometry >= geometries.Count ) continue;
			var name = names[i].ToLowerInvariant();
			if ( !damaged && (name.EndsWith( "_dam" ) || name.EndsWith( "_dama" )) || name.EndsWith( "_vlo" ) || name.EndsWith( "_lo" ) ) continue;
			if ( best >= 0 && LevelOf( name ) is var level && level >= 0 && level != best ) continue;

			var source = geometries[geometry];
			var world = useFrames && frame >= 0 && frame < frames.Count ? World( frames, frame ) : Matrix4x4.Identity;
			var mesh = new DffMesh
			{
				FrameName = names[i],
				Positions = source.Positions.Select( p => Vector3.Transform( p, world ) ).ToArray(),
				Normals = source.Normals?.Select( n => Vector3.Normalize( Vector3.TransformNormal( n, world ) ) ).ToArray(),
				Uvs = source.Uvs,
				Colours = source.Colours,
				Indices = source.Indices,
				TriangleMaterials = source.TriangleMaterials,
				Materials = source.Materials,
			};
			result.Add( mesh );
		}

		return result;
	}

	/// Where each named frame is in the model's space, by lower-case name: a car's wheel and seat dummies.
	public static Dictionary<string, Vector3> FramePositions( ReadOnlySpan<byte> data )
	{
		var clump = Rw.Read( data, 0 );
		var frames = ReadFrames( data, Rw.Children( data, clump ).Find( x => x.Type == Rw.FrameList ) );
		var result = new Dictionary<string, Vector3>();
		for ( int i = 0; i < frames.Count; i++ )
			if ( !string.IsNullOrEmpty( frames[i].Name ) )
				result.TryAdd( frames[i].Name.ToLowerInvariant(), World( frames, i ).Translation );
		return result;
	}

	/// The model's named frames below its root, parents first: a ped's bones. Parent is an index into the list, -1 for the root.
	public static List<(string Name, int Parent, Matrix4x4 Local)> Skeleton( ReadOnlySpan<byte> data )
	{
		var clump = Rw.Read( data, 0 );
		var frames = ReadFrames( data, Rw.Children( data, clump ).Find( x => x.Type == Rw.FrameList ) );
		var result = new List<(string, int, Matrix4x4)>();
		var place = new Dictionary<int, int>();
		for ( int i = 0; i < frames.Count; i++ )
		{
			if ( frames[i].Parent < 0 ) continue;
			place[i] = result.Count;
			result.Add( (string.IsNullOrEmpty( frames[i].Name ) ? $"bone_{i}" : frames[i].Name, place.GetValueOrDefault( frames[i].Parent, -1 ), frames[i].Local) );
		}
		return result;
	}

	sealed record Frame( Matrix4x4 Local, int Parent, string Name );

	static List<Frame> ReadFrames( ReadOnlySpan<byte> data, Rw.Chunk list )
	{
		var frames = new List<Frame>();
		if ( list.Size == 0 ) return frames;

		var children = Rw.Children( data, list );
		var s = children.Find( x => x.Type == Rw.Struct );
		int count = (int)Rw.U32( data, s.Data );
		var names = new string[count];

		// Each frame's extension (in order after the struct) may name it.
		int e = 0;
		foreach ( var ext in children )
		{
			if ( ext.Type != Rw.Extension ) continue;
			if ( e < count )
			{
				var node = Rw.Children( data, ext ).Find( x => x.Type == Rw.NodeName );
				if ( node.Size > 0 ) names[e] = System.Text.Encoding.ASCII.GetString( data.Slice( node.Data, node.Size ) ).TrimEnd( '\0' );
			}
			e++;
		}

		for ( int i = 0; i < count; i++ )
		{
			int at = s.Data + 4 + i * 56;
			var right = Rw.V3( data, at );
			var up = Rw.V3( data, at + 12 );
			var forward = Rw.V3( data, at + 24 );
			var position = Rw.V3( data, at + 36 );
			int parent = Rw.I32( data, at + 48 );
			var local = new Matrix4x4(
				right.X, right.Y, right.Z, 0,
				up.X, up.Y, up.Z, 0,
				forward.X, forward.Y, forward.Z, 0,
				position.X, position.Y, position.Z, 1 );
			frames.Add( new Frame( local, parent, names[i] ?? "" ) );
		}

		return frames;
	}

	/// A frame's transform into the model's space (its root frame's).
	static Matrix4x4 World( List<Frame> frames, int index )
	{
		var m = Matrix4x4.Identity;
		for ( int depth = 0; index >= 0 && index < frames.Count && depth < 32; depth++ )
		{
			// The root frame places the whole model in the world: leave it out.
			if ( frames[index].Parent < 0 ) break;
			m *= frames[index].Local;
			index = frames[index].Parent;
		}
		return m;
	}

	const uint FlagTriStrip = 1, FlagPositions = 2, FlagTextured = 4, FlagPrelit = 8, FlagNormals = 16, FlagTextured2 = 0x80;

	static DffMesh ReadGeometry( ReadOnlySpan<byte> data, Rw.Chunk geometry )
	{
		var children = Rw.Children( data, geometry );
		var s = children.Find( x => x.Type == Rw.Struct );
		int at = s.Data;
		uint flags = Rw.U32( data, at );
		int sets = (int)(flags >> 16 & 0xFF);
		if ( sets == 0 ) sets = (flags & FlagTextured2) != 0 ? 2 : (flags & FlagTextured) != 0 ? 1 : 0;
		int triangles = Rw.I32( data, at + 4 );
		int vertices = Rw.I32( data, at + 8 );
		at += 16;
		if ( s.Version < 0x34000 ) at += 12; // surface properties

		var mesh = new DffMesh();
		if ( (flags & FlagPrelit) != 0 )
		{
			mesh.Colours = new Rgba[vertices];
			for ( int i = 0; i < vertices; i++ )
				mesh.Colours[i] = new Rgba( data[at + i * 4], data[at + i * 4 + 1], data[at + i * 4 + 2], data[at + i * 4 + 3] );
			at += vertices * 4;
		}

		mesh.Uvs = new Vector2[vertices];
		for ( int set = 0; set < sets; set++ )
		{
			if ( set == 0 )
				for ( int i = 0; i < vertices; i++ )
					mesh.Uvs[i] = new Vector2( Rw.F32( data, at + i * 8 ), Rw.F32( data, at + i * 8 + 4 ) );
			at += vertices * 8;
		}

		// Triangles: (b, a, material, c).
		var indices = new List<int>( triangles * 3 );
		var materials = new List<int>( triangles );
		for ( int i = 0; i < triangles; i++ )
		{
			int t = at + i * 8;
			indices.Add( Rw.U16( data, t + 2 ) );
			indices.Add( Rw.U16( data, t ) );
			indices.Add( Rw.U16( data, t + 6 ) );
			materials.Add( Rw.U16( data, t + 4 ) );
		}
		at += triangles * 8;

		// The first morph target: bounding sphere, then positions and normals if present.
		at += 16;
		bool hasPositions = Rw.U32( data, at ) != 0;
		bool hasNormals = Rw.U32( data, at + 4 ) != 0;
		at += 8;
		mesh.Positions = new Vector3[vertices];
		if ( hasPositions )
		{
			for ( int i = 0; i < vertices; i++ ) mesh.Positions[i] = Rw.V3( data, at + i * 12 );
			at += vertices * 12;
		}
		if ( hasNormals )
		{
			mesh.Normals = new Vector3[vertices];
			for ( int i = 0; i < vertices; i++ ) mesh.Normals[i] = Rw.V3( data, at + i * 12 );
		}

		// Materials: the list's struct names, per slot, a material index (-1: the next new one).
		var list = children.Find( x => x.Type == Rw.MaterialList );
		if ( list.Size > 0 )
		{
			var listChildren = Rw.Children( data, list );
			var ls = listChildren.Find( x => x.Type == Rw.Struct );
			int count = (int)Rw.U32( data, ls.Data );
			var unique = new List<DffMaterial>();
			foreach ( var m in listChildren )
				if ( m.Type == Rw.Material ) unique.Add( ReadMaterial( data, m ) );
			int next = 0;
			for ( int i = 0; i < count; i++ )
			{
				int index = Rw.I32( data, ls.Data + 4 + i * 4 );
				mesh.Materials.Add( index < 0 ? (next < unique.Count ? unique[next++] : new DffMaterial( Rgba.White, null, null ))
					: index < mesh.Materials.Count ? mesh.Materials[index] : new DffMaterial( Rgba.White, null, null ) );
			}
		}

		// No triangle list (tri-stripped files): the bin mesh extension has them per material.
		if ( triangles == 0 )
		{
			var ext = children.Find( x => x.Type == Rw.Extension );
			var bin = ext.Size > 0 ? Rw.Children( data, ext ).Find( x => x.Type == Rw.BinMesh ) : default;
			if ( bin.Size > 0 ) ReadBinMesh( data, bin, indices, materials );
		}

		mesh.Indices = indices.ToArray();
		mesh.TriangleMaterials = materials.ToArray();
		return mesh;
	}

	static void ReadBinMesh( ReadOnlySpan<byte> data, Rw.Chunk bin, List<int> indices, List<int> materials )
	{
		int at = bin.Data;
		bool strip = (Rw.U32( data, at ) & 1) != 0;
		int meshes = (int)Rw.U32( data, at + 4 );
		at += 12;
		for ( int m = 0; m < meshes; m++ )
		{
			int count = (int)Rw.U32( data, at );
			int material = (int)Rw.U32( data, at + 4 );
			at += 8;
			var list = new int[count];
			for ( int i = 0; i < count; i++ ) list[i] = (int)Rw.U32( data, at + i * 4 );
			at += count * 4;

			if ( !strip )
			{
				for ( int i = 0; i + 2 < count; i += 3 ) { indices.Add( list[i] ); indices.Add( list[i + 1] ); indices.Add( list[i + 2] ); materials.Add( material ); }
				continue;
			}

			for ( int i = 0; i + 2 < count; i++ )
			{
				int a = list[i], b = list[i + 1], c = list[i + 2];
				if ( a == b || b == c || a == c ) continue;
				if ( i % 2 == 0 ) { indices.Add( a ); indices.Add( b ); indices.Add( c ); }
				else { indices.Add( b ); indices.Add( a ); indices.Add( c ); }
				materials.Add( material );
			}
		}
	}

	static DffMaterial ReadMaterial( ReadOnlySpan<byte> data, Rw.Chunk material )
	{
		var children = Rw.Children( data, material );
		var s = children.Find( x => x.Type == Rw.Struct );
		var colour = new Rgba( data[s.Data + 4], data[s.Data + 5], data[s.Data + 6], data[s.Data + 7] );
		bool textured = Rw.U32( data, s.Data + 12 ) != 0;

		string texture = null, mask = null;
		var tex = children.Find( x => x.Type == Rw.Texture );
		if ( textured && tex.Size > 0 )
		{
			var strings = Rw.Children( data, tex ).FindAll( x => x.Type == Rw.String );
			if ( strings.Count > 0 ) texture = Rw.Text( data, strings[0].Data, strings[0].Size ).ToLowerInvariant();
			if ( strings.Count > 1 ) mask = Rw.Text( data, strings[1].Data, strings[1].Size ).ToLowerInvariant();
		}

		return new DffMaterial( colour, string.IsNullOrEmpty( texture ) ? null : texture, string.IsNullOrEmpty( mask ) ? null : mask );
	}
}
