using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// Keeps the engine's blood marks from piling up. Every hit on somebody throws a splatter on what's behind them, and leaves a mark
/// on them, and those stay until there are more marks than the engine allows anywhere: a couple of hundred on one spot, each drawn
/// over the last, take a graphics card five times as long as the rest of the city. Past a number in any one place,
/// the ones that newer ones hide best go, so a big stain stays a big stain. Each computer sees to its own.
[Hide]
public sealed class BloodLimit : Component
{
	/// The most splatters in one place, and the most of the engine's marks on one person.
	const int MostHere = 20, MostOnThem = 10;

	/// How near each other they are in one place, as a share of how wide they are.
	const float Near = 0.35f;

	/// Seconds between looks, and until a new one has grown to its full size and can hide others.
	const float Every = 0.25f, Grown = 0.5f;

	sealed class Mark
	{
		public Decal Decal;
		public GameObject Object;
		public Ped On;
		public float Seen, Wide;
		/// Gone: taken away, though the engine has it until the frame's over.
		public bool Counted, Gone;
	}

	/// The oldest first.
	readonly List<Mark> marks = new();
	readonly HashSet<Decal> known = new();
	readonly List<Mark> together = new();
	TimeSince sinceLook;

	protected override void OnUpdate()
	{
		if ( sinceLook < Every || Application.IsDedicatedServer ) return;
		sinceLook = 0;

		foreach ( var decal in Scene.GetAllComponents<Decal>() )
			if ( !known.Contains( decal ) ) Look( decal );

		if ( known.Count > marks.Count * 2 + 200 ) known.RemoveWhere( d => !d.IsValid() );
		marks.RemoveAll( m => !m.Decal.IsValid() );
		for ( int i = 0; i < marks.Count; i++ )
		{
			var mark = marks[i];
			if ( mark.Counted || mark.Gone || Time.Now < mark.Seen + Grown ) continue;
			mark.Counted = true;
			Limit( mark, i );
		}
	}

	void Look( Decal decal )
	{
		known.Add( decal );
		if ( decal.Decals?.FirstOrDefault() is not { } image || image.ResourcePath is not { } path ) return;
		if ( path.Contains( "decals/blood/" ) )
			marks.Add( new Mark { Decal = decal, Object = decal.GameObject, Seen = Time.Now, Wide = image.Width * decal.Scale.Evaluate( 0f, 0f ) * decal.WorldScale.x } );
		// Our own, which go with their limbs, are limited where they're made.
		else if ( path.Contains( "impact/flesh/" ) && decal.GameObject.Name != "wound" && decal.GetComponentInParent<Ped>() is { } on )
			marks.Add( new Mark { Decal = decal, Object = decal.GameObject.Parent is { } parent && parent.Name.StartsWith( "flesh_bullet" ) ? parent : decal.GameObject, On = on, Seen = Time.Now } );
	}

	/// Takes some away where this one is, if there are too many.
	void Limit( Mark mark, int at )
	{
		var (place, facing) = (mark.Decal.WorldPosition, mark.Decal.WorldRotation.Forward);
		together.Clear();
		for ( int i = 0; i <= at; i++ )
		{
			var other = marks[i];
			if ( other.Gone || !other.Decal.IsValid() || other.On != mark.On ) continue;
			if ( mark.On is null && ((other.Decal.WorldPosition - place).Length > MathF.Min( mark.Wide, other.Wide ) * Near || other.Decal.WorldRotation.Forward.Dot( facing ) < 0.5f) ) continue;
			together.Add( other );
		}
		for ( int most = mark.On is null ? MostHere : MostOnThem; together.Count > most; )
		{
			int hidden = mark.On is null ? BestHidden() : 0;
			together[hidden].Gone = true;
			together[hidden].Object.Destroy();
			together.RemoveAt( hidden );
		}
	}

	/// The one with a newer one closest over it, for its size.
	int BestHidden()
	{
		int best = 0;
		float least = float.MaxValue;
		for ( int i = 0; i < together.Count - 1; i++ )
			for ( int j = i + 1; j < together.Count; j++ )
			{
				var (old, over) = (together[i], together[j]);
				float bare = ((old.Decal.WorldPosition - over.Decal.WorldPosition).Length + MathF.Max( old.Wide - over.Wide, 0f ) * 0.5f) / MathF.Max( old.Wide, 1f );
				if ( bare < least ) (least, best) = (bare, i);
			}
		return best;
	}
}
