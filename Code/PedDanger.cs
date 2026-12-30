using System;
using Sandbox;

namespace GTA3;

/// What frightens people from a distance: the GUN and EXPLOSION of data/ped.dat's threats.
enum Danger { Shot, Blast }

/// What someone does about a shot or an explosion they're near. Whether it's anything to them is ped.dat's; what
/// they do then goes by pedstats.dat: how easily they're frightened, whether they go to pieces near a gun, and how
/// far they run.
public sealed partial class Ped
{
	/// The game's: a shot this near is run from for longer, and this near has even the steady running, metres.
	const float ShotClose = 10f, ShotNear = 20f;

	/// An explosion this near is run from; further off they come to look, this close; metres.
	const float BlastNear = 20f, BlastSeen = 40f, BlastLook = 6f;

	/// A body's noticed this far off, and fled from this near; nobody goes to one whose killer's still this near it, metres.
	const float BodySeen = 20f, BodyNear = 5f, KillerNear = 10f;

	/// How many stop round a body, and for how long after somebody's died it's news, seconds.
	const int MostGawkers = 5;
	const float News = 25f;

	/// Nobody runs further than this, metres.
	const float FarEnough = 75f;
	bool cornered;

	(Danger What, Vector3 At, GameObject By, float When)? alarm;
	Vector3? watchedPlace;
	string going = "run";
	bool curious;
	float fledSince, diedAt;
	int gawkers;

	/// Whoever did them harm last.
	GameObject hurtBy;

	/// There's been a shot, or an explosion, within hearing.
	internal void Alarm( Danger what, Vector3 at, GameObject by )
	{
		if ( Dead || by == GameObject && by.IsValid() ) return;
		if ( doing == Doing.Flee )
		{
			// Off already: further.
			away = at;
			until = MathF.Max( until, Time.Now + Random.Shared.Float( 5f, 8f ) );
			return;
		}
		// It takes everyone a moment, and not the same one.
		alarm ??= (what, at, by, Time.Now + Random.Shared.Float( 0.08f, 0.45f ) + (at - WorldPosition).Length / Metre / 340f);
	}

	void UpdateAlarm()
	{
		if ( alarm is not { } a || Time.Now < a.When ) return;
		alarm = null;
		// Whoever's busy with something of their own carries on with it.
		if ( doing is not (Doing.Walk or Doing.Stand or Doing.Dodge) && !(doing == Doing.Go && curious) ) return;
		if ( a.What == Danger.Shot ) HearShot( a.At, a.By );
		else SeeBlast( a.At );
	}

	void HearShot( Vector3 at, GameObject by )
	{
		float distance = (at - WorldPosition).Length / Metre;
		// The police don't come running for a noise: it's stars that bring them.
		if ( Who.Police ) { LookRound( at ); return; }
		if ( Who.Gang >= 0 )
		{
			// Only if it's one of those they're at war with.
			if ( by.IsValid() && by.GetComponent<Ped>() is { } shooter && crowd.Data.Behaviour.Minds( Who.Type, shooter.Who.Type ) ) Fight( by );
			return;
		}
		if ( Stats.Steady && weapon.Gun && by.IsValid() ) { Fight( by ); return; }
		if ( Stats.Steady && distance > ShotNear )
		{
			// Walks off, the other way.
			var nodes = crowd.Data.Nodes;
			if ( doing == Doing.Walk && (nodes[to] * Metre - at).Length < (nodes[from] * Metre - at).Length ) NextNode( back: true );
			return;
		}
		Say( Random.Shared.Float() < 0.5f ? "panic" : "gunpanic", 0.7f );
		Flee( at, distance < ShotClose ? 10f : 5f );
	}

	void SeeBlast( Vector3 at )
	{
		float distance = (at - WorldPosition).Length / Metre;
		if ( Who.Police ) { LookRound( at ); return; }
		if ( distance < BlastNear ) { Say( "panic", 0.7f ); Flee( at, 2f ); return; }
		if ( Who.Gang >= 0 || distance > BlastSeen ) return;
		Approach( at, BlastLook + Random.Shared.Float( 0f, 3f ), "run", () => WatchPlace( at, Random.Shared.Float( 15f, 25f ) ) );
	}

	/// Frozen to the spot, hands over their head or in the air, before running for it.
	void Cower( GameObject by, float seconds )
	{
		Say( "gunpanic" );
		enemy = by;
		watched = null;
		doing = Doing.Surrender;
		until = Time.Now + seconds;
		if ( by.IsValid() ) WorldRotation = Rotation.LookAt( (by.WorldPosition - WorldPosition).WithZ( 0 ).Normal );
		// These two back away as they do it.
		bool room = !Feel( -WorldRotation.Forward, 1.9f * Metre ).Hit;
		Play( !room ? "duck" : Random.Shared.Float() < 0.6f ? "cower" : "hands_up" );
	}

	/// The end of something that moved them within the animation: they're where it left them.
	void Carry()
	{
		if ( playing is null || !model.Shifts.TryGetValue( playing, out var shift ) ) return;
		var by = WorldRotation * shift.End.WithZ( 0 );
		var next = WorldPosition + by * Room( by );
		if ( Ground( Scene, next + Vector3.Up * 24f ) is { } ground ) WorldPosition = ground;
	}

	/// Stops and looks about for where it came from.
	void LookRound( Vector3 at )
	{
		WatchPlace( at, 0f );
		Stand( Length( "look" ), "look", 0 );
	}

	void WatchPlace( Vector3 at, float seconds )
	{
		watched = null;
		watchedPlace = at;
		watchUntil = Time.Now + MathF.Max( seconds, 0.8f );
		Stand( seconds, "idle", 0 );
	}

	/// Goes up to a place, so many metres short of it, and does something there.
	void Approach( Vector3 at, float shortOf, string how, Action then )
	{
		var back = (WorldPosition - at).WithZ( 0 );
		if ( back.Length < shortOf * Metre ) { then(); return; }
		Go( at + back.Normal * shortOf * Metre, then );
		going = how;
		curious = true;
	}

	/// Somebody lying dead that they've come across: run from when they're all but on top of it, otherwise gone up to for a look, unless whoever did it is still there.
	bool SeeBody( Ped body, float distance )
	{
		if ( distance > BodySeen * Metre || Time.Now < watchUntil + 20f || Time.Now > body.diedAt + News || !crowd.Data.Behaviour.Minds( Who.Type, "DEADPEDS" ) || Who.Police || !CanSee( body.GameObject ) ) return false;
		bool near = distance < BodyNear * Metre;
		if ( !near && (body.gawkers >= MostGawkers || body.hurtBy.IsValid() && (body.hurtBy.WorldPosition - body.WorldPosition).Length < KillerNear * Metre) ) return false;
		watchUntil = Time.Now;
		Say( "shocked" );
		if ( near ) { Flee( body.WorldPosition, 5f ); return true; }
		body.gawkers++;
		Approach( body.WorldPosition, Random.Shared.Float( 1.5f, 2.6f ), "walk", () => { if ( body.IsValid() ) Watch( body.GameObject ); else Resume(); } );
		return true;
	}

	/// Whether they've run far enough: at least as far as their row of pedstats.dat says, and for a while.
	void EndFlight()
	{
		if ( !cornered && Time.Now < until && (WorldPosition - away).Length < FarEnough * Metre ) return;
		if ( !cornered && (WorldPosition - away).Length < (Stats.FleeDistance + 12f) * Metre && Time.Now < fledSince + 25f ) { until = Time.Now + 1.5f; return; }
		// Out of breath.
		if ( Random.Shared.Float() < 0.5f ) { Stand( Random.Shared.Float( 3f, 6f ), "tired", 0 ); return; }
		doing = Doing.Walk;
		Play( "walk", pace );
	}
}
