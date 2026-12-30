using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// How badly the police want each player: the game's own reckoning, trouble added up by the
/// crime, stars at so much of it, and forgotten bit by bit once there are none of them about. Sends them out:
/// constables, then with four stars SWAT, five the FBI and six the army.
/// All the host's doing; the others are told their stars.
[Title( "GTA III Wanted Level" ), Category( "GTA III" ), Icon( "local_police" )]
public sealed partial class MapWanted : Component
{
	const float Metre = DffModelLoader.Scale;

	/// 0 for a city without the law.
	[ConVar( "gta3_wanted", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: wanted stars and the police who come for them, for everyone; the host's to set. Without, a policeman still hits back" )]
	public static bool WantedOn { get; set; } = false;

	[ConVar( "gta3_police", Help = "GTA III: the most stars you can be wanted for (0 for no police after you)" )]
	public static int MostStars { get; set; } = 6;

	/// Whether there are any stars to be had.
	internal static bool On => WantedOn && MostStars > 0;

	static MapWanted current;

	/// How much trouble each star takes, and how many come after you on foot, and by car.
	static readonly int[] Trouble = { 0, 40, 200, 400, 800, 1600, 3200 };
	static readonly int[] OnFoot = { 0, 1, 3, 4, 6, 8, 10 };
	static readonly int[] ByCar = { 0, 1, 2, 2, 2, 3, 3 };

	/// The most trouble there's any counting, by the most stars there are to be had.
	static readonly int[] Worst = { 0, 120, 300, 600, 1200, 2400, 6400 };

	/// What the game makes of each thing done.
	static int TroubleOf( Crime crime ) => crime switch
	{
		Crime.HitPed => 5,
		Crime.HitCop => 45,
		Crime.ShootPed => 30,
		Crime.ShootCop => 80,
		Crime.StealCar => 15,
		Crime.RunOverPed => 18,
		Crime.RunOverCop => 80,
		// Reckless, and speeding.
		Crime.Reckless => 10,
		Crime.BurnPed or Crime.BurnCar => 20,
		Crime.BurnCop => 80,
		Crime.ShootHeli => 400,
		_ => 0,
	};

	/// How long it is before anything that no policeman saw gets about, seconds.
	const float News = 0.5f;

	/// How near they'd know a police car that's somebody else's, metres.
	const float KnowsCar = 20f;

	/// Until there's another helicopter after one's been shot down, seconds.
	const float HelicopterEvery = 50f;

	/// A policeman this near sees what's done and is after you for it; one this near keeps you from being forgotten; and those this near join in: metres.
	const float Witness = 14f, Present = 18f, Called = 60f;

	/// Doing the same to the same one again within this long is nothing new, seconds.
	const float SameAgain = 10f;

	/// One player, for one life.
	sealed class Record
	{
		public Guid Id;
		public GameObject Player;
		public float Chaos;
		public int Level;
		public BaseCombatWeapon Gun;
		public Func<bool> Aiming;
		public int Rounds;
		public int Reserve;
		public CarBody Sprayed;
		public int After;
		public bool Busted, WasRiding;
		public float HelicopterAt;
		public readonly Dictionary<(Crime, GameObject), float> Known = new();
		public readonly List<(float When, int Trouble)> Unreported = new();
		public TimeSince SinceBusted, SinceLooked;
		public TimeSince SinceDispatch, SinceDecay, SinceAimed, SinceShot, SinceRose, SinceSpray, SinceWanted;

		public void Add( float trouble )
		{
			int most = On ? Math.Clamp( MostStars, 0, 6 ) : 0;
			if ( most == 0 ) return;
			Chaos = MathF.Min( Chaos + trouble, MathF.Min( Worst[most], most < 6 ? Trouble[most + 1] - 1 : Worst[6] ) );
			Reckon();
		}

		/// At least so many stars.
		public void AtLeast( int stars )
		{
			if ( !On || Level >= stars ) return;
			Chaos = Trouble[Math.Min( stars, MostStars )] + 20f;
			Reckon();
		}

		public void Reckon()
		{
			int now = 0;
			while ( now < 6 && Chaos >= Trouble[now + 1] ) now++;
			if ( now > Level ) { SinceRose = 0; if ( Level == 0 ) SinceWanted = SinceDispatch = 0; }
			Level = now;
		}

		public void Clear()
		{
			Chaos = 0;
			Level = 0;
			Unreported.Clear();
		}
	}

	readonly List<Record> records = new();
	int seen;
	TimeSince sinceSeen;

	internal MapPeds Crowd { get; set; }

	/// This computer's player's stars, 0 to 6.
	public static int Level => CitySession.Current is { } session && session.Stars.TryGetValue( Connection.Local?.Id ?? Guid.Empty, out int stars ) ? stars : 0;

	/// Someone's stars; none for anybody who isn't a player. The host knows.
	internal static int LevelOf( GameObject who ) => Of( who )?.Level ?? 0;

	/// Whoever they're after.
	internal static IEnumerable<GameObject> Suspects => current.IsValid() ? current.records.Where( r => r.Level > 0 && r.Player.IsValid() ).Select( r => r.Player ).ToArray() : Array.Empty<GameObject>();

	/// How many police cars there should be on the way to someone.
	internal static int CarsWanted( GameObject who ) => ByCar[Math.Clamp( LevelOf( who ), 0, 6 )];

	/// How long they've been after someone, seconds.
	internal static float WantedFor( GameObject who ) => Of( who ) is { Level: > 0 } r ? r.SinceWanted : 0f;

	/// Whether as many are after someone as there should be.
	internal static bool EnoughAfter( GameObject who ) => Of( who ) is not { } r || r.After >= OnFoot[r.Level];

	static Record Of( GameObject who )
	{
		if ( !current.IsValid() || !who.IsValid() ) return null;
		foreach ( var r in current.records ) if ( r.Player == who ) return r;
		return null;
	}

	protected override void OnEnabled() => current = this;

	protected override void OnDisabled()
	{
		if ( current != this ) return;
		current = null;
		Viewers.Forget();
	}

	/// A player's done something, to someone. With a policeman there to see it that's a star at least, and at once; otherwise it gets about.
	internal static void Commit( GameObject who, Crime crime, GameObject to = null, bool seen = false )
	{
		if ( !On || Of( who ) is not { Busted: false } r ) return;
		if ( to.IsValid() )
		{
			if ( r.Known.TryGetValue( (crime, to), out float when ) && Time.Now < when + SameAgain ) return;
			if ( r.Known.Count > 60 ) r.Known.Clear();
			r.Known[(crime, to)] = Time.Now;
		}
		int trouble = TroubleOf( crime );
		seen |= crime is Crime.ShootCop or Crime.HitCop or Crime.RunOverCop || current.PoliceWithin( who, Witness );
		if ( !seen ) { if ( trouble > 0 ) r.Unreported.Add( (Time.Now + News, trouble) ); return; }
		r.Add( trouble );
		if ( crime == Crime.ShootCop ) r.AtLeast( 2 );
		else if ( crime != Crime.Reckless ) r.AtLeast( 1 );
	}

	/// One star fewer: paid for.
	internal static void Bribe( GameObject who )
	{
		if ( Of( who ) is not { Level: > 0 } r ) return;
		r.Chaos = r.Level == 1 ? 0f : Trouble[r.Level - 1] + 20f;
		r.Reckon();
	}

	/// How many helicopters there should be after someone.
	internal static int HelicoptersFor( GameObject who ) => LevelOf( who ) switch { >= 5 => 2, >= 3 => 1, _ => 0 };

	/// One's been shot down.
	internal static void HelicopterLost( GameObject who )
	{
		if ( Of( who ) is { } r ) r.HelicopterAt = Time.Now + HelicopterEvery;
	}

	/// What's got about since, and what the police can see for themselves: somebody at the wheel of one of their own cars.
	void Look( Record r )
	{
		for ( int i = r.Unreported.Count - 1; i >= 0; i-- )
			if ( Time.Now >= r.Unreported[i].When ) { r.Add( r.Unreported[i].Trouble ); r.Unreported.RemoveAt( i ); }

		var player = r.Player;
		bool riding = player.Parent.IsValid() && player.Parent != Scene;
		// Caught with a hand on the door.
		if ( riding && !r.WasRiding && r.Level > 0 && !r.Busted && !Flying( player ) )
			foreach ( var ped in Crowd.People )
				if ( ped.IsValid() && ped.Who.Police && ped.OnFeet && ped.Enemy == player && (ped.WorldPosition - player.WorldPosition).Length < 2.2f * Metre ) { Arrest( player, ped ); break; }
		r.WasRiding = riding;

		if ( r.SinceLooked < 1f ) return;
		r.SinceLooked = 0;
		if ( riding && r.Level == 0 && PassengerSeat.CarOf( player ) is { Car: "police" or "enforcer" or "fbicar" or "barracks" or "rhino" } car && !car.Exploded
			&& Crowd.People.Any( p => p.IsValid() && p.Who.Police && p.OnFeet && (p.WorldPosition - player.WorldPosition).Length < KnowsCar * Metre && p.CanSee( player ) ) ) r.AtLeast( 1 );

		int due = HelicoptersFor( player );
		if ( due == 0 || r.Busted || Time.Now < r.HelicopterAt ) return;
		var up = Scene.GetAllComponents<PoliceHelicopter>().Where( h => h.Suspect == player && !h.Falling ).ToList();
		for ( int i = 0; i < due; i++ )
			if ( !up.Any( h => h.Number == i ) ) { PoliceHelicopter.Send( Scene, player, i ); r.HelicopterAt = Time.Now + 8f; break; }
	}

	/// In noclip, for having a look round: nobody can lay hands on that.
	internal static bool Flying( GameObject who ) => who.GetComponents<Component>().Any( c => c.Active && c.GetType().Name == "NoclipMoveMode" );

	bool PoliceWithin( GameObject who, float metres ) => Crowd is not null && Crowd.People.Any( p => p.IsValid() && p.Who.Police && !p.Dead && (p.WorldPosition - who.WorldPosition).Length < metres * Metre );

	/// So many stars at once, for testing: this computer's player, or another.
	public static void Set( int stars, GameObject who = null )
	{
		if ( !current.IsValid() ) return;
		var r = who.IsValid() ? Of( who ) : current.records.FirstOrDefault( r => r.Id == (Connection.Local?.Id ?? Guid.Empty) );
		if ( r is null ) return;
		r.Chaos = stars <= 0 ? 0f : Trouble[Math.Clamp( stars, 0, 6 )] + 20f;
		r.Reckon();
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) { records.Clear(); return; }
		// A new life, a clean slate.
		records.RemoveAll( r => !r.Player.IsValid() );
		foreach ( var viewer in Viewers.Of( Scene ) )
			if ( viewer.Player.IsValid() && Of( viewer.Player ) is null ) records.Add( new Record { Id = viewer.Id, Player = viewer.Player } );
		foreach ( var r in records )
		{
			if ( !On ) r.Clear();
			Respray( r );
			if ( Crowd is null ) continue;
			WatchGun( r );
			Look( r );
			Pursue( r );
			Book( r );
		}
		if ( CitySession.Get( Scene ) is not { } session ) return;
		foreach ( var r in records ) if ( !session.Stars.TryGetValue( r.Id, out int told ) || told != r.Level ) session.Stars[r.Id] = r.Level;
		foreach ( var id in session.Stars.Keys.ToArray() )
			if ( session.Stars[id] != 0 && !records.Any( r => r.Id == id ) ) session.Stars[id] = 0;
	}

	void Pursue( Record r )
	{
		var player = r.Player;
		// Up to one star is forgotten in time, with none of them about. Two and more never are: there's the paint shop.
		if ( r.SinceDecay > 1f )
		{
			r.SinceDecay = 0;
			if ( r.Chaos > 0 && r.Level <= 1 && !PoliceWithin( player, Present ) ) { r.Chaos = MathF.Max( 0f, r.Chaos - 1f ); r.Reckon(); }
		}
		r.After = 0;
		if ( r.Level == 0 || r.Busted ) return;

		// The FBI and the army need some room left by those on the beat.
		int after = 0, beat = r.Level >= 5 ? OnFoot[r.Level] / 2 : OnFoot[r.Level];
		// Those behind a roadblock stay there, and don't count.
		foreach ( var ped in Crowd.People ) if ( ped.IsValid() && ped.Who.Police && !ped.Dead && !ped.Guarding && ped.Enemy == player ) after++;
		foreach ( var ped in Crowd.People )
		{
			// Whoever's on the beat round about, as many as it's worth.
			if ( after >= beat ) break;
			if ( !ped.IsValid() || !ped.Who.Police || ped.Dead || !ped.OnFeet || ped.Fighting || ped.Busy ) continue;
			if ( (ped.WorldPosition - player.WorldPosition).Length > Called * Metre ) continue;
			ped.Fight( player, 25f );
			after++;
		}
		// Too many, with the crews of the cars: those furthest off leave it to the rest.
		if ( after > OnFoot[r.Level] )
			foreach ( var ped in Crowd.People.Where( p => p.IsValid() && p.Who.Police && !p.Dead && !p.Guarding && p.Enemy == player && (p.WorldPosition - player.WorldPosition).Length > 10f * Metre ).OrderByDescending( p => (p.WorldPosition - player.WorldPosition).LengthSquared ).Take( after - OnFoot[r.Level] ).ToList() )
				if ( ped.CallOff() ) after--;
		r.After = after;

		// More on foot only from three stars, once all the cars there should be are on their way, and not after somebody in one.
		bool riding = player.Parent.IsValid() && player.Parent != Scene;
		if ( r.Level > 2 && !riding && after < beat && r.SinceDispatch > 2f )
		{
			r.SinceDispatch = 0;
			if ( !MapTraffic.TrafficOn || Scene.GetAllComponents<MapTraffic>().Any( t => t.Chasing( player ) >= CarsWanted( player ) ) )
				Crowd.MakeAround( "cop", player.WorldPosition, 40f, 60f )?.Fight( player, 40f );
		}
	}

	protected override void OnUpdate()
	{
		int now = Level;
		if ( now > seen ) sinceSeen = 0;
		seen = now;
		if ( seen == 0 || Scene.Camera is not { } camera ) return;

		// The game's row of stars, right up in the corner: black, and those earned lit from the right.
		var hud = camera.Hud;
		var scale = new Vector2( 0.8f, 1.35f );
		bool flash = sinceSeen < 2f && (int)(sinceSeen * 8f) % 2 == 1;
		for ( int i = 0; i < 6; i++ )
		{
			float right = 34f + i * 23f;
			GameFont.Put( hud, ']', right - 1f, 9f, scale, Color.Black );
			if ( i < seen && !flash ) GameFont.Put( hud, ']', right, 8f, scale, Color.FromBytes( 193, 164, 120 ) );
		}
	}

	/// Pay 'n' Spray: a car stopped in or just outside one is mended and painted, and the police lose track of
	/// it. The garages are where the script puts them.
	static void Respray( Record r )
	{
		if ( r.SinceSpray < 0.5f ) return;
		r.SinceSpray = 0;
		if ( PassengerSeat.CarOf( r.Player ) is not { Exploded: false } car ) { r.Sprayed = null; return; }
		var here = car.WorldPosition / Metre;
		bool inside = (GTA3Mount.Current?.SprayShops ?? Array.Empty<BBox>()).Any( b => b.Grow( 5f ).Contains( here ) );
		if ( !inside ) { r.Sprayed = null; return; }
		if ( r.Sprayed == car || (car.GetComponent<Rigidbody>()?.Velocity.Length ?? 0f) > 1.5f * Metre ) return;
		r.Sprayed = car;
		r.Clear();
		// Once, not for everyone in it.
		if ( r.Player.GetComponentInParent<PassengerSeat>() is not null ) return;
		car.Repair();
		car.GetComponent<CarPaintJob>()?.Respray();
		Everyone.Hear( "garage_door_loop", car.WorldPosition, 0.8f, 1f, 30f );
	}

	/// A player's gun: the police hear it, and people mind having it pointed at them, but only down its sights.
	/// Just being looked at by someone who's carrying one is nothing.
	void WatchGun( Record r )
	{
		var held = Culprit.GunOf( r.Player );
		if ( held != r.Gun )
		{
			r.Gun = held;
			r.Rounds = held.IsValid() ? held.Clip1 : 0;
			r.Reserve = held.IsValid() ? held.Ammo1 : 0;
			r.Aiming = held.IsValid() ? GameApi.Getter<bool>( held, "IsAiming" ) : null;
		}
		if ( !held.IsValid() ) return;
		int left = held.Clip1;
		// One without a magazine tells by what's left in all.
		bool fired = held.UsesClips ? left < r.Rounds : held.Ammo1 < r.Reserve;
		r.Reserve = held.Ammo1;
		if ( fired && r.SinceShot > 0.3f )
		{
			r.SinceShot = 0;
			Crowd.Gunfire( r.Player.WorldPosition, r.Player );
		}
		r.Rounds = left;

		if ( r.SinceAimed < 0.15f || r.Aiming?.Invoke() != true || r.Player.GetComponent<PlayerController>() is not { } control ) return;
		r.SinceAimed = 0;
		var eye = control.EyeTransform;
		var hit = Scene.Trace.Sphere( 4f, eye.Position, eye.Position + eye.Rotation.Forward * 30f * Metre ).IgnoreGameObjectHierarchy( r.Player ).WithoutTags( "trigger", "water" ).Run();
		if ( hit.GameObject?.GetComponentInParent<Ped>() is { } ped ) ped.Threatened( r.Player );
	}
}
