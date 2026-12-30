using System;
using System.Collections.Generic;
using System.Linq;
using NVector3 = System.Numerics.Vector3;

namespace GTA3;

/// Graffiti. In the models it's sheets of its own that stand up to 20 cm off their walls, so that the game's coarse depth
/// didn't let the wall through; seen from the side they hang in the air. Here each is brought up to its wall.
static class Graffiti
{
	/// How far off the wall it stays, and how far off it's looked for. Metres.
	const float Gap = 0.02f, Reach = 0.35f;

	/// One sheet: the triangles that touch.
	sealed record Sheet( DffMesh Mesh, HashSet<int> Points, List<int> Triangles );

	static bool Is( string texture ) => texture is not null && (texture.StartsWith( "tag_gaz", StringComparison.OrdinalIgnoreCase ) || texture.StartsWith( "graffiti", StringComparison.OrdinalIgnoreCase ));

	/// In the model's own space, any thread.
	public static void Attach( List<DffMesh> meshes )
	{
		if ( !meshes.Any( m => m.Materials.Any( x => Is( x.Texture ) ) ) ) return;

		var walls = new List<(NVector3 A, NVector3 B, NVector3 C, NVector3 Normal)>();
		var sheets = new List<Sheet>();
		foreach ( var mesh in meshes )
		{
			var others = new HashSet<int>();
			var pieces = new List<Sheet>();
			for ( int t = 0; t < mesh.Indices.Length / 3; t++ )
			{
				int m = t < mesh.TriangleMaterials.Length ? mesh.TriangleMaterials[t] : -1;
				var corners = new[] { mesh.Indices[t * 3], mesh.Indices[t * 3 + 1], mesh.Indices[t * 3 + 2] };
				if ( m < 0 || m >= mesh.Materials.Count || !Is( mesh.Materials[m].Texture ) )
				{
					others.UnionWith( corners );
					Add( walls, mesh, t );
					continue;
				}
				var touching = pieces.Where( p => p.Points.Any( i => corners.Any( c => (mesh.Positions[i] - mesh.Positions[c]).Length() < 0.01f ) ) ).ToList();
				var sheet = new Sheet( mesh, new HashSet<int>( corners ), new List<int> { t } );
				foreach ( var p in touching ) { sheet.Points.UnionWith( p.Points ); sheet.Triangles.AddRange( p.Triangles ); pieces.Remove( p ); }
				pieces.Add( sheet );
			}
			sheets.AddRange( pieces.Where( p => !p.Points.Overlaps( others ) ) );
		}

		// The nearest first: one painted over another stays over it.
		foreach ( var (sheet, _) in sheets.Select( s => (s, Off( s, walls ).Distance) ).OrderBy( x => x.Distance ).ToList() )
		{
			var (distance, normal) = Off( sheet, walls );
			if ( distance is > Gap and < Reach )
				foreach ( int i in sheet.Points ) sheet.Mesh.Positions[i] -= normal * (distance - Gap);
			foreach ( int t in sheet.Triangles ) Add( walls, sheet.Mesh, t );
		}
	}

	static void Add( List<(NVector3, NVector3, NVector3, NVector3)> walls, DffMesh mesh, int t )
	{
		if ( Side( mesh, t ) is not { } side ) return;
		walls.Add( side );
	}

	static (NVector3 A, NVector3 B, NVector3 C, NVector3 Normal)? Side( DffMesh mesh, int t )
	{
		NVector3 a = mesh.Positions[mesh.Indices[t * 3]], b = mesh.Positions[mesh.Indices[t * 3 + 1]], c = mesh.Positions[mesh.Indices[t * 3 + 2]];
		var normal = NVector3.Cross( b - a, c - a );
		return normal.Length() < 1e-7f ? null : (a, b, c, NVector3.Normalize( normal ));
	}

	/// The least it stands off what's behind it, and which way it faces.
	static (float Distance, NVector3 Normal) Off( Sheet sheet, List<(NVector3 A, NVector3 B, NVector3 C, NVector3 Normal)> walls )
	{
		float least = float.MaxValue;
		var facing = NVector3.Zero;
		var sides = sheet.Triangles.Select( t => Side( sheet.Mesh, t ) ).OfType<(NVector3 A, NVector3 B, NVector3 C, NVector3 Normal)>().ToList();
		foreach ( var side in sides ) facing += side.Normal;
		// Round a corner there's no one way to move it.
		if ( facing.Length() < 0.01f ) return (least, facing);
		facing = NVector3.Normalize( facing );
		if ( sides.Any( s => NVector3.Dot( s.Normal, facing ) < 0.9f ) ) return (least, facing);

		foreach ( var (a, b, c, _) in sides )
		{
			var middle = (a + b + c) / 3f;
			foreach ( var at in new[] { a, b, c, (a + b) / 2f, (b + c) / 2f, (c + a) / 2f, middle }.Select( p => NVector3.Lerp( p, middle, 0.05f ) ) )
				foreach ( var wall in walls )
				{
					float towards = NVector3.Dot( facing, wall.Normal );
					if ( MathF.Abs( towards ) < 0.9f ) continue;
					float off = NVector3.Dot( at - wall.A, wall.Normal ) / towards;
					if ( off > 0f && off < least && Within( at - facing * off, wall ) ) least = off;
				}
		}
		return (least, facing);
	}

	static bool Within( NVector3 p, (NVector3 A, NVector3 B, NVector3 C, NVector3 Normal) wall )
	{
		bool Inside( NVector3 from, NVector3 to ) => NVector3.Dot( NVector3.Cross( to - from, p - from ), wall.Normal ) >= -1e-4f;
		return Inside( wall.A, wall.B ) && Inside( wall.B, wall.C ) && Inside( wall.C, wall.A );
	}
}
