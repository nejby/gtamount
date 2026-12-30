using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// Collision made for props whose own won't do once they can be knocked over and picked up. The game only needs its traffic
/// lights to stop a car, so theirs is the lower half of the pole and four balls: lying down, the arm and the lamps went into the
/// ground, and the balls held the rest off it. These follow what's seen, piece by piece. In the model's own metres.
static class PropShapes
{
	/// A straight piece from one end to the other, or a box from corner to corner (Thick 0).
	readonly record struct Piece( Vector3 From, Vector3 To, float Thick = 0f );

	static readonly Dictionary<string, Piece[]> known = new()
	{
		["trafficlight1"] = new Piece[]
		{
			// The foot, and the pole.
			new( new( 2.79f, -0.04f, -3.269f ), new( 3.13f, 0.34f, -2.7f ) ),
			new( new( 2.95f, 0.15f, -3.26f ), new( 2.95f, 0.15f, 3.95f ), 0.16f ),
			// The arm, which sags a little, and the brace under it.
			new( new( 2.95f, 0.16f, 3.71f ), new( -0.51f, 0.16f, 3.6f ), 0.12f ),
			new( new( -0.51f, 0.16f, 3.6f ), new( -3.97f, 0.15f, 3.71f ), 0.12f ),
			new( new( 2.95f, 0.15f, 1.06f ), new( 2.13f, 0.15f, 2.14f ), 0.1f ),
			new( new( 2.13f, 0.15f, 2.14f ), new( 0.03f, 0.15f, 3.17f ), 0.1f ),
			new( new( 0.03f, 0.15f, 3.17f ), new( -0.51f, 0.14f, 3.4f ), 0.1f ),
			// The lamps at its end, and the walk sign on its two bars.
			new( new( -3.92f, -0.64f, 2.24f ), new( -3.48f, 0.99f, 3.49f ) ),
			new( new( 2.57f, 0.65f, -0.64f ), new( 3.14f, 1.32f, -0.08f ) ),
			new( new( 2.98f, 0.14f, -0.54f ), new( 2.98f, 0.94f, -0.54f ), 0.12f ),
			new( new( 2.98f, 0.14f, -0.05f ), new( 2.98f, 0.94f, -0.05f ), 0.12f ),
		},
	};

	public static bool Has( string model ) => known.ContainsKey( model.ToLowerInvariant() );

	/// Adds a model's shape, if there's one for it here.
	public static bool Add( ModelBuilder builder, string model )
	{
		if ( !known.TryGetValue( model.ToLowerInvariant(), out var pieces ) ) return false;
		foreach ( var piece in pieces ) builder.AddCollisionHull( Corners( piece ).Select( p => p * DffModelLoader.Scale ).ToList() );
		return true;
	}

	static IEnumerable<Vector3> Corners( Piece piece )
	{
		var (from, to) = (piece.From, piece.To);
		if ( piece.Thick <= 0f )
		{
			for ( int i = 0; i < 8; i++ )
				yield return new Vector3( (i & 1) != 0 ? to.x : from.x, (i & 2) != 0 ? to.y : from.y, (i & 4) != 0 ? to.z : from.z );
			yield break;
		}
		var along = (to - from).Normal;
		var across = along.Cross( MathF.Abs( along.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
		var over = along.Cross( across );
		foreach ( var end in new[] { from, to } )
			for ( int i = 0; i < 4; i++ )
				yield return end + (across * ((i & 1) != 0 ? 0.5f : -0.5f) + over * ((i & 2) != 0 ? 0.5f : -0.5f)) * piece.Thick;
	}

	static readonly Dictionary<Model, Model> tops = new();

	/// How deep in the pavement they can stand, metres: the game puts them down by the middle of the arm, out over the road.
	const float Sunk = 0.33f;

	/// What such a shape has besides its pole, for one whose foot was in the ground (<see cref="StreetProps"/>).
	public static Model Top( Model model )
	{
		if ( tops.TryGetValue( model, out var hit ) && hit.IsValid() ) return hit;
		var hulls = model.Physics.Parts.SelectMany( p => p.Hulls ).ToArray();
		var pole = hulls.MaxBy( h => h.Bounds.Size.z ).Bounds;
		var builder = Model.Builder.WithName( $"{model.Name}_top" );
		foreach ( var hull in hulls )
		{
			if ( hull.Bounds.Size.z >= pole.Size.z ) continue;
			// Just what of the foot is above the pavement.
			float from = hull.Bounds.Mins.z < pole.Mins.z + DffModelLoader.Scale ? hull.Bounds.Mins.z + Sunk * DffModelLoader.Scale : float.MinValue;
			builder.AddCollisionHull( hull.GetPoints().Select( p => p.WithZ( MathF.Max( p.z, from ) ) ).ToList() );
		}
		return tops[model] = builder.Create();
	}

	/// About where its weight is, all of it being as thick: the middle of the pieces, by their length.
	public static Vector3 Middle( Model model )
	{
		var (sum, weight) = (Vector3.Zero, 0f);
		foreach ( var hull in model.Physics.Parts.SelectMany( p => p.Hulls ) )
		{
			float length = hull.Bounds.Size.Length;
			sum += hull.Bounds.Center * length;
			weight += length;
		}
		return sum / MathF.Max( weight, 0.001f );
	}
}
