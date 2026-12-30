using System;
using System.Collections.Generic;
using System.Linq;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace GTA3;

/// Stands the street's lamps, signs, bins and trees on the ground, as the game does whenever it loads the city: the map
/// files have many of them metres down through the road, or hovering a little above it.
static class Grounding
{
	/// The ones the game does it for.
	static readonly HashSet<string> Names = new()
	{
		"trafficlight1", "lamppost1", "lamppost2", "lamppost3", "doublestreetlght1", "bollardlight",
		"veg_tree1", "veg_tree3", "veg_treea1", "veg_treenew01", "veg_treenew05", "veg_treeb1", "veg_treenew10", "veg_treea3",
		"veg_treenew09", "veg_treenew08", "veg_treenew03", "veg_treenew16", "veg_treenew17", "veg_treenew06",
		"parkingmeter", "phonebooth1", "wastebin", "bin1", "postbox1", "newsstand1", "trafficcone", "dump1", "roadworkbarrier1",
		"bussign1", "noparkingsign1", "phonesign", "taxisign", "fish01", "fishstall02", "fishstall03", "fishstall04", "bagelstnd02",
		"fire_hydrant", "parktable1",
	};

	/// The ground is looked for from this far above where the map has them, metres.
	const float Above = 2f;

	/// Changes the placements, and returns how many of them there were. Any thread.
	public static int Stand( GTA3Mount host, List<(string File, List<Instance> Instances)> areas )
	{
		// They stand on what never moves, not on each other.
		var ground = new Dictionary<(int, int), List<(Instance Instance, int Model)>>();
		var (models, shapes) = (new Dictionary<string, int>(), new List<List<ColShape>>());
		var things = new List<(List<Instance> Of, int At, float Foot)>();
		static (int, int) Cell( float x, float y ) => ((int)MathF.Floor( x / 32f ), (int)MathF.Floor( y / 32f ));
		foreach ( var (_, instances) in areas )
			for ( int i = 0; i < instances.Count; i++ )
			{
				var instance = instances[i];
				if ( host.CollisionBounds( instance.Name ) is not { } bounds ) continue;
				if ( host.ObjectOf( instance.Name ) is not null )
				{
					if ( Names.Contains( instance.Name ) ) things.Add( (instances, i, bounds.Min.Z) );
					continue;
				}
				if ( !models.TryGetValue( instance.Name, out int model ) ) { models[instance.Name] = model = shapes.Count; shapes.Add( null ); }
				var middle = instance.Position + NVector3.Transform( bounds.Centre, Turn( instance ) );
				var (x0, y0) = Cell( middle.X - bounds.Radius, middle.Y - bounds.Radius );
				var (x1, y1) = Cell( middle.X + bounds.Radius, middle.Y + bounds.Radius );
				for ( int x = x0; x <= x1; x++ )
					for ( int y = y0; y <= y1; y++ )
					{
						if ( !ground.TryGetValue( (x, y), out var here ) ) ground[(x, y)] = here = new();
						here.Add( (instance, model) );
					}
			}

		// Only the collision that's needed is read, each model's once.
		var wanted = new HashSet<int>();
		foreach ( var thing in things )
			if ( ground.TryGetValue( Cell( thing.Of[thing.At].Position.X, thing.Of[thing.At].Position.Y ), out var here ) ) wanted.UnionWith( here.Select( h => h.Model ) );
		var names = models.Where( m => wanted.Contains( m.Value ) ).ToArray();
		Workers.For( names.Length, i => shapes[names[i].Value] = host.FindCollision( names[i].Key ) );

		var heights = new float?[things.Count];
		Workers.For( things.Count, i =>
		{
			var at = things[i].Of[things[i].At].Position;
			if ( !ground.TryGetValue( Cell( at.X, at.Y ), out var here ) ) return;
			var from = at with { Z = at.Z + Above };
			float nearest = float.MaxValue;
			foreach ( var (instance, model) in here )
			{
				var back = NQuaternion.Conjugate( Turn( instance ) );
				var (start, down) = (NVector3.Transform( from - instance.Position, back ), NVector3.Transform( -NVector3.UnitZ, back ));
				foreach ( var shape in shapes[model] ) nearest = MathF.Min( nearest, Reach( shape, start, down ) );
			}
			if ( nearest < float.MaxValue ) heights[i] = from.Z - nearest;
		} );

		int stood = 0;
		for ( int i = 0; i < things.Count; i++ )
		{
			if ( heights[i] is not { } height ) continue;
			var (of, at, foot) = things[i];
			of[at] = of[at] with { Position = of[at].Position with { Z = height - foot } };
			stood++;
		}
		return stood;
	}

	/// The map files have their turns the other way round.
	static NQuaternion Turn( in Instance i ) => new( -i.Rotation.X, -i.Rotation.Y, -i.Rotation.Z, i.Rotation.W );

	/// How far along a line a shape is, or float.MaxValue.
	static float Reach( ColShape shape, NVector3 from, NVector3 way )
	{
		float nearest = float.MaxValue;
		switch ( shape.Kind )
		{
			case ColShapeKind.Sphere:
				var off = from - shape.A;
				float b = NVector3.Dot( off, way ), under = b * b - off.LengthSquared() + shape.Radius * shape.Radius;
				if ( under >= 0f && -b - MathF.Sqrt( under ) is >= 0f and var t ) nearest = t;
				break;
			case ColShapeKind.Box:
				var (enter, leave) = (0f, float.MaxValue);
				for ( int axis = 0; axis < 3; axis++ )
				{
					var (f, w, min, max) = axis switch { 0 => (from.X, way.X, shape.A.X, shape.B.X), 1 => (from.Y, way.Y, shape.A.Y, shape.B.Y), _ => (from.Z, way.Z, shape.A.Z, shape.B.Z) };
					if ( min > max ) (min, max) = (max, min);
					if ( MathF.Abs( w ) < 1e-6f )
					{
						if ( f < min || f > max ) leave = -1f;
						continue;
					}
					var (one, two) = ((min - f) / w, (max - f) / w);
					enter = MathF.Max( enter, MathF.Min( one, two ) );
					leave = MathF.Min( leave, MathF.Max( one, two ) );
				}
				if ( enter <= leave && enter > 0f ) nearest = enter;
				break;
			case ColShapeKind.Mesh:
				for ( int i = 0; i + 2 < shape.Indices.Count; i += 3 )
				{
					var a = shape.Vertices[shape.Indices[i]];
					var (ab, ac) = (shape.Vertices[shape.Indices[i + 1]] - a, shape.Vertices[shape.Indices[i + 2]] - a);
					var p = NVector3.Cross( way, ac );
					float d = NVector3.Dot( ab, p );
					if ( MathF.Abs( d ) < 1e-9f ) continue;
					var s = from - a;
					float u = NVector3.Dot( s, p ) / d;
					if ( u < 0f || u > 1f ) continue;
					var q = NVector3.Cross( s, ab );
					float v = NVector3.Dot( way, q ) / d;
					if ( v < 0f || u + v > 1f ) continue;
					if ( NVector3.Dot( ac, q ) / d is >= 0f and var far && far < nearest ) nearest = far;
				}
				break;
		}
		return nearest;
	}
}
