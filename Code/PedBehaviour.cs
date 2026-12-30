using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

namespace GTA3;

/// What someone's like, a row of data/pedstats.dat: how far they run from trouble (metres), how easily they're
/// frightened, their temper, and how much they mind the law, all 0 to 100; how hard they hit and are hit.
sealed record PedStats( string Name, float FleeDistance, float Fear, float Temper, float Lawful, float Attack, float Weakness, int Flags = 0 )
{
	public static readonly PedStats Ordinary = new( "STAT_STREET_GUY", 17f, 45f, 30f, 30f, 1f, 1f );

	/// Goes to pieces near a gun: hands up and cowering, rather than straight off.
	public bool GunPanic => (Flags & 128) != 0;

	/// Never leaps out of the way: too old for it, or too far gone.
	public bool NoDive => (Flags & 16) != 0;

	/// The player's own row.
	public static PedStats Player = new( "STAT_PLAYER", 0f, 50f, 50f, 50f, 3f, 0.4f );

	/// Doesn't lose their head at a shot: more law-abiding than frightened, and more hot-tempered too.
	public bool Steady => Fear <= Lawful && Temper > Fear;

	/// Whether they'd stand up to someone of a temper, rather than run.
	public bool StandsUpTo( float temper ) => Fear <= 100f - temper;
}

/// One of data/weapon.dat's weapons, as people use them.
sealed record PedWeapon( string Name, bool Gun, float Range, float Damage, int Clip, float Pause, string Model, string Sound, int Sounds, string Use )
{
	/// Where the shot leaves it, metres, in the hand's own space.
	public Vector3 Muzzle { get; init; }

	/// How near they'd rather be to shoot, metres.
	public float Keep => Range / 3f;

	public static readonly PedWeapon Fists = new( "Unarmed", false, 2.8f, 8f, 0, 0.3f, null, "fight", 0, "punch" );
}

/// A blow from data/fistfite.dat: its animation, when in it it lands (seconds), and how hard.
readonly record struct FightMove( string Use, float Lands, float Damage );

/// How the people behave, from the game's own data: pedstats.dat (what they're like), ped.dat (what each kind
/// is afraid of or hostile to), weapon.dat, fistfite.dat, and main.scm for what each gang is armed with.
sealed class PedBehaviour
{
	public readonly Dictionary<string, PedStats> Stats = new();
	public readonly Dictionary<string, HashSet<string>> Threats = new();
	public readonly Dictionary<string, PedWeapon> Weapons = new();
	public readonly List<FightMove> Moves = new();

	/// What each of the seven gangs carries: two, either of which a member may have.
	public readonly PedWeapon[][] GangWeapons = new PedWeapon[7][];

	/// The game's order of weapons, by which the script names them.
	static readonly string[] Order = { "Unarmed", "BaseballBat", "Colt45", "Uzi", "Shotgun", "AK47", "M16", "SniperRifle" };

	static IEnumerable<string[]> Rows( string text )
	{
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw.Split( '#' )[0].Trim();
			if ( line.Length > 0 ) yield return line.Split( new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries );
		}
	}

	static float F( string s ) => float.TryParse( s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0f;

	public static PedBehaviour Load( GTA3Mount host )
	{
		var result = new PedBehaviour();
		foreach ( var f in Rows( host.ReadText( "data/pedstats.dat" ) ) )
			if ( f.Length >= 9 ) result.Stats[f[0]] = new PedStats( f[0], F( f[1] ), F( f[3] ), F( f[4] ), F( f[5] ), F( f[7] ), F( f[8] ), f.Length > 9 ? (int)F( f[9] ) : 0 );
		if ( result.Stats.TryGetValue( "STAT_PLAYER", out var player ) ) PedStats.Player = player;

		HashSet<string> threats = null;
		foreach ( var f in Rows( host.ReadText( "data/ped.dat" ) ) )
		{
			if ( f[0].Equals( "Threat", StringComparison.OrdinalIgnoreCase ) ) threats?.UnionWith( f.Skip( 1 ) );
			else if ( !f[0].Equals( "Avoid", StringComparison.OrdinalIgnoreCase ) ) result.Threats[f[0]] = threats = new HashSet<string>();
		}

		foreach ( var f in Rows( host.ReadText( "data/weapon.dat" ) ) )
		{
			if ( f.Length < 16 ) continue;
			var (model, sound, sounds, use) = f[0] switch
			{
				"Unarmed" => (null, "fight", 0, "punch"),
				"BaseballBat" => ("bat", "bat_hit_left", 0, "bat"),
				"Colt45" => ("colt45", "colt45_left", 0, "hand"),
				"Uzi" => ("uzi", "uzi_left", 0, "hand"),
				"Shotgun" => ("shotgun", "shotgun_left", 0, "pump"),
				"AK47" => ("ak47", "ak47_left", 0, "rifle"),
				"M16" => ("m16", "m16_left", 0, "rifle"),
				_ => ((string)null, (string)null, 0, (string)null),
			};
			if ( use is null ) continue;
			// Pauses between shots, as the animations and the data together make them.
			float pause = f[0] switch { "Uzi" => 0.12f, "AK47" or "M16" => 0.15f, "Shotgun" => 1.25f, "Colt45" => 0.42f, _ => 0.35f };
			result.Weapons[f[0]] = new PedWeapon( f[0], f[1] == "INSTANT_HIT", F( f[2] ), F( f[6] ), (int)F( f[5] ), pause, model, sound, sounds, use ) { Muzzle = new Vector3( F( f[11] ), F( f[12] ), F( f[13] ) ) };
		}

		// Name, first and last frame of the blow landing, ..., animation, how hard.
		foreach ( var f in Rows( host.ReadText( "data/fistfite.dat" ) ) )
			if ( f.Length >= 9 && F( f[8] ) > 0 && MoveUse( f[6] ) is { } use )
				result.Moves.Add( new FightMove( use, F( f[1] ) / 30f, F( f[7] ) ) );
		foreach ( var f in Rows( host.ReadText( "data/fistfite.dat" ) ) )
			if ( f.Length >= 8 && F( f[7] ) > 0 && MoveUse( f[6] ) is { } use && result.Moves.All( m => m.Use != use ) )
				result.Moves.Add( new FightMove( use, F( f[1] ) / 30f, F( f[7] ) ) );

		result.ReadGangs( host.ReadBytes( "data/main.scm" ) );
		return result;
	}

	/// The fighting animations, by what the person's model has them as.
	public static readonly (string Use, string Animation)[] FightAnimations =
	{
		("punch", "punchr"), ("jab", "fightlhook"), ("hook", "fightpunch"), ("kick", "fightkick"), ("longkick", "fightlngkck"),
		("roundhouse", "fightrndhse"), ("knee", "fightknee"), ("headbutt", "fighthead"), ("bodyblow", "fightbodyblow"),
	};

	static string MoveUse( string animation ) => FightAnimations.FirstOrDefault( m => m.Animation.Equals( animation, StringComparison.OrdinalIgnoreCase ) ).Use;

	/// Opcode 0237 (gang, weapon, weapon): the first for each gang is how the city starts.
	void ReadGangs( byte[] scm )
	{
		for ( int at = 0; at + 8 <= scm.Length; at++ )
		{
			if ( scm[at] != 0x37 || scm[at + 1] != 0x02 || scm[at + 2] != 4 || scm[at + 4] != 4 || scm[at + 6] != 4 ) continue;
			int gang = scm[at + 3], one = scm[at + 5], two = scm[at + 7];
			if ( gang > 6 || one >= Order.Length || two >= Order.Length || GangWeapons[gang] is not null ) continue;
			GangWeapons[gang] = new[] { Weapon( one ), Weapon( two ) };
		}
		for ( int g = 0; g < 7; g++ ) GangWeapons[g] ??= new[] { Weapon( 2 ), Weapon( 1 ) };
	}

	PedWeapon Weapon( int index ) => Weapon( Order[index] );
	public PedWeapon Weapon( string name ) => Weapons.GetValueOrDefault( name, PedWeapon.Fists );

	public PedStats StatsOf( PedDefinition who ) => Stats.GetValueOrDefault( who.Stats ?? "", PedStats.Ordinary );

	/// Whether a kind of person is set against another (GANG1 and GANG2) or frightened of something (GUN, EXPLOSION, DEADPEDS).
	public bool Minds( string type, string what ) => Threats.TryGetValue( type, out var set ) && set.Contains( what );

	/// What someone carries.
	public PedWeapon Arm( PedDefinition who, int wanted = 0 )
	{
		if ( who.Gang is >= 0 and < 7 and var gang ) return GangWeapons[gang][Random.Shared.Next( 2 )];
		return who.Name switch
		{
			// The police keep their guns away until somebody's worth two stars.
			"cop" => wanted >= 2 ? Weapon( "Colt45" ) : PedWeapon.Fists,
			"swat" => Weapon( "Uzi" ),
			"fbi" => Weapon( "AK47" ),
			"army" => Weapon( "M16" ),
			"criminal01" or "criminal02" => Random.Shared.Float() < 0.4f ? Weapon( "Colt45" ) : PedWeapon.Fists,
			"taxi_d" or "const1" or "const2" => Random.Shared.Float() < 0.3f ? Weapon( "BaseballBat" ) : PedWeapon.Fists,
			_ => PedWeapon.Fists,
		};
	}
}

/// What the player can be wanted for, and how much trouble it is.
enum Crime { Shot, HitPed, HitCop, ShootPed, ShootCop, StealCar, RunOverPed, RunOverCop, Reckless, BurnPed, BurnCop, BurnCar, ShootHeli }

/// Finds out who's behind things.
static class Culprit
{
	/// The person (somebody's ped, or a player) an object is, belongs to, or is driven by; null if there's nobody.
	public static GameObject Of( GameObject what )
	{
		if ( !what.IsValid() ) return null;
		if ( what.GetComponentInParent<Ped>( true ) is { } ped ) return ped.GameObject;
		if ( what.GetComponentInParent<PlayerController>( true ) is { } player ) return player.GameObject;
		return what.GetComponentInParent<Rigidbody>( true )?.GetComponentInChildren<PlayerController>( true )?.GameObject;
	}

	public static bool IsPlayer( GameObject who ) => who.IsValid() && who.GetComponent<PlayerController>( true ) is not null;

	/// A gun in a player's hands, or null.
	public static BaseCombatWeapon GunOf( GameObject who )
	{
		if ( !who.IsValid() ) return null;
		foreach ( var weapon in who.GetComponentsInChildren<BaseCombatWeapon>() )
			if ( weapon.Active && (weapon.UsesClips || weapon.UsesAmmo) ) return weapon;
		return null;
	}
}
