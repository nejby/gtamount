using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

// In multiplayer the host makes the city's life: it runs the people, the traffic, the police, the damage and the
// clock, around every player. The others are sent what comes of it, and show it.

/// Someone playing, wherever they are: who, their body (null while they're dead), where they look from and which way, and for how long they've been about.
readonly record struct Viewer( Guid Id, GameObject Player, Vector3 Eye, Vector3 Forward, float Age )
{
	public bool Facing( Vector3 at, float narrow = 0.4f ) => (at - Eye).Normal.Dot( Forward ) > narrow;
}

/// Everyone the host has to keep a city around.
static class Viewers
{
	sealed class Known { public Viewer Last; public float Since, Seen; }

	/// How long the place where someone died is kept going, seconds.
	const float Remember = 20f;

	static List<Viewer> list = new();
	static readonly Dictionary<Guid, Known> known = new();
	static Scene scene;
	static float when = -1f;

	public static List<Viewer> Of( Scene where )
	{
		float now = RealTime.Now;
		if ( where == scene && now == when ) return list;
		if ( where != scene ) known.Clear();
		scene = where;
		when = now;

		Guid me = Connection.Local?.Id ?? Guid.Empty;
		GameObject mine = null;
		foreach ( var player in where.GetAllComponents<PlayerController>() )
		{
			if ( !player.IsProxy ) { mine = player.GameObject; continue; }
			if ( player.Network.Owner is not { } owner ) continue;
			var eye = player.EyeTransform;
			See( owner.Id, player.GameObject, eye.Position, eye.Rotation.Forward, now );
		}
		if ( !Application.IsDedicatedServer && where.Camera is { } camera ) See( me, mine, camera.WorldPosition, camera.WorldRotation.Forward, now );

		// A new one: whoever's going through the last one may ask again.
		list = new();
		foreach ( var (id, one) in known.ToArray() )
		{
			if ( now - one.Seen > Remember || id != me && Connection.Find( id ) is null ) { known.Remove( id ); continue; }
			list.Add( one.Last with { Age = now - one.Since, Player = one.Last.Player.IsValid() ? one.Last.Player : null } );
		}
		return list;
	}

	/// Lets go of a map that's being closed.
	public static void Forget()
	{
		known.Clear();
		list.Clear();
		scene = null;
		when = -1f;
	}

	static void See( Guid id, GameObject player, Vector3 eye, Vector3 forward, float now )
	{
		if ( !known.TryGetValue( id, out var one ) ) known[id] = one = new Known { Since = now };
		// Somewhere else altogether: the streets there have to be filled from nothing.
		else if ( (one.Last.Eye - eye).Length > 100f * DffModelLoader.Scale ) one.Since = now;
		one.Last = new Viewer( id, player, eye, forward, 0f );
		one.Seen = now;
	}

	/// How far the nearest of them is, inches.
	public static float Distance( Scene where, Vector3 at )
	{
		float nearest = float.MaxValue;
		foreach ( var viewer in Of( where ) ) nearest = MathF.Min( nearest, (viewer.Eye - at).Length );
		return nearest;
	}

	/// Whether it's in front of someone who's within so many inches.
	public static bool Facing( Scene where, Vector3 at, float within = float.MaxValue )
	{
		foreach ( var viewer in Of( where ) ) if ( (viewer.Eye - at).Length < within && viewer.Facing( at ) ) return true;
		return false;
	}

	/// Whether a wreck can go: it's lain there for so many seconds, nobody's near, and nobody's looking its way.
	public static bool DoneWith( Scene where, Vector3 at, float age, float life, float near = 60f ) =>
		at.z < -80f * DffModelLoader.Scale || age > life && Distance( where, at ) > near * DffModelLoader.Scale && !Facing( where, at, 250f * DffModelLoader.Scale );

	public static Viewer? Nearest( Scene where, Vector3 at )
	{
		var all = Of( where );
		return all.Count == 0 ? null : all.MinBy( v => (v.Eye - at).LengthSquared );
	}
}

/// Something to be seen for a moment (<see cref="MapParticles"/>). Goes over the network as a number: the game doesn't know a mount's own types.
enum Sight { Blood, Pool, Sparks, Flash, Jet, Splash, Shell }

/// What the host has happen for everybody. Each computer leaves out what's too far from its own player.
static class Everyone
{
	// By way of the session: the game only knows a mount's components, so nothing else in it can be called over the network.

	public static void Hear( string sample, Vector3 at, float volume, float pitch, float range )
	{
		if ( CitySession.Current is { } session ) session.Hear( sample, at, volume, pitch, range );
		else Sfx.Play( sample, at, volume, pitch, range );
	}

	public static void See( Sight what, Vector3 at, Vector3 way, int count )
	{
		if ( CitySession.Current is { } session ) session.See( (int)what, at, way, count );
		else Show( what, at, way, count );
	}

	public static void Show( Sight what, Vector3 at, Vector3 way, int count )
	{
		if ( MapParticles.Current is not { } particles ) return;
		switch ( what )
		{
			case Sight.Blood: particles.Blood( at, way ); break;
			case Sight.Pool: particles.Pool( at ); break;
			case Sight.Sparks: particles.Sparks( at, way, count ); break;
			case Sight.Flash: particles.Flash( at, way ); break;
			case Sight.Jet: particles.Jet( at, way ); break;
			case Sight.Splash: particles.Splash( at, count, 0.6f ); break;
			case Sight.Shell: particles.Shell( at, at + way ); break;
		}
	}
}

/// What everyone in the game shares, apart from what's about on the streets: the clock and the weather, how badly each
/// player is wanted, and which street props are down. One of these is made by the host.
[Hide]
public sealed partial class CitySession : Component, Component.INetworkListener
{
	public static CitySession Current { get; private set; }

	/// The hour, game hours since the start, game minutes a second, and when that was (everyone's Time.Now is the host's).
	[Sync( SyncFlags.FromHost ), Change( nameof( ClockSet ) )] public Vector4 Clock { get; set; }

	/// The host's gta3_hour and gta3_weather.
	[Sync( SyncFlags.FromHost )] public float FixedHour { get; set; } = -1f;
	[Sync( SyncFlags.FromHost )] public int FixedWeather { get; set; } = -1;

	/// Everyone's stars, by their connection.
	[Sync( SyncFlags.FromHost )] public NetDictionary<Guid, int> Stars { get; set; } = new();

	/// The police bribes that have been taken, and when each is back.
	[Sync( SyncFlags.FromHost )] public NetDictionary<int, float> Bribed { get; set; } = new();

	/// Set when the clock's been told anew.
	internal bool ClockTold;

	void ClockSet( Vector4 was, Vector4 now )
	{
		if ( Networking.IsHost ) return;
		ClockTold = true;
	}

	/// The Sandbox game's photo mode can stop time altogether. In a seat, the game's camera then divides by the time that has
	/// passed, none, and is left with a view of nothing (and no sound) for as long as you sit there. So time never quite stops:
	/// this comes after photo mode has had its say each frame, and is too slow to see.
	const float Slowest = 0.0001f;
	IDisposable clockHook;

	void KeepTime()
	{
		if ( Scene.IsValid() && Scene.TimeScale < Slowest ) Scene.TimeScale = Slowest;
	}

	protected override void OnEnabled()
	{
		clockHook?.Dispose();
		clockHook = Scene.AddHook( GameObjectSystem.Stage.PrepareRender, 1000, KeepTime, nameof( CitySession ), "Keeps time from stopping" );
		Current = this;
		if ( Networking.IsHost ) return;
		ClockTold = true;
	}

	protected override void OnDisabled()
	{
		clockHook?.Dispose();
		clockHook = null;
		if ( Current == this ) Current = null;
	}

	GameObject me;
	float turnAt = -1f, faced;

	/// The game only turns the host's own player the way their spawn point faces; whoever's joined starts out
	/// facing east. So each computer turns its own as they appear, unless they've looked round by themselves.
	protected override void OnUpdate()
	{
		UpdateBust();
		if ( me.IsValid() && turnAt < 0f ) return;
		if ( Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy ) is not { } control ) return;
		if ( me != control.GameObject )
		{
			me = control.GameObject;
			faced = control.EyeAngles.yaw;
			turnAt = Time.Now + 0.1f;
			return;
		}
		if ( Time.Now < turnAt ) return;
		turnAt = -1f;
		if ( MathF.Abs( control.EyeAngles.yaw - faced ) > 1f ) return;
		var spawn = Scene.GetAllComponents<SpawnPoint>().MinBy( s => (s.WorldPosition - control.WorldPosition).Length );
		if ( spawn.IsValid() && (spawn.WorldPosition - control.WorldPosition).Length < 2f * DffModelLoader.Scale ) control.EyeAngles = new Angles( 0f, spawn.WorldRotation.Yaw(), 0f );
	}

	/// The host's: made if it isn't there yet.
	internal static CitySession Get( Scene scene )
	{
		if ( Current.IsValid() || !Networking.IsHost ) return Current;
		var go = new GameObject( true, "GTA III session" );
		go.Flags |= GameObjectFlags.NotSaved;
		var session = go.Components.Create<CitySession>();
		if ( Networking.IsActive ) go.NetworkSpawn( new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host, AlwaysTransmit = true } );
		return session;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	public void Hear( string sample, Vector3 at, float volume, float pitch, float range ) => Sfx.Play( sample, at, volume, pitch, range );

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	public void See( int what, Vector3 at, Vector3 way, int count ) => Everyone.Show( (Sight)what, at, way, count );

	// Street props

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Knock( int prop, bool smash, Vector3 velocity, Vector3 point, float mass ) => StreetProps.Current?.Give( prop, smash, velocity, point, mass );

	/// A shop window's been hit, and is cracked.
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Crack( int prop ) => StreetProps.Current?.Crack( prop );

	/// A plane's been hit by a rocket, and another's flying in its place.
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PlaneHit( int plane ) => MapPlanes.Current?.Struck( plane );

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PlaneBack( int plane ) => MapPlanes.Current?.Back( plane );

	/// Where a prop has come to lie.
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Rest( int prop, Vector3 at, Rotation turned )
	{
		if ( !Networking.IsHost ) StreetProps.Current?.LieAt( prop, at, turned );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PutBack( int prop ) => StreetProps.Current?.PutBack( prop );

	/// For someone who's just joined: everything that's down already.
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void CatchUp( int[] props, bool[] smashed, Vector3[] places, Rotation[] turned )
	{
		if ( Networking.IsHost || StreetProps.Current is not { } street ) return;
		for ( int i = 0; i < props.Length; i++ ) street.Down( props[i], smashed[i], places[i], turned[i] );
	}

	void INetworkListener.OnActive( Connection connection )
	{
		if ( !Networking.IsHost || connection == Connection.Local || StreetProps.Current is not { } street ) return;
		var (props, smashed, places, turned) = street.Fallen();
		if ( props.Length == 0 ) return;
		using ( Rpc.FilterInclude( connection ) ) CatchUp( props, smashed, places, turned );
	}
}
