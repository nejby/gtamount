using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// Someone on the streets. Follows the pavement from node to node, stops for whoever's in the way, now and
/// then stands about. What they do about trouble is the game's: from their row of pedstats.dat they run from it
/// or stand up to it, with what their kind carries; gangs and the police stand by their own. Can be knocked down
/// or killed.
[Hide]
public sealed partial class Ped : Component, Component.IDamageable
{
	public const string Tag = "gta3ped";
	const float Metre = DffModelLoader.Scale;

	/// Hit faster than this, nobody gets up, inches a second (about 45 km/h).
	const float DeadlySpeed = 500f;

	/// What fistfite.dat's blows, 1 to 3, come to out of a person's 100 health.
	const float BlowScale = 5f;

	enum Doing { Walk, Stand, Flee, Dodge, Thrown, Down, Rise, Dead, Fight, Surrender, Tend, Go, Hose, Exit, Enter, Dive }

	MapPeds crowd;
	PedModelLoader model;
	SkinnedModelRenderer renderer;
	CapsuleCollider collider;
	Doing doing;
	string playing;
	int from, to, voice;
	float side, pace = 1f, until, blocked, health = 100f;
	Vector3 velocity, away;
	bool onFront;
	float unaware;

	// A fight.
	GameObject enemy, watched;
	PedWeapon weapon = PedWeapon.Fists;
	GameObject gun;
	float fightUntil, busyUntil, landsAt = -1f, firesAt = -1f, firedAt, blow, nextAttack, steer, lostFor, watchUntil;
	float firingUntil;
	bool firing;
	int clip;
	bool sees;
	float byDoor;

	/// Behind a roadblock: stays there, and shoots from there.
	internal bool Guarding { get; set; }

	/// Came in the back of a car.
	internal bool InBack { get; set; }

	// An errand: somebody to see to.
	Ped patient;
	CarBody fire;
	Vector3 errand;
	Action arrived;

	SoundHandle speech;
	float nextWord, talksUntil;

	// What the other players see of them. The host decides everything; the rest is only shown.

	/// Who they are (male02).
	[Sync( SyncFlags.FromHost )] public string Kind { get; private set; }

	/// What they're doing: which of their animations, its rate, whether they can be walked into, and a count of them so that the same one starts again.
	[Sync( SyncFlags.FromHost ), Change( nameof( PoseTold ) )] public int Pose { get; private set; } = -1;

	/// The model of what's in their hand.
	[Sync( SyncFlags.FromHost ), Change( nameof( HeldTold ) )] public string Held { get; private set; } = "";

	/// Shot in the head, which has come off.
	[Sync( SyncFlags.FromHost ), Change( nameof( HeadTold ) )] public bool Headless { get; private set; }

	string[] uses;
	int count;

	internal PedDefinition Who { get; private set; }
	internal PedStats Stats { get; private set; } = PedStats.Ordinary;

	public bool OnFeet => doing is Doing.Walk or Doing.Stand or Doing.Flee or Doing.Dodge or Doing.Fight or Doing.Surrender or Doing.Go or Doing.Tend or Doing.Hose;
	public bool Finished => doing == Doing.Dead && Time.Now > until;
	public bool Dead => doing == Doing.Dead;
	public bool Fighting => doing == Doing.Fight || enemy.IsValid() && doing is Doing.Down or Doing.Rise;

	/// Taken up with somebody, so not to be sent away.
	public bool Busy => Fighting || doing is Doing.Tend or Doing.Go or Doing.Hose or Doing.Exit or Doing.Enter;
	public float Health => health;

	/// Somebody's on their way to this body.
	internal bool Attended { get; set; }
	internal GameObject Enemy => enemy;

	/// For testing: "male02 Walk walk".
	public override string ToString() => $"{GameObject?.Name} {doing} {playing} health {health:0}{(enemy.IsValid() ? $" against {enemy.Name} with {weapon.Name}, {(enemy.WorldPosition - WorldPosition).Length / Metre:0} m, {(sees ? "seen" : "unseen")}" : "")}";

	internal void Start( MapPeds crowd, PedModelLoader model, int from, int to )
	{
		this.crowd = crowd;
		this.model = model;
		Kind = model.Ped.Name;
		uses = Uses( model.Ped );
		this.from = from;
		this.to = to;
		Who = model.Ped;
		Stats = crowd.Data.Behaviour.StatsOf( Who );
		weapon = crowd.Data.Behaviour.Arm( Who );
		clip = weapon.Clip;
		// Armour, for those who've come for a fight.
		health += Who.Name switch { "swat" => 50f, "fbi" or "army" => 100f, _ => 0f };
		voice = Random.Shared.Next( 60 );
		nextWord = Time.Now + Random.Shared.Float( 3f, 25f );
		side = Random.Shared.Float( -0.8f, 0.8f ) * Metre;
		pace = Random.Shared.Float( 0.92f, 1.08f );

		renderer = GameObject.Components.Create<SkinnedModelRenderer>();
		renderer.UseAnimGraph = false;
		renderer.Model = Model.Load( model.Path );
		collider = GameObject.Components.Create<CapsuleCollider>();
		collider.Radius = 10f;
		collider.Start = Vector3.Up * 12f;
		collider.End = Vector3.Up * 60f;
		collider.Surface = Flesh;

		var ahead = (Target() - WorldPosition).WithZ( 0 );
		if ( ahead.Length > 1f ) WorldRotation = Rotation.LookAt( ahead );
		Play( "walk" );
	}

	protected override void OnDestroy() => gun?.Destroy();

	/// The ground at or a little under a place, or null.
	internal static Vector3? Ground( Scene scene, Vector3 at )
	{
		var hit = scene.Trace.Ray( at + Vector3.Up * 6f, at + Vector3.Down * 120f ).WithoutTags( "player", "trigger", "water", "debris", Tag ).IgnoreDynamic().Run();
		return hit.Hit && !hit.StartedSolid && hit.Normal.z > 0.5f ? hit.HitPosition : null;
	}

	/// What they're made of: without it, shots leave holes in them as in concrete.
	static Surface Flesh => Surface.FindByName( "flesh" );

	/// Their animations' names, in the same order on every computer.
	static string[] Uses( PedDefinition who ) => who.Animations().Select( a => a.Use ).Distinct().ToArray();

	protected override void OnStart()
	{
		// The host's are set up as they're made.
		if ( model is not null || GTA3Mount.Current?.PedModel( Kind ) is not { } mine ) return;
		model = mine;
		Who = model.Ped;
		uses = Uses( Who );
		renderer = GetComponent<SkinnedModelRenderer>();
		collider = GetComponent<CapsuleCollider>( true );
		if ( collider.IsValid() ) collider.Surface = Flesh;
		if ( renderer.IsValid() && renderer.Model is null ) renderer.Model = Model.Load( model.Path );
		Show( Pose, first: true );
		HeldTold( "", Held );
		if ( Headless ) renderer.SetBodyGroup( PedModelLoader.HeadGroup, 1 );
	}

	void Play( string name, float rate = 1f, bool again = false )
	{
		if ( playing != name || again ) count++;
		int solid = collider.IsValid() && collider.Enabled ? 1 : 0;
		playing = name;
		playedAt = Time.Now;
		Pose = Math.Max( 0, Array.IndexOf( uses, name ) ) | solid << 7 | Math.Clamp( (int)(rate * 100f), 0, 255 ) << 8 | (count & 0x7fff) << 16;
	}

	void PoseTold( int was, int now ) => Show( now, was < 0 );

	int shown = -1;

	void Show( int pose, bool first = false )
	{
		if ( pose < 0 || uses is null || !renderer.IsValid() ) return;
		renderer.PlaybackRate = (pose >> 8 & 255) / 100f;
		if ( !Networking.IsHost && collider.IsValid() ) collider.Enabled = (pose >> 7 & 1) != 0;
		string name = uses[Math.Min( pose & 127, uses.Length - 1 )];
		if ( shown >= 0 && shown >> 16 == pose >> 16 ) return;
		shown = pose;
		bool loops = model.Loops.Contains( name ) || !model.Lengths.ContainsKey( name ) && Who.Animations().First( a => a.Use == name ).Loops;
		renderer.Sequence.Name = name;
		// The renderer loops everything unless told: falls and blows play once and hold the last frame.
		renderer.Sequence.Looping = loops;
		// Someone who comes along later finds the dead lying, not falling.
		renderer.Sequence.Time = first && !loops && !Networking.IsHost ? Length( name ) : 0;
	}

	/// Walked into, or through: told to the others with the pose.
	void Solid( bool solid )
	{
		collider.Enabled = solid;
		if ( Pose >= 0 ) Pose = Pose & ~(1 << 7) | (solid ? 1 << 7 : 0);
	}

	protected override void OnUpdate()
	{
		if ( speech.IsValid() ) speech.Position = WorldPosition + Vector3.Up * 60f;
		CarryGun();
		CarryLimbs();
		if ( wounds.Count > 0 ) CarryWounds();
		if ( Time.Now < bleedsUntil ) Bleed();
	}

	float Length( string name, float otherwise = 0.6f ) => model.Lengths.GetValueOrDefault( name, otherwise );
	float Speed( string name ) => model.Speeds.GetValueOrDefault( name, 50f ) * pace;

	/// Says something, if they're not already talking.
	bool Say( string why, float chance = 1f, bool urgent = false )
	{
		if ( Headless ) return false;
		if ( !urgent && (Time.Now < talksUntil || Random.Shared.Float() > chance) ) return false;
		if ( PedVoices.Choose( Who, voice, why ) is not { } words ) return false;
		talksUntil = Time.Now + (GTA3Mount.Current?.SampleLength( words ) ?? 1f);
		nextWord = Time.Now + Random.Shared.Float( 12f, 40f );
		Speak( words, urgent );
		return true;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	public void Speak( string words, bool urgent )
	{
		if ( PedVoices.Say( words, WorldPosition + Vector3.Up * 60f, urgent ? 45f : 25f, urgent ) is not { } said ) return;
		if ( speech.IsValid() ) speech.Stop( 0.05f );
		speech = said;
	}

	/// Where they're heading: the next node, a little to their own side of the path.
	Vector3 Target()
	{
		var nodes = crowd.Data.Nodes;
		var along = (nodes[to] - nodes[from]).WithZ( 0 ).Normal;
		return nodes[to] * Metre + along.Cross( Vector3.Up ) * side;
	}

	void NextNode( bool back = false )
	{
		var links = crowd.Data.Links[to];
		int came = from;
		if ( back ) { (from, to) = (to, from); return; }
		from = to;
		// On, not back, unless it's a dead end. In a fright, away from it.
		var onwards = links.Where( n => n != came ).ToList();
		if ( onwards.Count == 0 ) to = came;
		else if ( doing == Doing.Flee )
		{
			float Off( int n ) => (crowd.Data.Nodes[n] * Metre - away).Length;
			to = onwards.MaxBy( Off );
			// Every way on leads back towards it: far enough, if it is.
			if ( Off( to ) < Off( from ) - 2f * Metre && Off( from ) > Stats.FleeDistance * Metre ) cornered = true;
		}
		else to = Random.Shared.FromList( onwards );
	}

	/// Back to the pavement, to carry on as before.
	void Resume()
	{
		Guarding = false;
		enemy = null;
		patient = null;
		arrived = null;
		curious = false;
		Holster();
		(from, to) = crowd.Pavement( WorldPosition );
		doing = Doing.Walk;
		blocked = 0;
		Play( "walk", pace );
	}

	/// A step. <paramref name="look"/>: this is one of the ticks to look where they're going.
	internal void Tick( float dt, bool look )
	{
		UpdateAlarm();
		if ( leaving.IsValid() ) ClearOf();
		switch ( doing )
		{
			case Doing.Walk:
				Walk( dt, look, "walk" );
				if ( look ) Notice();
				break;
			case Doing.Flee:
				Walk( dt, look, "panic" );
				EndFlight();
				break;
			case Doing.Stand:
				if ( Time.Now < watchUntil && (watched.IsValid() ? watched.WorldPosition : watchedPlace) is { } what ) Face( what, dt );
				if ( Time.Now > until || look && blocked > 0 && Time.Now > watchUntil && !InTheWay( out _ ) )
				{
					watched = null;
					watchedPlace = null;
					Holster();
					doing = Doing.Walk;
					Play( "walk", pace );
				}
				break;
			case Doing.Dodge:
				Step( velocity * dt );
				if ( Time.Now <= until ) break;
				if ( playing is "evade" or "hands_up" ) Carry();
				EndDodge();
				break;
			case Doing.Dive:
				if ( Time.Now < until ) break;
				Carry();
				doing = Doing.Rise;
				until = Time.Now + Length( "up_back" );
				Play( "up_back" );
				break;
			case Doing.Thrown: Fly( dt ); break;
			case Doing.Down:
				if ( Time.Now < until ) break;
				doing = Doing.Rise;
				until = Time.Now + 1.5f;
				Play( onFront ? "up_back" : "up_front" );
				break;
			case Doing.Rise:
				if ( Time.Now < until ) break;
				Solid( true );
				if ( rideThen is not null ) Then();
				else if ( dived ) { dived = false; EndDodge(); }
				else if ( enemy.IsValid() && Time.Now < fightUntil ) { doing = Doing.Fight; busyUntil = 0; }
				else Flee( away );
				break;
			case Doing.Fight: Battle( dt, look ); break;
			case Doing.Surrender:
				if ( enemy.IsValid() ) Face( enemy.WorldPosition, dt );
				if ( Time.Now > until ) { var from_ = enemy.IsValid() ? enemy.WorldPosition : WorldPosition; enemy = null; Carry(); Flee( from_ ); }
				break;
			case Doing.Go:
				if ( Time.Now > until ) { Resume(); break; }
				if ( (errand - WorldPosition).WithZ( 0 ).Length > 1.1f * Metre ) Head( errand, dt, look, going );
				else { var then = arrived; arrived = null; doing = Doing.Stand; until = Time.Now; if ( then is null ) Resume(); else then(); }
				break;
			case Doing.Tend:
				if ( patient.IsValid() ) Face( patient.WorldPosition, dt );
				if ( Time.Now < until ) break;
				if ( patient.IsValid() ) patient.Revive();
				Say( "getout", 0.6f );
				Resume();
				break;
			case Doing.Hose:
				if ( !fire.IsValid() ) { Resume(); break; }
				Face( fire.WorldPosition, dt );
				if ( look ) Everyone.See( Sight.Jet, WorldPosition + Vector3.Up * 46f + WorldRotation.Forward * 16f, fire.WorldPosition + Vector3.Up * 20f, 1 );
				if ( Time.Now < until ) break;
				fire.Douse();
				Resume();
				break;
			case Doing.Exit: Exiting(); break;
			case Doing.Enter: Entering( dt ); break;
		}
	}

	void Walk( float dt, bool look, string how )
	{
		var target = Target();
		var ahead = (target - WorldPosition).WithZ( 0 );
		float speed = Speed( how );
		// Near enough counts, the more so the faster they are: running, they can't turn sharply enough to get to a
		// spot right beside them, and would go round and round it.
		float near = doing == Doing.Flee ? 1.6f * Metre : 14f;
		if ( ahead.Length < MathF.Max( near, speed * dt * 2f ) )
		{
			NextNode();
			// Some stop for a moment at a corner.
			if ( doing == Doing.Walk && Random.Shared.Float() < 0.04f )
			{
				bool chat = Random.Shared.Float() < 0.4f;
				if ( chat ) Say( "chat" );
				Stand( Random.Shared.Float( 3f, 9f ), chat ? "chat" : "idle", 0 );
			}
			return;
		}

		// Round a corner of something, or away from a dead end.
		if ( Time.Now > progressAt )
		{
			bool stuck = ahead.Length > progress - 0.4f * Metre;
			(progressAt, progress) = (Time.Now + 2.5f, ahead.Length);
			if ( stuck && progressOf == to && ++lost > 1 )
			{
				lost = 0;
				side = 0f;
				(from, to) = crowd.Pavement( WorldPosition, except: to );
				return;
			}
			if ( !stuck ) lost = 0;
			progressOf = to;
		}
		if ( Time.Now < detour ) { Head( target, dt, look, how ); return; }

		if ( look )
		{
			if ( InTheWay( out bool wall, out bool person ) )
			{
				if ( wall ) { side *= 0.5f; detour = Time.Now + 1.2f; steer = 0f; Head( target, dt, true, how ); return; }
				blocked++;
				// Round each other, each to their own right.
				if ( person && blocked <= 3 && doing == Doing.Walk ) side = Math.Clamp( side + 0.55f * Metre, -1.4f * Metre, 1.4f * Metre );
				else if ( blocked > 5 ) { NextNode( back: true ); blocked = 0; }
				else if ( doing == Doing.Walk ) { Stand( 2.5f, "idle", blocked ); return; }
			}
			else blocked = 0;
		}

		WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( ahead ), Math.Clamp( dt * (doing == Doing.Flee ? 9f : 5f), 0f, 1f ) );
		Play( how, pace );
		// Slower while they've still to turn round.
		float facing = Math.Clamp( WorldRotation.Forward.Dot( ahead.Normal ), 0.15f, 1f );
		Step( WorldRotation.Forward * MathF.Min( speed * facing * dt, ahead.Length ) );
	}

	/// How far they'd still to go to where they were going, when they last looked, and how often that hasn't changed.
	float progress = float.MaxValue, progressAt, detour;
	int progressOf = -1, lost;

	/// Looks about while walking: gangs go for rivals who come close, criminals mug people, people stop at a body
	/// or say something as they pass.
	void Notice()
	{
		if ( Time.Now > nextWord )
		{
			nextWord = Time.Now + Random.Shared.Float( 15f, 45f );
			Say( Who.Type == "PROSTITUTE" ? "solicit" : "chat", 0.6f );
		}
		if ( Random.Shared.Float() > 0.25f ) return;
		var minds = crowd.Data.Behaviour;
		foreach ( var other in crowd.People )
		{
			if ( other == this || !other.IsValid() || (other.WorldPosition - WorldPosition).Length is var d && d > (other.Dead ? BodySeen : 14f) * Metre ) continue;
			if ( other.Dead )
			{
				if ( SeeBody( other, d ) ) return;
				continue;
			}
			if ( !other.OnFeet || d > 11f * Metre ) continue;
			if ( Who.Gang >= 0 && other.Who.Gang >= 0 && minds.Minds( Who.Type, other.Who.Type ) && CanSee( other.GameObject ) )
			{
				Fight( other.GameObject );
				crowd.Alert( this, other.GameObject, 12f );
				return;
			}
			if ( Who.Type != "CRIMINAL" ) continue;
			if ( other.Who.Gang < 0 && !other.Who.Police && Random.Shared.Float() < 0.04f && d < 6f * Metre )
			{
				Fight( other.GameObject, 9f, "mugging" );
				return;
			}
		}
	}

	void Stand( float seconds, string how, float because )
	{
		doing = Doing.Stand;
		until = Time.Now + seconds;
		blocked = because;
		Play( how );
	}

	/// Stops and keeps an eye on someone; gangs with a gun out if they've one.
	internal void Watch( GameObject what )
	{
		if ( doing is not (Doing.Walk or Doing.Stand) ) return;
		watched = what;
		float seconds = Random.Shared.Float( 4f, 8f );
		watchUntil = Time.Now + seconds;
		bool armed = (Who.Gang >= 0 || Who.Police || Who.Type == "CRIMINAL") && weapon.Gun;
		Stand( seconds, armed ? "armed" : "idle", 0 );
		if ( armed ) Draw();
	}

	/// Moves along the ground, up and down kerbs and stairs.
	void Step( Vector3 by )
	{
		by = RoundWalls( RoundCars( by ) );
		var next = WorldPosition + by;
		if ( Ground( Scene, next + Vector3.Up * 24f ) is { } ground )
			next.z = MathX.Approach( WorldPosition.z, ground.z, MathF.Max( 2.5f, MathF.Abs( ground.z - WorldPosition.z ) * 0.35f ) );
		// Not over an edge.
		else if ( Busy ) return;
		WorldPosition = next;
	}

	/// How far off the next wall was, the way they were going, when they last felt for one.
	Vector3 feltFrom, feltWay;
	float feltClear = -1f;

	/// Anything that stands still and is too high to step onto, this way.
	SceneTraceResult? Wall( Vector3 way, float reach, float radius = 10f )
	{
		var chest = WorldPosition + Vector3.Up * 38f;
		var hit = Scene.Trace.Sphere( radius, chest, chest + way * reach ).WithoutTags( "player", "trigger", "water", "debris", Tag ).IgnoreDynamic().Run();
		if ( !hit.Hit ) return null;
		// Right up against it, or in it already: whatever's nearer their middle.
		if ( hit.StartedSolid ) return radius > 5f ? Wall( way, reach + radius - 4f, 4f ) : null;
		return hit.Normal.z > 0.5f ? null : hit;
	}

	/// A step, along a wall rather than through it.
	Vector3 RoundWalls( Vector3 by )
	{
		var flat = by.WithZ( 0 );
		float length = flat.Length;
		if ( length < 0.01f ) return by;
		var way = flat / length;
		// Nothing there the last time, and not that far yet.
		if ( way.Dot( feltWay ) > 0.99f && (WorldPosition - feltFrom).WithZ( 0 ).Length + length < feltClear ) return by;

		const float Margin = 1.5f, Reach = 34f;
		var wall = Wall( way, length + Reach );
		(feltFrom, feltWay, feltClear) = (WorldPosition, way, wall is { } w ? w.Distance - Margin : length + Reach - Margin);
		if ( wall is not { } hit || length <= feltClear ) return by;
		feltClear = -1f;
		if ( Time.Now > detour ) detour = Time.Now + 0.8f;
		var normal = hit.Normal.WithZ( 0 ).Normal;
		var along = by - normal * MathF.Min( 0f, flat.Dot( normal ) );
		if ( along.WithZ( 0 ).Length < 0.05f || Wall( along.WithZ( 0 ).Normal, along.WithZ( 0 ).Length + Margin ) is not null ) return Vector3.Zero.WithZ( by.z );
		return along;
	}

	/// How much of a move there's room for before a wall, 0 to 1.
	float Room( Vector3 by )
	{
		float length = by.WithZ( 0 ).Length;
		return length < 1f || Wall( by.WithZ( 0 ) / length, length + 2f ) is not { } hit ? 1f : Math.Clamp( (hit.Distance - 2f) / length, 0f, 1f );
	}

	SceneTraceResult Feel( Vector3 direction, float reach )
	{
		var chest = WorldPosition + Vector3.Up * 38f;
		var trace = Scene.Trace.Sphere( 9f, chest + direction * 14f, chest + direction * reach ).WithoutTags( "trigger", "water", "noclip" ).IgnoreGameObjectHierarchy( GameObject );
		if ( doing == Doing.Fight && enemy.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( enemy );
		return trace.Run();
	}

	/// The next steps up, not something in the way.
	static bool IsSlope( SceneTraceResult hit ) => hit.Hit && hit.Normal.z > 0.5f && hit.Body is { BodyType: PhysicsBodyType.Static };

	bool InTheWay( out bool wall ) => InTheWay( out wall, out _ );

	bool InTheWay( out bool wall, out bool person )
	{
		var hit = Feel( WorldRotation.Forward, 50f );
		person = hit.GameObject?.Tags.Has( Tag ) == true;
		if ( IsSlope( hit ) ) { wall = false; return false; }
		wall = hit.Hit && hit.Body is { BodyType: PhysicsBodyType.Static } && hit.GameObject?.Tags.Has( Tag ) != true;
		return hit.Hit;
	}

	/// Makes for a place off the pavement, round what's in the way.
	void Head( Vector3 place, float dt, bool look, string how )
	{
		var straight = (place - WorldPosition).WithZ( 0 ).Normal;
		if ( look )
		{
			// The nearest to straight there that's clear; having started round one side of something, that side first.
			float hand = steer < 0 ? -1f : 1f, found = 180f;
			foreach ( float angle in new[] { 0f, 30f, -30f, 60f, -60f, 95f, -95f, 130f } )
				if ( Feel( Rotation.FromYaw( angle * hand ) * straight, 60f ) is var hit && (!hit.Hit || IsSlope( hit )) ) { found = angle * hand; break; }
			steer = found;
		}
		var direction = Rotation.FromYaw( steer ) * straight;
		WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( direction ), Math.Clamp( dt * 9f, 0f, 1f ) );
		Play( how, pace );
		if ( MathF.Abs( steer ) < 170f ) Step( direction * Speed( how ) * dt );
	}

	void Face( Vector3 what, float dt )
	{
		var direction = (what - WorldPosition).WithZ( 0 );
		if ( direction.Length > 2f ) WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( direction ), Math.Clamp( dt * 10f, 0f, 1f ) );
	}

	/// Runs from something for a while.
	public void Flee( Vector3 what, float seconds = 0f )
	{
		if ( doing is Doing.Thrown or Doing.Down or Doing.Dead or Doing.Dive ) return;
		bool already = doing == Doing.Flee;
		if ( doing is Doing.Fight or Doing.Go or Doing.Tend or Doing.Surrender or Doing.Hose ) Resume();
		if ( Boarding ) Settle();
		away = what;
		doing = Doing.Flee;
		curious = false;
		until = Time.Now + (seconds > 0f ? seconds : Random.Shared.Float( 6f, 11f ));
		if ( already ) return;
		fledSince = Time.Now;
		cornered = false;
		Holster();
		Say( "run", 0.5f );
		var nodes = crowd.Data.Nodes;
		if ( (nodes[to] * Metre - what).Length < (nodes[from] * Metre - what).Length ) NextNode( back: true );
		Play( "panic", pace );
	}

	/// A player taking aim at them down a gun's sights: hands up, or away, unless they're the sort to do something about it.
	internal void Threatened( GameObject by )
	{
		if ( doing is not (Doing.Walk or Doing.Stand) || Who.Police ) return;
		if ( Who.Gang >= 0 ) { Watch( by ); Say( "guncool", 0.5f ); return; }
		if ( Random.Shared.Float() < 0.4f ) { Say( "gunpanic" ); Flee( by.WorldPosition ); return; }
		Cower( by, Random.Shared.Float( 4f, 7f ) );
	}

	/// In no state to look where they're going: drivers had better give them room.
	internal bool Loose => doing is Doing.Flee or Doing.Exit or Doing.Dodge or Doing.Dive or Doing.Thrown or Doing.Rise;

	/// Out of the way of a car, and on with what they were doing.
	internal void Dodge( Vector3 direction, Vector3 what, bool sure = false, float unmoved = 0.45f )
	{
		if ( doing is Doing.Dodge or Doing.Fight or Doing.Tend or Doing.Hose || !OnFeet || Time.Now < unaware ) return;
		// Not everyone's looking.
		if ( !sure && doing != Doing.Flee && Random.Shared.Float() < unmoved ) { unaware = Time.Now + 2f; return; }
		before = (doing, until, away);
		doing = Doing.Dodge;
		away = what;
		velocity = direction * Speed( "run" );
		until = Time.Now + 0.7f;
		WorldRotation = Rotation.LookAt( direction );
		Say( "dodge", 0.8f );
		Play( "run", pace );
	}

	bool dived;
	GameObject annoyedBy;

	/// In the middle of a leap, and so not where they were.
	internal bool Leaping => doing == Doing.Dive;

	/// Where they are, with what an animation's moved them so far.
	internal Vector3 Whereabouts => doing == Doing.Dive ? WorldPosition + WorldRotation * model.ShiftAt( "dive", Time.Now - until + Length( "dive" ) ).WithZ( 0 ) : WorldPosition;

	/// A car's about to hit them, or pass very close. As the game has it: whoever sees it coming at a distance to the side waves
	/// it off or steps back; right in front of it they leap for it, or put their hands up. Those who aren't looking step back only
	/// for its horn, and take a moment to leap.
	internal void Evade( Vector3 aside, GameObject car, bool leap, bool horn )
	{
		if ( doing is Doing.Dodge or Doing.Fight or Doing.Tend or Doing.Hose || !OnFeet || !car.IsValid() ) return;
		var to_ = (car.WorldPosition - WorldPosition).WithZ( 0 ).Normal;
		bool facing = to_.Dot( WorldRotation.Forward ) > 0f;
		if ( leap ? !facing && Random.Shared.Next( 8 ) > 0 : !facing && !horn ) return;

		var was = (doing, until, away);
		bool coin = Random.Shared.Float() < 0.5f;
		string how;
		if ( leap ) how = Stats.NoDive || facing && coin && !horn ? "hands_up" : "dive";
		else how = coin && !horn ? "wave" : "evade";
		// Not into a wall.
		if ( how == "dive" && Room( aside * 5.6f * Metre ) < 1f ) how = "evade";
		if ( how == "evade" && Room( aside * 1.2f * Metre ) < 1f ) how = leap ? "hands_up" : "wave";
		if ( how == "hands_up" && Room( aside * 0.9f * Metre ) < 1f ) how = "wave";

		before = was;
		annoyedBy = Culprit.IsPlayer( Culprit.Of( car ) ) ? car : null;
		away = car.WorldPosition;
		velocity = default;
		// The step back's just that: backwards.
		WorldRotation = Rotation.LookAt( how switch { "dive" => aside, "evade" => -aside, "hands_up" => (to_ - aside * 1.2f).Normal, _ => to_ } );
		Say( "dodge", 0.8f );
		until = Time.Now + Length( how );
		Play( how, 1f, true );
		doing = how == "dive" ? Doing.Dive : Doing.Dodge;
		if ( doing != Doing.Dive ) return;
		dived = true;
		Solid( false );
	}

	/// What the bad-tempered think of a player who's nearly run them over, by the game's figure for it.
	bool Insult()
	{
		var car = annoyedBy;
		annoyedBy = null;
		if ( !car.IsValid() || (car.WorldPosition - WorldPosition).Length > 35f * Metre || Random.Shared.Float( 0f, 100f ) > Stats.Temper + 15f ) return false;
		watched = car;
		watchUntil = Time.Now + Length( "taunt" );
		(from, to) = crowd.Pavement( WorldPosition );
		Say( "fight", 0.4f );
		Stand( Length( "taunt" ), "taunt", 0 );
		return true;
	}

	(Doing What, float Until, Vector3 Away) before;

	/// Back to running away, or to wherever they were going.
	void EndDodge()
	{
		if ( before.What is not (Doing.Flee or Doing.Go) ) { if ( !Insult() ) Resume(); return; }
		(doing, until, away) = (before.What, before.Until + 0.7f, before.Away);
		blocked = 0;
		if ( doing == Doing.Flee ) { (from, to) = crowd.Pavement( WorldPosition ); Play( "panic", pace ); }
	}

	// Trouble

	/// Somebody's hurt them. The police, and gangs, always hit back, and call on their own; others only if they're
	/// braver than whoever it is is fierce, and not with bare hands against a gun.
	void React( GameObject who, bool shot )
	{
		if ( !who.IsValid() || who == GameObject ) return;
		var other = who.GetComponent<Ped>();
		// A stray shot from one of their own.
		if ( other is not null && other.Who.Type == Who.Type ) return;
		crowd.Alert( this, who );
		float temper = other?.Stats.Temper ?? PedStats.Player.Temper;
		bool gunned = shot || other is not null && other.weapon.Gun;
		bool brave = Who.Police || Who.Gang >= 0 || Stats.StandsUpTo( temper ) && !(gunned && !weapon.Gun) && health > 35f;
		if ( other is not null && other.Who.Police && !Who.Police && Who.Gang < 0 ) brave = false;
		if ( brave ) Fight( who );
		else Flee( who.WorldPosition );
	}

	/// Goes for someone, for so long.
	public void Fight( GameObject who, float seconds = 20f, string word = "fight" )
	{
		if ( !who.IsValid() || who == GameObject || Dead || doing == Doing.Tend ) return;
		bool on = Fighting && enemy == who;
		enemy = who;
		fightUntil = MathF.Max( on ? fightUntil : 0f, Time.Now + seconds );
		if ( on || !OnFeet ) return;
		lostFor = 0;
		doing = Doing.Fight;
		busyUntil = 0;
		landsAt = firesAt = -1f;
		firing = false;
		nextAttack = Time.Now + Random.Shared.Float( 0.2f, 0.8f );
		if ( Who.Police )
		{
			weapon = crowd.Data.Behaviour.Arm( Who, MapWanted.LevelOf( who ) );
			clip = weapon.Clip;
			word = Culprit.IsPlayer( who ) && MapWanted.LevelOf( who ) < 2 ? "arrest" : "chase";
		}
		if ( !Say( word, 0.8f ) && weapon.Gun ) Say( "guncool", 0.5f );
		if ( weapon.Model is not null ) Draw();
	}

	/// Keeps somebody off from where they are.
	internal void Guard( GameObject who )
	{
		Fight( who, 240f );
		// Their guns are out whatever it's about.
		if ( !weapon.Gun ) { weapon = crowd.Data.Behaviour.Arm( Who, 6 ); clip = weapon.Clip; Draw(); }
		Guarding = true;
		Play( "armed" );
	}

	/// Has got hold of somebody: stands over them.
	internal void Arresting()
	{
		if ( !OnFeet ) return;
		watched = enemy;
		watchUntil = Time.Now + MapWanted.BustTime + 1f;
		enemy = null;
		Say( "arrest", 1f, true );
		Stand( MapWanted.BustTime + 1f, "arrest", 0 );
	}

	/// Leaves whoever it is to others.
	internal bool CallOff()
	{
		if ( doing != Doing.Fight || Time.Now < busyUntil ) return false;
		Resume();
		return true;
	}

	bool EnemyBeaten()
	{
		if ( !enemy.IsValid() ) return true;
		if ( enemy.GetComponent<Ped>() is { } ped ) return ped.Dead || Who.Type == "CRIMINAL" && !ped.OnFeet;
		// Without the wanted system a policeman who's been hurt hits back like anyone would.
		return Who.Police && MapWanted.On && (MapWanted.LevelOf( enemy ) == 0 || MapWanted.IsBusted( enemy ));
	}

	internal bool CanSee( GameObject what )
	{
		if ( !what.IsValid() ) return false;
		var eye = WorldPosition + Vector3.Up * 62f;
		var hit = Scene.Trace.Ray( eye, what.WorldPosition + Vector3.Up * 45f ).WithoutTags( "trigger", "water", "debris", Tag ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( what.Root ).IgnoreGameObjectHierarchy( PassengerSeat.RideOf( what ) ).Run();
		return !hit.Hit;
	}

	/// With their gun up.
	bool Aiming => playing is not null && (playing.StartsWith( "aim_" ) || playing.StartsWith( "hold_" ) || playing.StartsWith( "fire_" ));

	/// Guns that go on firing.
	bool Automatic => weapon.Pause < 0.2f;

	void Battle( float dt, bool look )
	{
		if ( EnemyBeaten() )
		{
			// The gun comes down first.
			firesAt = -1f;
			if ( weapon.Gun && Aiming ) { Play( "lower_" + weapon.Use, 1f, true ); busyUntil = Time.Now + Length( playing ); return; }
			if ( playing.StartsWith( "lower_" ) && Time.Now < busyUntil ) return;
			if ( Who.Gang >= 0 && Random.Shared.Float() < 0.5f && enemy.IsValid() ) { Holster(); enemy = null; Stand( Length( "taunt" ), "taunt", 0 ); (from, to) = crowd.Pavement( WorldPosition ); return; }
			Resume();
			return;
		}
		var to_ = enemy.WorldPosition - WorldPosition;
		float distance = to_.WithZ( 0 ).Length / Metre, height = MathF.Abs( to_.z ) / Metre;
		if ( look )
		{
			sees = CanSee( enemy );
			lostFor = sees ? 0f : lostFor + dt * 4f;
			// The police keep at it for as long as they can find you.
			if ( sees && Who.Police && MapWanted.On ) fightUntil = MathF.Max( fightUntil, Time.Now + 12f );
		}
		if ( Time.Now > fightUntil || !Guarding && (lostFor > (Who.Police ? 14f : 7f) || distance > 90f) ) { Resume(); return; }

		if ( landsAt >= 0 && Time.Now >= landsAt ) { landsAt = -1f; Land( distance, height ); }
		if ( firesAt >= 0 && Time.Now >= firesAt ) { firesAt = -1f; Fire(); }
		if ( Time.Now < busyUntil ) { Face( enemy.WorldPosition, dt ); return; }

		// Somebody in a car is further off than they look.
		bool seated = enemy.Parent.IsValid() && enemy.Parent != Scene;
		float arm = seated ? 1.9f : 1.3f;
		if ( Guarding )
		{
			Face( enemy.WorldPosition, dt );
			if ( weapon.Gun && sees && distance < weapon.Range ) Shootout();
			else if ( !Aiming ) Play( "armed" );
			return;
		}
		if ( seated && Seize( distance, height, dt, look ) ) return;
		float want = weapon.Gun ? weapon.Keep : arm;
		// They fire from as far as it carries, and come nearer in between.
		bool shooting = weapon.Gun && sees && distance < weapon.Range && (firing || Time.Now >= nextAttack);
		if ( !shooting && distance > want + (playing is "run" or "run_armed" ? 0f : 0.35f) || weapon.Gun && !sees && lostFor > 0.8f )
		{
			Head( enemy.WorldPosition, dt, look, weapon.Gun ? "run_armed" : "run" );
			return;
		}

		Face( enemy.WorldPosition, dt );
		if ( weapon.Gun ) { Shootout(); return; }
		if ( Time.Now < nextAttack ) { Play( "ready" ); return; }
		if ( height < 2f ) Strike();
		else
		{
			// Out of reach, up on something.
			nextAttack = busyUntil = Time.Now + Length( "taunt" ) + 1f;
			Play( "taunt", 1f, true );
		}
	}

	/// The police, with whoever they're after sitting in a car that's all but standing: up to the door, and out with them.
	bool Seize( float distance, float height, float dt, bool look )
	{
		if ( !Who.Police || !MapWanted.On || !Culprit.IsPlayer( enemy ) || distance > 12f || height > 2.5f || PassengerSeat.CarOf( enemy ) is not { Exploded: false } car
			|| (car.GetComponent<Rigidbody>()?.Velocity.Length ?? 0f) > 1.5f * Metre || MapWanted.Flying( enemy ) ) { byDoor = 0f; return false; }
		// To whichever side of it they're on.
		var box = car.GetComponent<ModelRenderer>()?.Model?.Bounds ?? default;
		var mine = car.WorldTransform.PointToLocal( WorldPosition );
		var theirs = car.WorldTransform.PointToLocal( enemy.WorldPosition );
		float side = mine.y >= 0f ? box.Maxs.y + 14f : box.Mins.y - 14f;
		var door = car.WorldTransform.PointToWorld( new Vector3( theirs.x, side, mine.z ) );
		if ( (door - WorldPosition).WithZ( 0 ).Length > 0.55f * Metre && distance > 1.5f )
		{
			byDoor = 0f;
			Head( door, dt, look, weapon.Gun ? "run_armed" : "run" );
			return true;
		}
		Face( enemy.WorldPosition, dt );
		if ( byDoor == 0f ) { car.Open( mine.y >= 0f ? "door_lf" : "door_rf" ); Play( weapon.Gun ? "armed" : "ready" ); }
		byDoor += dt;
		if ( byDoor > 0.7f ) { byDoor = 0f; MapWanted.Arrest( enemy, this ); }
		return true;
	}

	void Strike()
	{
		string use = weapon.Use;
		float lands = 0.36f;
		if ( weapon == PedWeapon.Fists )
		{
			var moves = crowd.Data.Behaviour.Moves;
			var move = moves.Count > 0 ? Random.Shared.FromList( moves ) : new FightMove( "punch", 0.17f, 1f );
			(use, lands, blow) = (move.Use, move.Lands, move.Damage * BlowScale);
		}
		else blow = weapon.Damage;
		// Their enemy's down: a kick.
		if ( enemy.GetComponent<Ped>() is { OnFeet: false } ) (use, lands, blow) = ("stamp", 0.27f, 3f * BlowScale);
		Play( use, 1f, true );
		landsAt = Time.Now + lands;
		busyUntil = Time.Now + MathF.Max( Length( use ), lands + 0.1f );
		nextAttack = busyUntil + Random.Shared.Float( 0.05f, 0.5f );
		if ( Random.Shared.Float() < 0.2f ) Say( "fight" );
	}

	void Land( float distance, float height )
	{
		if ( distance > 2.3f || height > 2f || !enemy.IsValid() ) return;
		var at = enemy.WorldPosition + Vector3.Up * 50f;
		Everyone.Hear( weapon.Use == "bat" ? "bat_hit_left" : Random.Shared.FromArray( new[] { "fight_1", "fight_2", "fight_4", "fight_5" } ), at, 0.8f, Random.Shared.Float( 0.94f, 1.06f ), 40f );
		var target = enemy;
		// In a car, it's the car that gets it.
		if ( PassengerSeat.CarOf( enemy ) is { } car ) target = car.GameObject;
		Hurt( target, blow * Stats.Attack, at, "melee" );
	}

	/// Damages somebody or something, less for someone who takes less.
	void Hurt( GameObject target, float damage, Vector3 at, string how )
	{
		if ( target.GetComponentInParent<IDamageable>() is not { } victim ) return;
		if ( victim is Component c && Culprit.IsPlayer( c.GameObject ) ) damage *= PedStats.Player.Weakness;
		var info = new DamageInfo( damage, GameObject, GameObject ) { Origin = WorldPosition + Vector3.Up * 50f, Position = at };
		info.Tags.Add( how );
		victim.OnDamage( info );
	}

	/// Within range: up comes the gun, and it stays up while they fire, take aim again and fire some more, until it's
	/// empty or there's nobody to be seen.
	void Shootout()
	{
		if ( !Aiming )
		{
			if ( !sees || nextAttack - Time.Now > Length( "aim_" + weapon.Use ) ) { Play( "armed" ); return; }
			Play( "aim_" + weapon.Use, 1f, true );
			busyUntil = Time.Now + Length( playing );
			return;
		}
		if ( Time.Now < nextAttack || !sees )
		{
			if ( Automatic && (!firing || !sees) && Time.Now >= firedAt + weapon.Pause ) Play( "hold_" + weapon.Use );
			return;
		}
		if ( clip <= 0 )
		{
			clip = weapon.Clip;
			firing = false;
			nextAttack = Time.Now + 0.3f;
			if ( weapon.Use == "pump" ) return;
			Play( "reload_" + weapon.Use, 1f, true );
			busyUntil = nextAttack = Time.Now + Length( playing );
			return;
		}
		Shoot();
	}

	void Shoot()
	{
		// The game's timing: at it for half a second to two, then a breather, a longer one if they're far off.
		if ( !firing ) { firing = true; firingUntil = Time.Now + Random.Shared.Float( 0.5f, 2f ); }
		clip--;
		firedAt = Time.Now;
		nextAttack = Time.Now + weapon.Pause;
		if ( nextAttack > firingUntil )
		{
			firing = false;
			bool close = enemy.IsValid() && (enemy.WorldPosition - WorldPosition).WithZ( 0 ).Length < weapon.Keep * Metre;
			nextAttack = MathF.Max( nextAttack, firingUntil + (close ? Random.Shared.Float( 0.1f, 0.5f ) : Random.Shared.Float( 1.5f, 3f )) );
		}
		if ( Automatic )
		{
			// Once round for each shot.
			string fire = weapon.Name == "Uzi" ? "fire_uzi" : "fire_" + weapon.Use;
			Play( fire, Length( fire ) / weapon.Pause );
			Fire();
			return;
		}
		Play( "fire_" + weapon.Use, 1f, true );
		// A shotgun goes off five frames in, once it's into the shoulder; the rest is the pump.
		if ( weapon.Use == "pump" ) firesAt = Time.Now + 5f / 30f;
		else Fire();
	}

	void Fire()
	{
		if ( !enemy.IsValid() ) return;
		var muzzle = Muzzle();
		var aim = enemy.WorldPosition + Vector3.Up * Random.Shared.Float( 25f, 60f ) - muzzle;
		// The game's: so many metres out, either way, by the time it's gone as far as it carries.
		float off = 100f - Who.Name switch { "fbi" => 76f, "swat" => 68f, "army" => 84f, _ => 60f };
		int pellets = weapon.Name == "Shotgun" ? 5 : 1;
		Everyone.Hear( weapon.Sound, muzzle, 0.9f, Random.Shared.Float( 0.97f, 1.03f ), 160f );
		Everyone.See( Sight.Flash, muzzle, aim.Normal, 1 );
		for ( int i = 0; i < pellets; i++ )
		{
			// Shot goes out in a fan.
			var direction = pellets > 1 ? Rotation.FromYaw( 7.5f * i - 15f ) * aim.Normal
				: (aim.Normal * weapon.Range + new Vector3( Random.Shared.Float( -0.2f, 0.2f ), Random.Shared.Float( -0.2f, 0.2f ), Random.Shared.Float( -0.1f, 0.1f ) ) * off).Normal;
			var hit = Scene.Trace.Ray( muzzle, muzzle + direction * MathF.Max( weapon.Range, 30f ) * Metre ).WithoutTags( "trigger", "water", "debris" ).IgnoreGameObjectHierarchy( GameObject ).Run();
			if ( !hit.Hit || !hit.GameObject.IsValid() ) continue;
			var ped = hit.GameObject.GetComponentInParent<Ped>();
			if ( ped is not null && ped.Who.Type == Who.Type ) continue;
			bool flesh = ped is not null || Culprit.IsPlayer( hit.GameObject.GetComponentInParent<PlayerController>()?.GameObject );
			if ( flesh ) { Everyone.Hear( "bullet_ped", hit.HitPosition, 0.7f, 1f, 30f ); Everyone.See( Sight.Blood, hit.HitPosition, direction, 1 ); }
			else
			{
				bool car = hit.GameObject.GetComponentInParent<CarBody>() is not null;
				Everyone.Hear( car ? Sfx.Take( "bullet_car", 6 ) : Sfx.Take( "bullet_wall", 3 ), hit.HitPosition, 0.6f, 1f, 35f );
				Everyone.See( Sight.Sparks, hit.HitPosition, hit.Normal, car ? 5 : 2 );
			}
			Hurt( hit.GameObject, weapon.Damage / pellets, hit.HitPosition, "bullet" );
		}
		crowd.Gunfire( WorldPosition, GameObject );
	}

	// What's in their hand

	void Draw()
	{
		if ( weapon.Model is not null ) Held = weapon.Model;
	}

	void HeldTold( string was, string now )
	{
		gun?.Destroy();
		gun = null;
		if ( string.IsNullOrEmpty( now ) || !renderer.IsValid() || GTA3Mount.Current?.FindModel( now ) is not { } what ) return;
		gun = new GameObject( GameObject, true, now );
		gun.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		gun.Components.Create<ModelRenderer>().Model = Model.Load( what.Path );
		CarryGun();
	}

	void Holster() => Held = "";

	float bleedsUntil, bled;

	/// The head goes, in a burst of blood.
	void HeadTold( bool was, bool now )
	{
		if ( !renderer.IsValid() ) return;
		renderer.SetBodyGroup( PedModelLoader.HeadGroup, now ? 1 : 0 );
		if ( !now ) { bleedsUntil = 0f; return; }
		if ( HeadAt() is { } head ) MapParticles.Current?.HeadOff( head );
		// For as long as they take to go down.
		bleedsUntil = Time.Now + Length( "shot_face" ) + 0.6f;
	}

	/// More blood, up out of the neck, in spurts.
	void Bleed()
	{
		if ( Time.Now < bled || !renderer.TryGetBoneTransform( PedModelLoader.Head, out var neck ) ) return;
		// The game has it come half the time, eight frames round.
		bled = Time.Now + 0.03f;
		if ( Time.Now % 0.27f < 0.12f ) return;
		var middle = neck.PointToWorld( model.HeadMiddle );
		var up = (middle - neck.Position).Normal;
		MapParticles.Current?.Spurt( neck.Position, up );
	}

	Vector3? HeadAt() => renderer.TryGetBoneTransform( PedModelLoader.Head, out var bone ) ? bone.PointToWorld( model.HeadMiddle ) : null;

	/// Whether a bullet on its way from one place to another goes through the head.
	bool ThroughHead( Vector3 from, Vector3 struck )
	{
		if ( HeadAt() is not { } head ) return false;
		float reach = model.HeadSize + 1.5f;
		var way = struck - from;
		if ( way.Length < 1f ) return (struck - head).Length < reach + 4f;
		way = way.Normal;
		// It's stopped at what's round them, a little short of the head itself.
		float along = (head - struck).Dot( way );
		return along is > -8f and < 40f && (struck + way * along - head).Length < reach;
	}

	/// Weapons are modelled where they sit in the hand's own space.
	void CarryGun()
	{
		if ( gun.IsValid() && renderer.TryGetBoneTransform( "SRhand", out var hand ) ) gun.WorldTransform = hand.WithScale( 1f );
	}

	Vector3 Muzzle()
	{
		// In the hand's own space, like the guns.
		return gun.IsValid() ? gun.WorldTransform.PointToWorld( weapon.Muzzle * Metre ) : WorldPosition + WorldRotation.Forward * 20f + Vector3.Up * 55f;
	}

	// Hurt

	/// Hit by something moving at a velocity, inches a second.
	public void Knock( Vector3 by, Vector3 what, GameObject culprit = null )
	{
		if ( doing is Doing.Thrown or Doing.Dead ) return;
		WorldPosition = Whereabouts;
		dived = false;
		float speed = by.Length;
		health -= speed >= DeadlySpeed ? 100f : 15f + speed / DeadlySpeed * 60f;
		away = what;
		if ( health > 0f && culprit.IsValid() )
		{
			crowd.Alert( this, culprit );
			if ( Who.Police || Who.Gang >= 0 || Stats.StandsUpTo( PedStats.Player.Temper ) ) { enemy = culprit; fightUntil = Time.Now + 25f; lostFor = 0; }
		}
		var flat = by.WithZ( 0 ).Normal;
		// Hit from behind they land on their face.
		onFront = flat.Dot( WorldRotation.Forward ) > 0;
		WorldRotation = Rotation.LookAt( onFront ? flat : -flat );
		velocity = flat * MathF.Min( speed * 0.95f, 900f ) + Vector3.Up * Math.Clamp( speed * 0.35f, 50f, 260f );
		doing = Doing.Thrown;
		until = Time.Now + 0.15f;
		Solid( false );
		Holster();
		Play( onFront ? "down_back" : "down_front" );
		Say( health <= 0f ? "death" : "grunt", 1f, true );
		Everyone.Hear( Sfx.Take( "col_ped", 5 ), WorldPosition + Vector3.Up * 30f, Math.Clamp( speed / 500f, 0.4f, 1f ), Random.Shared.Float( 0.95f, 1.05f ), 50f );
	}

	/// Thrown off a boat, dead or as good as: into the water, and gone.
	internal void Overboard( Vector3 by )
	{
		health = 0f;
		overboard = true;
		var flat = by.WithZ( 0 );
		onFront = false;
		if ( flat.Length > 1f ) WorldRotation = Rotation.LookAt( -flat.Normal );
		velocity = by;
		doing = Doing.Thrown;
		until = Time.Now + 0.15f;
		Solid( false );
		Holster();
		Play( "down_front" );
		Say( "grunt", 1f, true );
	}

	bool overboard;

	void Fly( float dt )
	{
		velocity += Scene.PhysicsWorld.Gravity * dt;
		var next = WorldPosition + velocity * dt;

		// Stopped by walls.
		var hit = Scene.Trace.Sphere( 8f, WorldPosition + Vector3.Up * 20f, next + Vector3.Up * 20f ).WithoutTags( "player", "trigger", "water", "debris", Tag ).IgnoreDynamic().Run();
		if ( hit.Hit && !hit.StartedSolid && hit.Normal.z < 0.5f )
		{
			next = WorldPosition.WithZ( next.z );
			velocity = Vector3.Reflect( velocity.WithZ( 0 ), hit.Normal ) * 0.2f + Vector3.Up * velocity.z;
		}

		if ( overboard )
		{
			if ( WorldPosition.z > 0f && next.z <= 0f )
			{
				Everyone.Hear( "splash_1", next, 0.8f, Random.Shared.Float( 0.95f, 1.1f ), 60f );
				Everyone.See( Sight.Splash, next.WithZ( 4f ), default, 60 );
			}
			// The water stops them, and they sink.
			if ( next.z <= 0f ) velocity = velocity * MathF.Exp( -4f * dt ) + Vector3.Up * 640f * dt;
			WorldPosition = next;
			if ( next.z < -2.5f * Metre || Time.Now > until + 12f ) { doing = Doing.Dead; until = 0f; }
			return;
		}

		if ( Ground( Scene, next + Vector3.Up * 34f ) is { } ground && next.z <= ground.z )
		{
			next.z = ground.z;
			if ( velocity.z < 0 ) velocity.z = 0;
			// Sliding to a stop.
			velocity = velocity.WithZ( 0 ) * MathF.Exp( -4f * dt );
			if ( velocity.Length < 25f && Time.Now > until )
			{
				if ( health <= 0f ) Lie();
				else { doing = Doing.Down; until = Time.Now + Random.Shared.Float( 1.2f, 2.5f ); }
			}
		}
		else if ( next.z < -60f * Metre ) { doing = Doing.Dead; until = 0f; }
		WorldPosition = next;
	}

	/// Stays where they are, dead, until they're tended to or it's been a while.
	void Lie()
	{
		doing = Doing.Dead;
		diedAt = Time.Now;
		gawkers = 0;
		until = Time.Now + 45f;
		Solid( false );
		enemy = null;
		Holster();
	}

	/// How long they've been dead, seconds.
	internal float DeadFor => Time.Now - diedAt;

	/// Brought round by an ambulance's crew.
	internal void Revive()
	{
		if ( doing != Doing.Dead ) return;
		health = 70f;
		Attended = false;
		away = WorldPosition;
		(from, to) = crowd.Pavement( WorldPosition );
		doing = Doing.Rise;
		until = Time.Now + 1.5f;
		Play( onFront ? "up_back" : "up_front" );
	}

	/// Runs to a place, and then does something there.
	internal void Go( Vector3 place, Action then, bool even = false )
	{
		if ( !OnFeet || Fighting && !even || doing == Doing.Tend ) return;
		if ( doing == Doing.Fight ) { enemy = null; Holster(); }
		errand = place;
		arrived = then;
		doing = Doing.Go;
		going = "run";
		curious = false;
		until = Time.Now + 25f;
	}

	/// Kneels by a body and brings it round.
	internal void Tend( Ped who )
	{
		if ( !who.IsValid() || !who.Dead ) { Resume(); return; }
		patient = who;
		doing = Doing.Tend;
		until = Time.Now + 7f;
		who.until = MathF.Max( who.until, until + 5f );
		Say( "victim", 1f );
		Play( "revive" );
	}

	/// Puts a fire out with a hose.
	internal void Hose( CarBody blaze )
	{
		if ( !blaze.IsValid() || blaze.Doused ) { Resume(); return; }
		fire = blaze;
		doing = Doing.Hose;
		until = Time.Now + 7f;
		Play( "armed" );
	}

	/// Being pulled out of their car.
	internal void Protest() => Say( "carjacked", 1f, true );

	/// Thrown out of their car: after whoever did it if they've the temper, or off.
	internal void Robbed( GameObject thief )
	{
		if ( Who.Police || Who.Gang >= 0 || Stats.StandsUpTo( PedStats.Player.Temper ) ) { Fight( thief, 15f, "carjacked" ); crowd.Alert( this, thief ); }
		else Flee( thief.WorldPosition );
	}

	/// Keeps a body from being cleared away while there's help on its way.
	internal void Wait( float seconds ) => until = MathF.Max( until, Time.Now + seconds );

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost ) return;
		if ( doing == Doing.Dead ) { HitDead( damage ); return; }
		// Being touched by physics counts for nothing: cars are Meet's.
		if ( damage.Tags?.Has( "impact" ) == true ) return;
		if ( Boarding ) Settle();
		var who = Culprit.Of( damage.Attacker );
		bool shot = damage.Tags?.Has( "bullet" ) == true, player = Culprit.IsPlayer( who );
		bool burnt = damage.Tags?.Has( "burn" ) == true;
		if ( player && (burnt || damage.Tags?.Has( "explosion" ) == true) ) MapWanted.Commit( who, Who.Police ? Crime.BurnCop : Crime.BurnPed, GameObject );
		else if ( player ) MapWanted.Commit( who, shot ? Who.Police ? Crime.ShootCop : Crime.ShootPed : Who.Police ? Crime.HitCop : Crime.HitPed, GameObject );
		if ( who.IsValid() ) hurtBy = who;

		if ( damage.Tags?.Has( "explosion" ) == true )
		{
			crowd.Explosion( damage.Origin );
			Knock( ((WorldPosition - damage.Origin).WithZ( 0 ).Normal + Vector3.Up * 0.5f) * (150f + damage.Damage * 5f), damage.Origin, who );
			return;
		}

		var struck = damage.Position == default ? WorldPosition + Vector3.Up * 48f : damage.Position;
		var source = who.IsValid() ? who.WorldPosition : damage.Origin;
		var from_ = (source - WorldPosition).WithZ( 0 ).Normal;
		if ( player && shot ) Everyone.See( Sight.Blood, struck, -from_, 1 );
		if ( GameWeapon.Of( damage.Weapon ) == "bat" ) Everyone.Hear( "bat_hit_left", struck, 0.9f, Random.Shared.Float( 0.95f, 1.05f ), 30f );
		// The head comes off when they're shot dead through it: in the game always for the biggest guns and now and then for the
		// rest. Here a player's shot to the head is always the end of them.
		var eye = damage.Origin != default ? damage.Origin : who.IsValid() ? who.WorldPosition + Vector3.Up * 64f : struck;
		bool beheads = shot && !Headless && ThroughHead( eye, struck );
		// Shot spreads round what it's aimed at, so that counts as well.
		if ( shot && !beheads && player && damage.Weapon.IsValid() && damage.Weapon.Name.Contains( "shotgun", StringComparison.OrdinalIgnoreCase )
			&& who.GetComponentInParent<PlayerController>() is { } aimer && HeadAt() is { } head )
			beheads = ThroughHead( aimer.EyePosition, aimer.EyePosition + aimer.EyeAngles.Forward * (head - aimer.EyePosition).Length );
		if ( shot && !beheads ) Wounded( WorldTransform.PointToLocal( struck ), WorldTransform.NormalToLocal( (struck - eye).Length > 1f ? (struck - eye).Normal : -from_ ) );
		if ( beheads && player ) health = 0f;
		health -= damage.Damage * (shot || burnt ? 1f : Stats.Weakness);
		beheads &= player || Random.Shared.Float() < 1f / 16f;
		float ahead = from_.Dot( WorldRotation.Forward ), beside = from_.Dot( WorldRotation.Right );

		if ( health <= 0f )
		{
			onFront = ahead < 0;
			bool lying = !OnFeet;
			Lie();
			if ( beheads )
			{
				speech?.Stop( 0.05f );
				Headless = true;
			}
			else Say( "death", 1f, true );
			if ( shot ) Everyone.See( Sight.Pool, WorldPosition, Vector3.Up, 1 );
			if ( !lying ) Play( beheads ? "shot_face" : ahead < 0 ? "shot_behind" : shot ? Random.Shared.FromArray( new[] { "shot_front", "shot_chest", "shot_face", "shot_stomach" } ) : "fall_front" );
			else if ( shot ) Jolt();
			if ( who.IsValid() ) crowd.Alert( this, who );
			return;
		}

		// On the ground already: they'll get up when they would have.
		if ( doing is Doing.Thrown or Doing.Down or Doing.Rise )
		{
			Say( "grunt", 1f, shot );
			Jolt();
			return;
		}

		// On fire: off, anywhere.
		if ( burnt ) { Say( "run", 0.3f ); Flee( WorldPosition + Vector3.Random.WithZ( 0 ) * 60f ); return; }
		Say( "grunt", 1f, shot );
		React( who, shot );
		if ( !who.IsValid() ) { Flee( damage.Origin ); return; }
		if ( doing != Doing.Fight ) return;

		// Knocked back by it, or right off their feet by a hard one.
		landsAt = firesAt = -1f;
		if ( !shot && damage.Damage * Stats.Weakness > 32f )
		{
			onFront = ahead < 0;
			doing = Doing.Down;
			until = Time.Now + Random.Shared.Float( 1.3f, 2.2f );
			Play( ahead < 0 ? "fall_back" : "fall_front" );
			return;
		}
		if ( shot && Random.Shared.Float() < 0.5f ) return;
		string hit = shot ? "flinch" : MathF.Abs( beside ) > 0.7f ? beside > 0 ? "hit_right" : "hit_left" : ahead < 0 ? "hit_back" : "hit_front";
		Play( hit, 1f, true );
		busyUntil = Time.Now + MathF.Min( Length( hit, 0.4f ), 0.7f );
		nextAttack = MathF.Max( nextAttack, busyUntil );
	}
}
