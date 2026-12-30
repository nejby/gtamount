using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Sandbox;
using Sandbox.Mounting;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace GTA3;

/// A bone's movement in an animation: a turn, and for the waist a shift, at each key time (seconds).
sealed class IfpTrack
{
	public float[] Times;
	public NQuaternion[] Turns;

	/// Metres, from where the bone rests; null for all but the waist.
	public NVector3[] Shifts;

	(int, int, float) At( float time )
	{
		int next = Array.FindIndex( Times, t => t >= time );
		if ( next < 0 ) return (Times.Length - 1, Times.Length - 1, 0f);
		if ( next == 0 ) return (0, 0, 0f);
		float span = Times[next] - Times[next - 1];
		return (next - 1, next, span > 0 ? (time - Times[next - 1]) / span : 0f);
	}

	public NQuaternion Turn( float time )
	{
		var (a, b, t) = At( time );
		return NQuaternion.Slerp( Turns[a], Turns[b], t );
	}

	public NVector3 Shift( float time )
	{
		if ( Shifts is null ) return default;
		var (a, b, t) = At( time );
		return NVector3.Lerp( Shifts[a], Shifts[b], t );
	}
}

/// One of anim/ped.ifp's animations. The file is chunks (a four-letter name and a size, padded to
/// four bytes): ANPK, then for each animation NAME and DGAN, which holds a CPAN per bone: ANIM (the
/// bone's name, how many keys) and its keys, KR00 (turn, time) or KRT0 (turn, shift, time).
sealed class IfpAnimation
{
	public string Name;
	public float Length;
	public readonly Dictionary<string, IfpTrack> Bones = new();

	/// How far it carries its walker forward, metres.
	public float Stride => Bones.TryGetValue( "swaist", out var waist ) && waist.Shifts is { Length: > 1 } s ? s[^1].Y - s[0].Y : 0f;

	/// Part of it, from one frame to another (30 a second). Bones it doesn't move stand as they start in another.
	public IfpAnimation Cut( int from, int to, IfpAnimation under )
	{
		const float Rate = 30f;
		float start = MathF.Min( from / Rate, Length ), end = MathF.Min( to / Rate, Length );
		var part = new IfpAnimation { Name = Name, Length = MathF.Max( end - start, 1f / Rate ) };
		int count = Math.Max( 2, (int)MathF.Round( (end - start) * Rate ) + 1 );
		foreach ( var (bone, track) in Bones )
		{
			var cut = part.Bones[bone] = new IfpTrack { Times = new float[count], Turns = new NQuaternion[count], Shifts = track.Shifts is null ? null : new NVector3[count] };
			for ( int i = 0; i < count; i++ )
			{
				float t = i / (float)(count - 1), at = start + (end - start) * t;
				cut.Times[i] = part.Length * t;
				cut.Turns[i] = track.Turn( at );
				if ( cut.Shifts is not null ) cut.Shifts[i] = track.Shift( at );
			}
		}
		if ( under is not null )
			foreach ( var (bone, track) in under.Bones )
				if ( !part.Bones.ContainsKey( bone ) )
					part.Bones[bone] = new IfpTrack { Times = new[] { 0f }, Turns = new[] { track.Turn( 0f ) }, Shifts = track.Shifts is null ? null : new[] { track.Shift( 0f ) } };
		return part;
	}

	/// Someone lying as another leaves them, jerking as in this one. Two are given, for on the back and on the front: it's the one
	/// that has them the same side up. The game turns them round to how its own lies; this only takes the movement.
	public static IfpAnimation Jolt( IfpAnimation back, IfpAnimation front, IfpAnimation fall )
	{
		const float Rate = 30f;
		static NVector3 Up( IfpAnimation of ) => NVector3.Transform( NVector3.UnitZ, NQuaternion.Conjugate( of.Bones["swaist"].Turn( of.Length ) ) );
		var up = Up( fall );
		var hit = NVector3.Dot( Up( back ), up ) > NVector3.Dot( Up( front ), up ) ? back : front;
		var result = new IfpAnimation { Name = fall.Name, Length = hit.Length };
		int count = Math.Max( 2, (int)MathF.Round( hit.Length * Rate ) + 1 );
		foreach ( var (bone, lying) in fall.Bones )
		{
			var (rest, place) = (lying.Turn( fall.Length ), lying.Shift( fall.Length ));
			hit.Bones.TryGetValue( bone, out var moves );
			var end = moves?.Turn( hit.Length ) ?? NQuaternion.Identity;
			var turned = rest * NQuaternion.Conjugate( end );
			var track = result.Bones[bone] = new IfpTrack { Times = new float[count], Turns = new NQuaternion[count], Shifts = lying.Shifts is null ? null : new NVector3[count] };
			for ( int i = 0; i < count; i++ )
			{
				float time = hit.Length * i / (count - 1);
				track.Times[i] = time;
				// From how they lie, not with a jump.
				float much = MathF.Min( 1f, i / 2f );
				track.Turns[i] = moves is null ? rest : NQuaternion.Slerp( rest, NQuaternion.Normalize( turned * moves.Turn( time ) ), much );
				if ( track.Shifts is not null ) track.Shifts[i] = place + (moves?.Shifts is null ? default : NVector3.Transform( moves.Shift( time ) - moves.Shift( hit.Length ), turned ) * much);
			}
		}
		return result;
	}

	public static Dictionary<string, IfpAnimation> Read( byte[] data )
	{
		var result = new Dictionary<string, IfpAnimation>();
		static int Pad( int n ) => (n + 3) & ~3;
		string Tag( int at ) => Encoding.ASCII.GetString( data, at, 4 );
		int Size( int at ) => BitConverter.ToInt32( data, at + 4 );
		string Text( int at, int length )
		{
			int end = Array.IndexOf( data, (byte)0, at, length );
			return Encoding.ASCII.GetString( data, at, end < 0 ? length : end - at );
		}
		float F( int at ) => BitConverter.ToSingle( data, at );

		if ( data.Length < 24 || Tag( 0 ) != "ANPK" ) return result;
		int at = 8 + 8 + Pad( Size( 8 ) );
		while ( at + 16 < data.Length && Tag( at ) == "NAME" )
		{
			var animation = new IfpAnimation { Name = Text( at + 8, Size( at ) ).ToLowerInvariant() };
			at += 8 + Pad( Size( at ) );
			int end = at + 8 + Size( at );
			int bone = at + 8;
			bone += 8 + Pad( Size( bone ) );
			while ( bone + 8 < end && Tag( bone ) == "CPAN" )
			{
				int info = bone + 8, keys = info + 8 + Pad( Size( info ) );
				int count = BitConverter.ToInt32( data, info + 36 );
				if ( count > 0 && Tag( keys ) is "KR00" or "KRT0" or "KRTS" )
				{
					bool shifts = Tag( keys ) != "KR00";
					int step = Tag( keys ) switch { "KR00" => 20, "KRT0" => 32, _ => 44 };
					var track = new IfpTrack { Times = new float[count], Turns = new NQuaternion[count], Shifts = shifts ? new NVector3[count] : null };
					for ( int i = 0; i < count; i++ )
					{
						int k = keys + 8 + i * step;
						// Turns are stored the other way round, like the map's.
						track.Turns[i] = NQuaternion.Normalize( new NQuaternion( -F( k ), -F( k + 4 ), -F( k + 8 ), F( k + 12 ) ) );
						if ( shifts ) track.Shifts[i] = new NVector3( F( k + 16 ), F( k + 20 ), F( k + 24 ) );
						track.Times[i] = F( k + step - 4 );
					}
					animation.Length = MathF.Max( animation.Length, track.Times[^1] );
					animation.Bones.TryAdd( Text( info + 8, 28 ).ToLowerInvariant(), track );
				}
				bone += 8 + Pad( Size( bone ) );
			}
			result.TryAdd( animation.Name, animation );
			at = at + 8 + Pad( Size( at ) );
		}
		return result;
	}
}

/// A row of default.ide's peds: model, textures, what sort of person, and how they move.
sealed record PedDefinition( int Id, string Name, string Txd, string Type, string Walk, string Stats = null, int Drives = 0 )
{
	/// Which of the seven gangs they're in, from 0, or -1.
	public int Gang => Type.Length == 5 && Type.StartsWith( "GANG" ) ? Type[4] - '1' : -1;
	public bool Police => Type == "COP";

	public bool Woman => Type is "CIVFEMALE" or "PROSTITUTE";

	/// The animations for one of these, by what they're used for.
	public IEnumerable<(string Use, string Animation, bool Loops)> Animations()
	{
		var (walk, run, panic) = Walk switch
		{
			"oldfatman" => ("walk_fatold", "run_fatold", "run_fatold"),
			"fatman" => ("walk_fat", "run_civi", "sprint_panic"),
			"gang1" => ("walk_gang1", "run_gang1", "sprint_panic"),
			"gang2" => ("walk_gang2", "run_gang1", "sprint_panic"),
			"oldman" => ("walk_old", "run_civi", "sprint_panic"),
			"shuffle" => ("walk_shuffle", "run_civi", "sprint_panic"),
			"woman" => ("woman_walknorm", "woman_run", "woman_runpanic"),
			"shopping" => ("woman_walkshop", "woman_run", "woman_runpanic"),
			"busywoman" => ("woman_walkbusy", "woman_run", "woman_runpanic"),
			"sexywoman" => ("woman_walksexy", "woman_run", "woman_runpanic"),
			"oldwoman" => ("woman_walkold", "woman_run", "woman_runpanic"),
			"fatwoman" => ("walk_fat", "woman_run", "woman_runpanic"),
			_ => ("walk_civi", "run_civi", "sprint_panic"),
		};
		yield return ("walk", walk, true);
		yield return ("run", run, true);
		yield return ("panic", panic, true);
		yield return ("idle", Woman ? "woman_idlestance" : "idle_stance", true);
		yield return ("chat", "idle_chat", true);
		yield return ("down_front", "ko_skid_front", false);
		yield return ("down_back", "ko_skid_back", false);
		yield return ("shot_front", "ko_shot_front", false);
		yield return ("up_front", "getup", false);
		yield return ("up_back", "getup_front", false);
		yield return ("drive", "car_sit", true);
		yield return ("boat", "drive_boat", true);

		// Fighting, being hit, and what goes with them.
		yield return ("ready", "fightidle", true);
		foreach ( var (use, animation) in PedBehaviour.FightAnimations ) yield return (use, animation, false);
		yield return ("bat", "weapon_bat_h", false);
		yield return ("stamp", "kick_floor", false);
		yield return ("armed", "idle_armed", true);
		yield return ("run_armed", "run_armed", true);

		// Shooting, in the parts the game plays it in: weapon.dat has the frames. The gun's raised, a part in the
		// middle goes round for as long as it's fired, and the rest lowers it again. Pistols only move the upper body.
		yield return ("aim_hand", "weapon_hgun_body:0-8+idle_armed", false);
		yield return ("hold_hand", "weapon_hgun_body:8-8+idle_armed", true);
		yield return ("fire_hand", "weapon_hgun_body:8-15+idle_armed", false);
		yield return ("fire_uzi", "weapon_hgun_body:8-11+idle_armed", true);
		yield return ("lower_hand", "weapon_hgun_body:15-99+idle_armed", false);
		yield return ("reload_hand", "weapon_hgun_rload:0-99+idle_armed", false);
		yield return ("aim_rifle", "weapon_ak_body:0-12", false);
		yield return ("hold_rifle", "weapon_ak_body:12-12", true);
		yield return ("fire_rifle", "weapon_ak_body:12-14", true);
		yield return ("lower_rifle", "weapon_ak_body:14-99", false);
		yield return ("reload_rifle", "weapon_ak_rload:0-99+weapon_ak_body", false);
		yield return ("aim_pump", "weapon_pump:0-7", false);
		yield return ("hold_pump", "weapon_pump:7-7", true);
		yield return ("fire_pump", "weapon_pump:7-43", false);
		yield return ("lower_pump", "weapon_pump:43-99", false);
		yield return ("arrest", "arrestgun", false);
		yield return ("hit_front", "hit_front", false);
		yield return ("hit_back", "hit_back", false);
		yield return ("hit_left", "hit_l", false);
		yield return ("hit_right", "hit_r", false);
		yield return ("flinch", "shot_partial", false);
		yield return ("fall_front", "kd_front", false);
		yield return ("fall_back", "kd_back", false);
		yield return ("shot_chest", "ko_shot_chest", false);
		yield return ("shot_face", "ko_shot_face", false);
		yield return ("shot_stomach", "ko_shot_stom", false);
		yield return ("shot_behind", "ko_skid_back", false);
		yield return ("hands_up", "handsup", false);
		yield return ("cower", "handscower", false);
		yield return ("duck", "duck_down", false);
		// Only the arms move in this one.
		yield return ("taunt", "fucku:0-99+idle_stance", false);
		yield return ("revive", "cpr", true);

		// Hearing something, and having run from it.
		yield return ("look", "roadcross", false);
		yield return ("tired", "idle_tired", true);

		// A car coming: a leap, a step back, or arms waved at it.
		yield return ("dive", "ev_dive", false);
		yield return ("evade", "ev_step", false);
		yield return ("wave", "idle_taxi", false);

		// Cars: out of one, thrown out of one, and into one; by its left-hand side and its right, and for low ones.
		foreach ( var (side, hand) in new[] { ("l", "lhs"), ("r", "rhs") } )
		{
			yield return ("car_out_" + side, "car_getout_" + hand, false);
			yield return ("car_outlow_" + side, "car_getoutl_" + hand, false);
			yield return ("car_in_" + side, "car_getin_" + hand, false);
			yield return ("car_inlow_" + side, "car_getinl_" + hand, false);
			yield return ("car_jacked_" + side, "car_jacked" + hand, false);
			yield return ("car_jackedlow_" + side, "car_ljacked" + hand, false);
		}
		yield return ("car_outbus_l", "coach_outl", false);
		yield return ("car_outbus_r", "coach_outr", false);
		yield return ("car_crawl", "car_crawloutrhs", false);

		// Hit while lying there, after each way of falling.
		foreach ( var (use, fall) in new[] { ("shot_front", "ko_shot_front"), ("shot_chest", "ko_shot_chest"), ("shot_face", "ko_shot_face"), ("shot_stomach", "ko_shot_stom"), ("shot_behind", "ko_skid_back"),
			("fall_front", "kd_front"), ("fall_back", "kd_back"), ("down_front", "ko_skid_front"), ("down_back", "ko_skid_back") } )
			yield return ("jolt_" + use, "floor_hit>" + fall, false);
	}

	public static List<PedDefinition> Read( string ide )
	{
		var result = new List<PedDefinition>();
		foreach ( var (section, f) in MapText.Lines( ide ) )
			if ( section == "peds" && f.Length >= 6 && int.TryParse( f[0], out var id ) )
				result.Add( new PedDefinition( id, f[1].ToLowerInvariant(), f[2].ToLowerInvariant(), f[3].ToUpperInvariant(), f[5].ToLowerInvariant(), f[4].ToUpperInvariant(),
					f.Length > 6 && int.TryParse( f[6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var drives ) ? drives : 0 ) );
		return result;
	}
}

/// A part of the city, with who's on its streets by day and by night.
sealed class PedZone
{
	public string Name;
	public Vector3 Min, Max;

	/// Night, then day: which row of pedgrp.dat, how many people, and each of the seven gangs' share of them, then the police's, in thousandths.
	public readonly int[] Group = { -1, -1 };
	public readonly int[] Density = { 10, 15 };
	public readonly int[][] Gangs = { new int[8], new int[8] };

	/// The same for the traffic: how many cars, each gang's share, the police's, and each class of car's.
	public readonly int[] CarDensity = { 8, 10 };
	public readonly int[] CarPolice = { 10, 20 };
	public readonly int[][] CarGangs = { new int[7], new int[7] };
	public readonly int[][] CarClasses = { new[] { 500, 0, 0, 400, 0, 0 }, new[] { 500, 0, 0, 400, 0, 0 } };

	/// Which island: 1 Portland, 2 Staunton, 4 Shoreside, or 7 for somewhere in between.
	public int Island = 7;

	public bool Contains( Vector3 p ) => p.x >= Min.x && p.x <= Max.x && p.y >= Min.y && p.y <= Max.y && p.z >= Min.z && p.z <= Max.z;
	public float Volume => (Max.x - Min.x) * (Max.y - Min.y) * (Max.z - Min.z);
}

/// Who walks where: the peds, the game's groups of them (pedgrp.dat) by zone (gta3.zon, and
/// main.scm which says each zone's group and gangs), and the pavements (the paths in the .ide
/// files, twelve nodes to a piece of road, laid out by where the .ipl files put it).
sealed class PedData
{
	public readonly Dictionary<string, PedDefinition> Peds = new();
	public readonly Dictionary<int, PedDefinition> ById = new();
	public readonly List<string[]> Groups = new();
	public readonly List<PedZone> Zones = new();

	/// Where the paths' nodes are, metres, and which lead to which.
	public readonly List<Vector3> Nodes = new();
	public readonly List<List<int>> Links = new();

	/// How near the ends of two pieces' paths have to be to join, metres.
	const float JoinDistance = 4f;

	/// How they all behave.
	public PedBehaviour Behaviour { get; private set; }

	public static PedData Load( GTA3Mount host )
	{
		var data = new PedData { Behaviour = PedBehaviour.Load( host ) };
		foreach ( var ped in PedDefinition.Read( host.ReadText( "data/default.ide" ) ) )
		{
			if ( host.FindModel( ped.Name ) is null ) continue;
			data.Peds.TryAdd( ped.Name, ped );
			data.ById.TryAdd( ped.Id, ped );
		}

		foreach ( var raw in host.ReadText( "data/pedgrp.dat" ).Split( '\n' ) )
		{
			var line = raw.Split( '#' )[0].Trim();
			if ( line.Length > 0 ) data.Groups.Add( line.Split( new[] { ',', ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries ).Select( x => x.ToLowerInvariant() ).ToArray() );
		}

		data.ReadZones( host.ReadText( "data/gta3.zon" ), host.ReadBytes( "data/main.scm" ) );
		data.ReadPaths( host );
		return data;
	}

	static float F( string s ) => float.Parse( s, NumberStyles.Float, CultureInfo.InvariantCulture );

	void ReadZones( string text, byte[] scm )
	{
		foreach ( var (section, f) in MapText.Lines( text ) )
		{
			if ( section != "zone" || f.Length < 9 ) continue;
			var a = new Vector3( F( f[2] ), F( f[3] ), F( f[4] ) );
			var b = new Vector3( F( f[5] ), F( f[6] ), F( f[7] ) );
			Zones.Add( new PedZone { Name = f[0].ToUpperInvariant(), Min = Vector3.Min( a, b ), Max = Vector3.Max( a, b ), Island = (int)F( f[8] ) is >= 1 and <= 3 and var level ? 1 << (level - 1) : 7 } );
		}

		// The script sets these as it starts: 0324 (zone, day, group), 015C (zone, day, people, seven gangs, police),
		// 0152 (zone, day, cars, seven gangs, police, six classes of car).
		foreach ( var zone in Zones )
		{
			// Names are eight bytes, with whatever was there before after their end.
			var name = Encoding.ASCII.GetBytes( zone.Name.Length < 8 ? zone.Name + "\0" : zone.Name[..8] );
			bool people = false, day = false;
			var cars = new bool[2];
			for ( int at = 2; at + 24 < scm.Length; at++ )
			{
				int found = scm.AsSpan( at ).IndexOf( name );
				if ( found < 0 ) break;
				at += found;
				int op = scm[at - 2] | scm[at - 1] << 8;
				if ( op != 0x0324 && op != 0x015C && op != 0x0152 ) continue;
				int read = at + 8;
				var values = new int[op switch { 0x0324 => 2, 0x0152 => 16, _ => 10 }];
				bool good = true;
				for ( int i = 0; i < values.Length && good; i++ ) good = Number( scm, ref read, out values[i] );
				if ( !good || values[0] is not (0 or 1) ) continue;
				if ( op == 0x0324 ) { if ( zone.Group[values[0]] < 0 ) zone.Group[values[0]] = values[1]; continue; }
				if ( op == 0x0152 )
				{
					int time = values[0];
					if ( cars[time] ) continue;
					cars[time] = true;
					zone.CarDensity[time] = values[1];
					for ( int g = 0; g < 7; g++ ) zone.CarGangs[time][g] = values[2 + g];
					zone.CarPolice[time] = values[9];
					for ( int c = 0; c < 6; c++ ) zone.CarClasses[time][c] = values[10 + c];
					continue;
				}
				// The first is how the city starts; later ones are missions'.
				ref bool done = ref values[0] == 1 ? ref day : ref people;
				if ( done ) continue;
				done = true;
				zone.Density[values[0]] = values[1];
				for ( int g = 0; g < 8; g++ ) zone.Gangs[values[0]][g] = values[2 + g];
			}
		}
	}

	/// A script argument: 1 a 32-bit number, 4 an 8-bit one, 5 a 16-bit one.
	static bool Number( byte[] scm, ref int at, out int value )
	{
		value = 0;
		if ( at + 5 > scm.Length ) return false;
		switch ( scm[at] )
		{
			case 1: value = BitConverter.ToInt32( scm, at + 1 ); at += 5; return true;
			case 4: value = (sbyte)scm[at + 1]; at += 2; return true;
			case 5: value = BitConverter.ToInt16( scm, at + 1 ); at += 3; return true;
			default: return false;
		}
	}

	void ReadPaths( GTA3Mount host )
	{
		var ends = new List<(int Node, int Piece)>();
		var closed = host.ClosedAreas( cars: false );
		// Nobody walks about in Portland's harbour. The street past its gate is just outside this.
		if ( Zones.Find( z => z.Name == "PORT_E" ) is { } port ) closed.Add( new BBox( port.Min.WithX( port.Min.x + 7f ), port.Max ) );
		bool Closed( Vector3 at ) => closed.Any( area => area.Contains( at ) );
		int piece = 0;
		foreach ( var path in MapPaths.Read( host, "ped" ) )
		{
			piece++;
			int first = Nodes.Count;
			foreach ( var node in path )
			{
				if ( node.End && !Closed( node.At ) ) ends.Add( (Nodes.Count, piece) );
				Nodes.Add( node.At );
				Links.Add( new List<int>() );
			}
			for ( int i = 0; i < path.Count; i++ )
				if ( path[i].Used && path[i].Next >= 0 && !Closed( path[i].At ) && !Closed( path[path[i].Next].At ) ) Join( first + i, first + path[i].Next );
		}
		foreach ( var (a, b) in MapPaths.Joins( Nodes, ends, JoinDistance ).ToList() ) Join( a, b );
	}

	void Join( int a, int b )
	{
		if ( a == b ) return;
		if ( !Links[a].Contains( b ) ) Links[a].Add( b );
		if ( !Links[b].Contains( a ) ) Links[b].Add( a );
	}

	/// The smallest zone at a place that has people set for it.
	public PedZone ZoneAt( Vector3 metres )
	{
		PedZone best = null;
		foreach ( var zone in Zones )
			if ( zone.Group[1] >= 0 && zone.Contains( metres ) && (best is null || zone.Volume < best.Volume) ) best = zone;
		return best;
	}

	/// The classes of car in default.ide, in the order of the bits that say which of them somebody drives.
	static readonly string[] Classes = { "poorfamily", "richfamily", "executive", "worker", "special", "big", "taxi" };

	/// Who'd be driving a car of a class here: one of the zone's group whose kind has cars like it, never the police or a gang.
	public string Driver( PedZone zone, bool day, string kind )
	{
		int bit = Array.IndexOf( Classes, kind ) is >= 0 and var i ? 1 << i : 1;
		var able = GroupOf( zone, day ).Where( name => Peds.TryGetValue( name, out var ped ) && ped.Gang < 0 && !ped.Police && (ped.Drives & bit) != 0 ).ToArray();
		return able.Length > 0 ? Random.Shared.FromArray( able ) : "male01";
	}

	string[] GroupOf( PedZone zone, bool day )
	{
		int time = day ? 1 : 0;
		int row = zone is null ? 0 : zone.Group[time] >= 0 ? zone.Group[time] : zone.Group[1];
		return Groups[Math.Clamp( row, 0, Groups.Count - 1 )];
	}

	/// Someone who'd be there: one of the zone's gang, or one of its group.
	public PedDefinition Someone( PedZone zone, bool day )
	{
		int time = day ? 1 : 0;
		if ( zone is not null )
		{
			int roll = Random.Shared.Next( 1000 );
			for ( int g = 0; g < 8; g++ )
			{
				roll -= zone.Gangs[time][g];
				if ( roll < 0 && g == 7 ) return Peds.GetValueOrDefault( "cop" );
				if ( roll < 0 && ById.TryGetValue( 10 + g * 2 + Random.Shared.Next( 2 ), out var member ) ) return member;
			}
		}
		var group = GroupOf( zone, day );
		for ( int i = 0; i < 8; i++ )
			if ( Peds.TryGetValue( Random.Shared.FromArray( group ), out var ped ) ) return ped;
		return Peds.GetValueOrDefault( "male02" );
	}
}

/// A person as a model with a skeleton: the .dff is sixteen rigid pieces, each on a frame, so every
/// frame is a bone. Their animations, from ped.ifp, go in by use (walk, run, panic, idle ...). The
/// model stands on its origin, facing s&box's forward.
sealed class PedModelLoader : ResourceLoader<GTA3Mount>
{
	const float Scale = DffModelLoader.Scale;
	const float FrameRate = 30f;

	public PedDefinition Ped { get; }

	/// How fast each of its movements goes, inches a second, once it's loaded.
	public readonly Dictionary<string, float> Speeds = new();

	/// How long each lasts, seconds, and which go round and round.
	public readonly Dictionary<string, float> Lengths = new();
	public readonly HashSet<string> Loops = new();

	/// Where their middle is at the start and the end of the ones played once, inches ahead, left and up of where it is standing: a car's seat, for getting out of it.
	public readonly Dictionary<string, (Vector3 Start, Vector3 End)> Shifts = new();

	readonly Dictionary<string, IfpTrack> tracks = new();

	/// How far one of those has moved them, that many seconds into it.
	public Vector3 ShiftAt( string use, float time ) => tracks.TryGetValue( use, out var track ) ? Along( track.Shift( time ) ) : default;

	/// How far above their feet their middle is, inches: where the game says a person is.
	public float Middle { get; private set; } = 39f;

	List<DffMesh> read;

	public PedModelLoader( PedDefinition ped ) => Ped = ped;

	/// Reads the model ahead of loading it. Any thread.
	internal void Prepare() => read ??= Dff.Read( Host.FindModel( Ped.Name ).ReadData() );

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var data = Host.FindModel( Ped.Name ).ReadData();
		var frames = Dff.Skeleton( data );
		var meshes = read ?? Dff.Read( data );
		read = null;
		if ( frames.Count == 0 || meshes.Count == 0 ) return builder.Create();

		float feet = meshes.SelectMany( m => m.Positions ).Min( p => p.Z );
		var lift = Vector3.Up * -feet * Scale;
		Middle = -feet * Scale;
		var turn = Rotation.FromYaw( -90f );
		builder.AddBone( "root", lift, turn, null );

		// Bones are given to the builder in the model's space, animations' in their parents'.
		var rest = new Transform[frames.Count];
		var placed = new Transform[frames.Count];
		var bones = new Dictionary<string, int>();
		for ( int i = 0; i < frames.Count; i++ )
		{
			var (name, parent, local) = frames[i];
			var q = NQuaternion.Normalize( NQuaternion.CreateFromRotationMatrix( local ) );
			rest[i] = new Transform( new Vector3( local.M41, local.M42, local.M43 ) * Scale, ToSbox( q ) );
			bones.TryAdd( name.ToLowerInvariant(), i );
			placed[i] = (parent < 0 ? new Transform( lift, turn ) : placed[parent]).ToWorld( rest[i] );
			builder.AddBone( name, placed[i].Position, placed[i].Rotation, parent < 0 ? "root" : frames[parent].Name );
		}

		// The head can go: body group "head" is 0 with it on, 1 without. The rest has to be in one too, or neither can be hidden.
		foreach ( var mesh in CreateMeshes( meshes.Where( m => !IsHead( m ) ), bones, lift ) ) builder.AddMesh( mesh, "body", 0 );
		var head = meshes.Where( IsHead ).ToList();
		if ( head.Count > 0 && bones.TryGetValue( Head.ToLowerInvariant(), out int headBone ) )
		{
			var size = BBox.FromPoints( head.SelectMany( m => m.Positions ).Select( p => CarModelLoader.ToSbox( p ) + lift ) );
			(HeadMiddle, HeadSize) = (placed[headBone].PointToLocal( size.Center ), size.Size.z * 0.5f);
		}
		foreach ( var mesh in CreateMeshes( head, bones, lift ) ) builder.AddMesh( mesh, HeadGroup, 0 );
		if ( head.Count > 0 ) builder.AddMesh( Stump( meshes.Find( m => m.FrameName.Equals( "storso", StringComparison.OrdinalIgnoreCase ) ) ?? head[0], bones, lift ), HeadGroup, 1 );
		foreach ( var (use, name, loops) in Ped.Animations() )
			if ( Host.PedAnimation( name ) is { } animation ) Animate( builder, animation, use, loops, frames, rest, new Transform( lift, turn ) );
		return builder.Create();
	}

	internal const string Head = "Shead", HeadGroup = "head";

	static bool IsHead( DffMesh piece ) => piece.FrameName.Equals( Head, StringComparison.OrdinalIgnoreCase );

	/// The middle of the head, in its bone's own space, and how far it reaches, inches.
	public Vector3 HeadMiddle { get; private set; }
	public float HeadSize { get; private set; } = 5f;

	/// The top of the neck, raw, for when there's no head on it: the neck's a part of the chest.
	Mesh Stump( DffMesh chest, Dictionary<string, int> bones, Vector3 lift )
	{
		var top = chest.Positions.Max( p => p.Z );
		var box = BBox.FromPoints( chest.Positions.Where( p => p.Z > top - 0.025f ).Select( p => CarModelLoader.ToSbox( p ) + lift ) );
		var reach = Vector3.Max( box.Size * 0.5f, 1.2f ) + 0.12f;
		var bone = new Color32( (byte)(1 + bones.GetValueOrDefault( chest.FrameName.ToLowerInvariant() )), 0, 0, 0 );
		var vertices = new List<CarVertex>();
		var indices = new List<int>();
		const int Sides = 10;
		for ( int i = 0; i <= Sides; i++ )
		{
			// The middle, and round it.
			var (sin, cos) = i == 0 ? (0f, 0f) : MathF.SinCos( i * MathF.PI * 2f / Sides );
			vertices.Add( new CarVertex
			{
				Position = box.Center.WithZ( i == 0 ? box.Maxs.z + 0.35f : box.Mins.z + 0.1f ) + new Vector3( cos * reach.x, sin * reach.y, 0f ),
				Normal = Vector3.Up,
				Tangent = new Vector4( 1, 0, 0, 1 ),
				TexCoord = new Vector2( 0.5f + cos * 0.2f, 0.55f + sin * 0.2f ),
				BlendIndices = bone,
				BlendWeights = new Color32( 255, 0, 0, 0 ),
			} );
			if ( i > 0 ) indices.AddRange( new[] { 0, i, i % Sides + 1 } );
		}
		var mesh = new Mesh( Materials.Raw );
		mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.Bounds = Room;
		return mesh;
	}

	/// Room for any pose: lying down reaches further than standing.
	static readonly BBox Room = new( new Vector3( -60, -60, -10 ), new Vector3( 60, 60, 85 ) );

	static Rotation ToSbox( NQuaternion q ) => new Rotation( q.X, q.Y, q.Z, q.W );

	/// The game's right, forward and up, metres, as s&box's forward, left and up.
	static Vector3 Along( NVector3 v ) => new Vector3( v.Y, -v.X, v.Z ) * Scale;

	void Animate( ModelBuilder builder, IfpAnimation animation, string use, bool loops, List<(string Name, int Parent, NMatrix Local)> frames, Transform[] rest, Transform root )
	{
		int count = Math.Max( 2, (int)MathF.Round( animation.Length * FrameRate ) + 1 );
		var output = builder.AddAnimation( use, (count - 1) / MathF.Max( animation.Length, 0.01f ) ).WithLooping( loops );
		// Walks carry the walker along: that's left to whoever moves them, at the same speed.
		float stride = loops ? animation.Stride : 0f;
		Lengths[use] = animation.Length;
		if ( loops ) Loops.Add( use );
		else if ( animation.Bones.TryGetValue( "swaist", out var waist ) && waist.Shifts is { Length: > 0 } s ) (Shifts[use], tracks[use]) = ((Along( s[0] ), Along( s[^1] )), waist);
		Speeds[use] = animation.Length > 0 ? stride * Scale / animation.Length : 0f;

		// The builder takes a copy of each.
		var pose = new List<Transform>( frames.Count + 1 );
		for ( int f = 0; f < count; f++ )
		{
			float t = f / (float)(count - 1), time = t * animation.Length;
			pose.Clear();
			pose.Add( root );
			for ( int i = 0; i < frames.Count; i++ )
			{
				var bone = rest[i];
				if ( animation.Bones.TryGetValue( frames[i].Name.ToLowerInvariant(), out var track ) )
				{
					bone.Rotation = ToSbox( track.Turn( time ) );
					if ( track.Shifts is not null )
					{
						var shift = track.Shift( time );
						bone.Position += new Vector3( shift.X, shift.Y - stride * t, shift.Z ) * Scale;
					}
				}
				pose.Add( bone );
			}
			output.AddFrame( pose );
		}
	}

	/// The pieces together, a mesh for each material.
	IEnumerable<Mesh> CreateMeshes( IEnumerable<DffMesh> pieces, Dictionary<string, int> bones, Vector3 lift )
	{
		var parts = new Dictionary<DffMaterial, (List<CarVertex> Vertices, List<int> Indices)>();
		foreach ( var piece in pieces )
		{
			var normals = piece.Normals ?? DffModelLoader.ComputeNormals( piece );
			var bone = new Color32( (byte)(1 + bones.GetValueOrDefault( piece.FrameName.ToLowerInvariant() )), 0, 0, 0 );
			var placed = new Dictionary<(DffMaterial, int), int>();
			for ( int i = 0; i + 2 < piece.Indices.Length; i += 3 )
			{
				int m = i / 3 < piece.TriangleMaterials.Length ? piece.TriangleMaterials[i / 3] : 0;
				var material = m < piece.Materials.Count ? piece.Materials[m] : new DffMaterial( Rgba.White, null, null );
				if ( !parts.TryGetValue( material, out var part ) ) parts[material] = part = (new(), new());
				for ( int c = 0; c < 3; c++ )
				{
					int v = piece.Indices[i + c];
					if ( v >= piece.Positions.Length ) v = 0;
					if ( !placed.TryGetValue( (material, v), out var index ) )
					{
						placed[(material, v)] = index = part.Vertices.Count;
						var n = CarModelLoader.Direction( normals[v] ).Normal;
						var uv = piece.Uvs is { } uvs && v < uvs.Length ? uvs[v] : default;
						part.Vertices.Add( new CarVertex
						{
							Position = CarModelLoader.ToSbox( piece.Positions[v] ) + lift,
							Normal = n,
							Tangent = new Vector4( DffModelLoader.Tangent( new NVector3( n.x, n.y, n.z ) ), 1 ),
							TexCoord = new Vector2( uv.X, uv.Y ),
							BlendIndices = bone,
							BlendWeights = new Color32( 255, 0, 0, 0 ),
						} );
					}
					part.Indices.Add( index );
				}
			}
		}

		foreach ( var (material, (vertices, indices)) in parts )
		{
			var mesh = new Mesh( Materials.Get( Host, Ped.Txd, material ) );
			mesh.CreateVertexBuffer( vertices.Count, vertices.ToArray().AsSpan() );
			mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
			mesh.Bounds = Room;
			yield return mesh;
		}
	}
}
