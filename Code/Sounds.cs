using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

/// A sample in the sound bank: where it is in sfx.RAW, its rate, and its loop (bytes; end -1 for none).
public readonly record struct SfxEntry( int Offset, int Size, int Rate, int LoopStart, int LoopEnd )
{
	/// The PC release blanks some of the PlayStation's samples: 64 or 80 samples of silence.
	public bool Blank => Size < 200;

	/// How long it lasts, seconds. s&box's own SoundFile.Duration throws for sounds made from samples.
	public float Length => Rate > 0 ? Size / 2f / Rate : 0f;
}

/// GTA III's sound bank: audio/sfx.SDT, 20-byte entries, and audio/sfx.RAW, the samples back to
/// back (16-bit mono PCM). Samples go by number; <see cref="Names"/> has what the first 459 are
/// (the rest are the pedestrians' voices).
public sealed class SfxBank
{
	public const int FirstVoice = 459;

	public const string TablePath = "audio/sfx.SDT", DataPath = "audio/sfx.RAW";

	readonly BaseFileSystem files;
	public IReadOnlyList<SfxEntry> Entries { get; }

	public SfxBank( BaseFileSystem files )
	{
		this.files = files;
		var table = files.ReadAllBytes( TablePath ).ToArray();
		var entries = new SfxEntry[table.Length / 20];
		for ( int i = 0; i < entries.Length; i++ )
			entries[i] = new SfxEntry( Rw.I32( table, i * 20 ), Rw.I32( table, i * 20 + 4 ), Rw.I32( table, i * 20 + 8 ), Rw.I32( table, i * 20 + 12 ), Rw.I32( table, i * 20 + 16 ) );
		Entries = entries;
	}

	public byte[] Read( in SfxEntry entry )
	{
		using var stream = files.OpenRead( DataPath, FileMode.Open );
		stream.Seek( entry.Offset, SeekOrigin.Begin );
		var data = new byte[entry.Size & ~1];
		stream.ReadExactly( data );
		return data;
	}

	/// A sample's name: what it is, or voice_NNNN.
	public static string NameOf( int index ) => index < Names.Length && Names[index] != "-" ? Names[index] : index < FirstVoice ? $"sfx_{index:0000}" : $"voice_{index:0000}";

	public static readonly string[] Names = (
		"car_horn_jeep car_horn_bmw328 car_horn_bus car_horn_bus2 car_horn_56chev car_horn_pickup car_horn_porsche " +
		"car_horn_truck old_car_door_open old_car_door_close new_car_door_open new_car_door_close truck_door_open " +
		"truck_door_close remote_controlled_car reverse_gear reverse_gear_2 car_starter road_noise skid gravel_skid " +
		"police_siren_slow siren_fast ambulance_siren_slow reverse_warning ice_cream_tune car_alarm_1 air_brakes " +
		"squeaky_brakes tyre_bump train_far train_near footstep_concrete_1 footstep_concrete_2 footstep_concrete_3 " +
		"footstep_concrete_4 footstep_concrete_5 footstep_grass_1 footstep_grass_2 footstep_grass_3 footstep_grass_4 " +
		"footstep_grass_5 footstep_gravel_1 footstep_gravel_2 footstep_gravel_3 footstep_gravel_4 footstep_gravel_5 " +
		"footstep_wood_1 footstep_wood_2 footstep_wood_3 footstep_wood_4 footstep_wood_5 footstep_metal_1 " +
		"footstep_metal_2 footstep_metal_3 footstep_metal_4 footstep_metal_5 footstep_water_1 footstep_water_2 " +
		"footstep_water_3 footstep_water_4 footstep_sand_1 footstep_sand_2 footstep_sand_3 footstep_sand_4 explosion_2 " +
		"explosion_3 colt45_left colt45_right m16_left m16_right ak47_left ak47_right uzi_left uzi_right uzi_end_left " +
		"uzi_end_right sniper_left sniper_right rocket_left rocket_right rocket_fly flamethrower_left " +
		"flamethrower_right flamethrower_start_left flamethrower_start_right shotgun_left shotgun_right pistol_reload " +
		"ak47_reload m16_reload rocket_reload rifle_reload col_tarmac_1 col_tarmac_2 col_tarmac_3 col_tarmac_4 " +
		"col_tarmac_5 col_grass_1 col_gravel_1 col_mud_1 col_garage_door_1 col_car_panel_1 col_car_panel_2 " +
		"col_car_panel_3 col_car_panel_4 col_car_panel_5 col_car_panel_6 col_thick_metal_plate_1 col_scaffold_pole_1 " +
		"col_lamp_post_1 col_hydrant_1 col_metal_chain_fence_1 col_metal_chain_fence_2 col_metal_chain_fence_3 " +
		"col_metal_chain_fence_4 col_ped_1 col_ped_2 col_ped_3 col_ped_4 col_ped_5 col_sand_1 col_wood_crates_1 " +
		"col_wood_crates_2 col_wood_crates_3 col_wood_crates_4 col_wood_bench_1 col_wood_bench_2 col_wood_bench_3 " +
		"col_wood_bench_4 col_wood_solid_1 col_veg_1 col_veg_2 col_veg_3 col_veg_4 col_veg_5 col_container_1 " +
		"col_news_vendor_1 col_news_vendor_2 col_news_vendor_3 col_car_1 col_car_2 col_car_3 col_car_4 col_car_5 " +
		"col_cardboard_1 col_cardboard_2 col_gate scrape_car_1 crate_smash glass_crack glass_smash glass_shard_1 " +
		"glass_shard_2 glass_shard_3 glass_shard_4 ped_on_fire car_on_fire rain pickup_1_left pickup_1_right " +
		"pickup_2_left pickup_2_right pickup_3_left pickup_3_right pickup_error_left pickup_error_right " +
		"bullet_shell_hit_ground_1 bullet_shell_hit_ground_2 bullet_ped bullet_car_1 bullet_car_2 bullet_car_3 " +
		"bullet_car_4 bullet_car_5 bullet_car_6 bullet_wall_1 bullet_wall_2 bullet_wall_3 bat_hit_left bat_hit_right " +
		"fight_1 fight_2 fight_4 fight_5 garage_door_loop countdown arm_bomb - weve_got theres respond_to a_10_1 a_10_2 " +
		"crime_1 crime_2 crime_3 crime_4 crime_5 crime_6 crime_7 crime_8 crime_9 crime_10 crime_11 crime_12 in north " +
		"east south west central - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - " +
		"- - - - - - - - - - - - - - - - - - - - - - - - - heli_1 heli_2 heli_3 phone_ring car_rev_1 car_rev_2 " +
		"car_rev_3 car_rev_4 car_rev_5 car_rev_6 car_rev_7 car_rev_8 car_rev_9 car_rev_10 car_idle_1 car_idle_2 " +
		"car_idle_3 car_idle_4 car_idle_5 car_idle_6 car_idle_7 car_idle_8 car_idle_9 car_idle_10 jumbo_dist_fly " +
		"jumbo_taxi jumbo_whine jumbo_engine jumbo_rumble jumbo_land_wheels police_boat_idle police_boat_accel " +
		"police_boat_thumb_off boat_water_loop boat_splash_1 boat_splash_2 fishing_boat_idle cesna_idle cesna_rev " +
		"car_rain_1 car_rain_2 car_rain_3 car_rain_4 splash_1 ped_crunch_1 ped_crunch_2 headphones wooden_box_smash " +
		"cardboard_box_smash error_fire_rocket_launcher error_fire_rifle tank_turret crane_magnet body_land_and_fall " +
		"body_land bomb_beep timer_beep part_mission_complete start_button_left start_button_right suspension_fast_move " +
		"suspension_slow_move_loop shag_suspension radio_click info car_accel_1 car_after_accel_1 " +
		"car_finger_off_accel_1 car_accel_2 car_after_accel_2 car_finger_off_accel_2 car_accel_3 car_after_accel_3 " +
		"car_finger_off_accel_3 car_accel_4 car_after_accel_4 car_finger_off_accel_4 car_accel_5 car_after_accel_5 " +
		"car_finger_off_accel_5 car_accel_6 car_after_accel_6 car_finger_off_accel_6 car_accel_7 car_after_accel_7 " +
		"car_finger_off_accel_7 car_accel_8 car_after_accel_8 car_finger_off_accel_8 car_accel_9 car_after_accel_9 " +
		"car_finger_off_accel_9 page_change_and_back_left page_change_and_back_right highlight_left highlight_right " +
		"select_left select_right sub_menu_back_left sub_menu_back_right stereo_left stereo_right mono noise_burst_1 " +
		"noise_burst_2 noise_burst_3 error_left error_right train_station_ambience_loop train_station_announce club_1 " +
		"club_2 club_3 club_4 club_5 club_6 club_7 club_8 club_9 club_10 club_11 club_12 club_ragga strip_club_1 " +
		"strip_club_2 workshop_1 piano_bar_1 sawmill_loop sawmill_cut_wood dog_food_factory launderette_loop " +
		"launderette_song_loop restaurant_chinatown restaurant_italy restaurant_generic_1 restaurant_generic_2 " +
		"airport_announcement_1 airport_announcement_2 airport_announcement_3 airport_announcement_4 shop_loop " +
		"shop_till_1 shop_till_2 cinema_bass_1 cinema_bass_2 cinema_bass_3 docks_foghorn home_1 home_2 home_3 home_4 " +
		"home_5 porn_1_loop porn_1_groan_1 porn_1_groan_2 porn_2_loop porn_2_groan_1 porn_2_groan_2 porn_3_loop " +
		"porn_3_groan_1 porn_3_groan_2 police_ball_1 bank_alarm rave_industrial rave_commercial rave_suburban " +
		"rave_commercial_2 club_1_1 club_1_2 club_1_3 club_1_4 club_1_5 club_1_6 club_1_7 club_1_8 club_1_9 explosion_1 " +
		"bridge_open_warning pager ").Split( ' ', StringSplitOptions.RemoveEmptyEntries );
}

/// A sample from the bank as an s&box sound (audio/sfx/name.vsnd), looping where the game's does.
sealed class SfxLoader : ResourceLoader<GTA3Mount>
{
	readonly SfxBank bank;
	readonly SfxEntry entry;

	public SfxLoader( SfxBank bank, SfxEntry entry )
	{
		this.bank = bank;
		this.entry = entry;
	}

	protected override object Load()
	{
		bool loops = entry.LoopEnd > 0;
		return SoundFile.FromPcm( Path, bank.Read( entry ), new SoundFile.PcmOptions
		{
			Channels = 1,
			Rate = (uint)entry.Rate,
			Bits = 16,
			Loop = loops,
			LoopStart = loops ? entry.LoopStart / 2 : -1,
			LoopEnd = loops ? entry.LoopEnd / 2 : 0,
		} );
	}
}

/// Plays the bank's samples in the world.
static class Sfx
{
	const float Metre = DffModelLoader.Scale;

	/// How the game's sounds fade with distance: not at all for the first fifth of the way, so a car's engine is as
	/// loud from the camera behind it as from inside, and then by the square of what's left.
	internal static readonly Curve Fading = new( Enumerable.Range( 0, 11 ).Select( i => i / 10f )
		.Select( t => new Curve.Frame( t, t <= 0.2f ? 1f : MathF.Pow( (1f - t) / 0.8f, 2f ) ) ).ToArray() );

	/// Plays a sample at a place, heard up to <paramref name="range"/> metres away. Null if it's missing or too far.
	public static SoundHandle Play( string name, Vector3 position, float volume = 1f, float pitch = 1f, float range = 60f )
	{
		if ( Game.ActiveScene?.Camera is { } camera && (camera.WorldPosition - position).Length > range * Metre ) return null;
		if ( GTA3Mount.Current?.Sample( name ) is not { } file ) return null;

		var handle = Sound.PlayFile( file, volume, pitch );
		if ( !handle.IsValid() ) return null;
		handle.Position = position;
		handle.Distance = range * Metre;
		handle.Falloff = Fading;
		// The game's sounds go through things. Here a car's own body would be in the way of its engine, seen from behind.
		handle.OcclusionEnabled = false;
		return handle;
	}

	/// One of <paramref name="count"/> takes of a sample, name_1 and up.
	public static string Take( string name, int count ) => $"{name}_{Random.Shared.Next( 1, count + 1 )}";
}

/// A looping sample whose volume and pitch are set every frame: it starts when there's something
/// to hear, eases towards the volume asked for, and stops once silent or out of range.
sealed class SfxVoice
{
	readonly float range, ease;
	string name;
	SoundHandle handle;
	float volume;

	/// <param name="range">How far it carries, metres.</param>
	/// <param name="ease">How fast the volume follows, per second.</param>
	public SfxVoice( string name, float range, float ease = 8f )
	{
		this.name = name;
		this.range = range;
		this.ease = ease;
	}

	public void Update( Vector3 position, float target, float pitch = 1f, string sample = null )
	{
		if ( sample is not null && sample != name )
		{
			Stop();
			name = sample;
		}

		volume = volume.Approach( target, Time.Delta * ease * MathF.Max( 0.15f, MathF.Abs( target - volume ) ) );
		if ( volume < 0.005f && target <= 0f )
		{
			Stop();
			return;
		}

		if ( !handle.IsValid() || !handle.IsPlaying )
		{
			handle = target > 0f && name is not null ? Sfx.Play( name, position, volume, pitch, range ) : null;
			if ( handle is null ) { volume = 0f; return; }
		}

		handle.Position = position;
		handle.Volume = volume;
		handle.Pitch = pitch;
	}

	public void Stop()
	{
		handle?.Stop( 0.05f );
		handle = null;
		volume = 0f;
	}
}

/// One of the game's streamed recordings (audio/*.wav, IMA ADPCM, 32 kHz stereo), decoded a
/// little at a time as it plays, round and round. Heard everywhere, not from a place.
sealed class StreamedAmbience : IDisposable
{
	readonly string path;
	Task<byte[]> loading;
	byte[] data;
	int channels, rate, blockSize, start, blocks, block;
	short[] samples;
	SoundStream stream;
	SoundHandle handle;
	float volume;

	public StreamedAmbience( string path ) => this.path = path;

	/// Eases towards a volume, reading the file the first time it's wanted. Every frame.
	public void Update( float target )
	{
		volume = volume.Approach( target, Time.Delta * 0.4f );
		if ( volume <= 0.001f && target <= 0f )
		{
			Stop();
			return;
		}

		if ( data is null )
		{
			if ( loading is null )
			{
				var host = GTA3Mount.Current;
				if ( host is null ) return;
				loading = GameTask.RunInThreadAsync( () => { try { return host.ReadBytes( path ); } catch ( Exception ) { return Array.Empty<byte>(); } } );
			}
			if ( !loading.IsCompleted ) return;
			data = loading.Result;
			if ( !ReadHeader() ) data = Array.Empty<byte>();
			else block = Random.Shared.Next( blocks );
		}
		if ( blocks == 0 ) return;

		if ( stream is null )
		{
			stream = new SoundStream( rate, channels );
			Fill();
			handle = stream.Play( volume, 1f );
			if ( handle.IsValid() )
			{
				handle.SpacialBlend = 0f;
				handle.DistanceAttenuation = false;
				handle.OcclusionEnabled = false;
				handle.Reverb = 0f;
			}
		}
		else Fill();

		if ( handle.IsValid() ) handle.Volume = volume;
	}

	/// Keeps about a second and a half decoded ahead, so a slow frame isn't heard.
	void Fill()
	{
		int perBlock = samples.Length / channels;
		for ( int i = 0; i < 64 && stream.QueuedSampleCount < rate * 3 / 2 && stream.MaxWriteSampleCount >= perBlock; i++ )
		{
			ImaAdpcm.DecodeBlock( data.AsSpan( start + block * blockSize, blockSize ), channels, samples );
			block = (block + 1) % blocks;
			stream.WriteData( samples.AsSpan() );
		}
	}

	bool ReadHeader()
	{
		if ( data.Length < 44 ) return false;
		bool format = false;
		for ( int at = 12; at + 8 <= data.Length; )
		{
			int size = Rw.I32( data, at + 4 );
			if ( data[at] == 'f' && data[at + 1] == 'm' && data[at + 2] == 't' )
			{
				if ( BitConverter.ToUInt16( data, at + 8 ) != 17 ) return false;
				channels = BitConverter.ToUInt16( data, at + 10 );
				rate = Rw.I32( data, at + 12 );
				blockSize = BitConverter.ToUInt16( data, at + 20 );
				format = channels is 1 or 2 && blockSize > 4 * channels;
			}
			else if ( data[at] == 'd' && data[at + 1] == 'a' && data[at + 2] == 't' && data[at + 3] == 'a' )
			{
				if ( !format ) return false;
				start = at + 8;
				blocks = Math.Min( size, data.Length - start ) / blockSize;
				samples = new short[ImaAdpcm.SamplesPerBlock( blockSize, channels ) * channels];
				return blocks > 0;
			}
			if ( size < 0 ) return false;
			at += 8 + size + (size & 1);
		}
		return false;
	}

	void Stop()
	{
		if ( stream is null ) return;
		handle?.Stop();
		handle = null;
		stream.Dispose();
		stream = null;
	}

	public void Dispose() => Stop();
}

/// Microsoft's IMA ADPCM, as in the game's .wav files: 4 bits a sample in blocks that decode on their own.
public static class ImaAdpcm
{
	static readonly int[] Steps = { 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767 };
	static readonly int[] Changes = { -1, -1, -1, -1, 2, 4, 6, 8 };

	/// Samples per channel in a block: one in the header, two a byte after it.
	public static int SamplesPerBlock( int blockSize, int channels ) => (blockSize - 4 * channels) * 2 / channels + 1;

	/// Decodes a block into interleaved samples: per channel a first sample and step, then 4 bytes a channel in turn.
	public static void DecodeBlock( ReadOnlySpan<byte> block, int channels, Span<short> output )
	{
		for ( int c = 0; c < channels; c++ )
		{
			int value = BitConverter.ToInt16( block[(c * 4)..] );
			int step = Math.Clamp( (int)block[c * 4 + 2], 0, 88 );
			output[c] = (short)value;

			int to = channels + c;
			for ( int at = 4 * channels + c * 4; at + 4 <= block.Length; at += 4 * channels )
			{
				for ( int i = 0; i < 8; i++, to += channels )
				{
					int nibble = (block[at + i / 2] >> (i % 2 * 4)) & 15;
					int size = Steps[step];
					int change = size >> 3;
					if ( (nibble & 1) != 0 ) change += size >> 2;
					if ( (nibble & 2) != 0 ) change += size >> 1;
					if ( (nibble & 4) != 0 ) change += size;
					value = Math.Clamp( (nibble & 8) != 0 ? value - change : value + change, short.MinValue, short.MaxValue );
					step = Math.Clamp( step + Changes[nibble & 7], 0, 88 );
					if ( to < output.Length ) output[to] = (short)value;
				}
			}
		}
	}
}

/// A sound the game's script leaves running somewhere on the map: music from a club's door, a
/// launderette, a sawmill. <paramref name="Samples"/> loop, or, with a <paramref name="Pause"/>
/// (seconds), play one at a time, picked at random, with about that long between.
public sealed record PlacedSound( Vector3 Position, float Range, float Pause, string[] Samples )
{
	/// The looping sounds data/main.scm sets up when a game starts (opcode 018D: x, y, z, sound).
	/// Missions add their own while they run; those come after the main part and are left out, and
	/// so are the adult cinemas'.
	public static List<PlacedSound> Read( ReadOnlySpan<byte> scm )
	{
		var result = new List<PlacedSound>();

		// The file starts with segments, each a jump over itself; the third holds the main part's size.
		int at = 0;
		for ( int i = 0; i < 2 && at + 7 <= scm.Length; i++ ) at = Rw.I32( scm, at + 3 );
		int end = at > 0 && at + 12 <= scm.Length ? Math.Min( scm.Length, Rw.I32( scm, at + 8 ) ) : 0;

		for ( int i = 0; i + 2 < end; i++ )
		{
			if ( scm[i] != 0x8D || scm[i + 1] != 0x01 ) continue;
			int o = i + 2;
			if ( !Number( scm, ref o, true, out var x ) || !Number( scm, ref o, true, out var y ) || !Number( scm, ref o, true, out var z )
				|| !Number( scm, ref o, false, out var id ) ) continue;
			if ( Sound( (int)id ) is not { } sound ) continue;
			// Odd numbers carry far (_L), even ones don't (_S).
			float range = id != 60 && ((int)id & 1) == 1 ? 80f : 40f;
			result.Add( new PlacedSound( new Vector3( x, y, z ), range, sound.Pause, sound.Samples ) );
		}
		return result;
	}

	/// A script argument: a float (type 6, sixteenths) or an integer (1, 4, 5).
	static bool Number( ReadOnlySpan<byte> scm, ref int o, bool real, out float value )
	{
		value = 0;
		if ( o + 5 > scm.Length ) return false;
		switch ( scm[o] )
		{
			case 6 when real: value = BitConverter.ToInt16( scm[(o + 1)..] ) / 16f; o += 3; return true;
			case 5 when !real: value = BitConverter.ToInt16( scm[(o + 1)..] ); o += 3; return true;
			case 4 when !real: value = (sbyte)scm[o + 1]; o += 2; return true;
			case 1 when !real: value = Rw.I32( scm, o + 1 ); o += 5; return true;
			default: return false;
		}
	}

	/// The samples behind a script sound number.
	static (float Pause, string[] Samples)? Sound( int id ) => id switch
	{
		>= 4 and <= 27 => (0f, new[] { $"club_{(id - 4) / 2 + 1}" }),
		28 or 29 => (0f, new[] { "club_ragga" }),
		30 or 31 => (0f, new[] { "strip_club_1" }),
		32 or 33 => (0f, new[] { "strip_club_2" }),
		34 or 35 => (0f, new[] { "workshop_1" }),
		36 or 37 => (0f, new[] { "sawmill_loop" }),
		40 or 41 => (0f, new[] { "launderette_loop", "launderette_song_loop" }),
		42 or 43 => (0f, new[] { "restaurant_chinatown" }),
		44 or 45 => (0f, new[] { "restaurant_italy" }),
		50 or 51 => (12f, new[] { "airport_announcement_1", "airport_announcement_2", "airport_announcement_3", "airport_announcement_4" }),
		58 or 59 => (7f, new[] { "home_1", "home_2", "home_3", "home_4", "home_5" }),
		60 => (0.01f, new[] { "piano_bar_1" }),
		_ => null,
	};

	static string N( float v ) => v.ToString( "0.###", CultureInfo.InvariantCulture );

	/// As text, for a component property: a line each.
	public static string Write( IEnumerable<PlacedSound> sounds ) => string.Join( "\n", sounds.Select( s =>
		$"{N( s.Position.x )} {N( s.Position.y )} {N( s.Position.z )} {N( s.Range )} {N( s.Pause )} {string.Join( " ", s.Samples )}" ) );

	public static List<PlacedSound> Parse( string text )
	{
		var result = new List<PlacedSound>();
		foreach ( var line in (text ?? "").Split( '\n', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var f = line.Trim().Split( ' ' );
			if ( f.Length < 6 ) continue;
			float F( int i ) => float.Parse( f[i], CultureInfo.InvariantCulture );
			result.Add( new PlacedSound( new Vector3( F( 0 ), F( 1 ), F( 2 ) ), F( 3 ), F( 4 ), f[5..] ) );
		}
		return result;
	}
}

/// The map's ambience: the game's city recording (audio/City.wav), giving way to its water one
/// (audio/Water.wav) towards the sea, and the sounds its script places around town
/// (<see cref="PlacedSound"/>).
[Title( "GTA III Ambience" ), Category( "GTA III" ), Icon( "graphic_eq" )]
public sealed class MapSounds : Component
{
	const float Metre = DffModelLoader.Scale;

	/// The placed sounds, as <see cref="PlacedSound.Write"/> gives them (metres).
	[Property, TextArea] public string Sounds { get; set; }

	[Property, Range( 0, 1 )] public float CityVolume { get; set; } = 0.5f;
	[Property, Range( 0, 1 )] public float WaterVolume { get; set; } = 0.6f;
	[Property, Range( 0, 1 )] public float PlacedVolume { get; set; } = 0.6f;

	/// Only the sea is heard this near it, and only the city this far from it, metres.
	[Property] public float WaterNear { get; set; } = 25f;
	[Property] public float WaterFar { get; set; } = 90f;

	StreamedAmbience city, sea;
	List<PlacedSound> placed = new();
	SfxVoice[][] voices = Array.Empty<SfxVoice[]>();
	SoundHandle[] playing = Array.Empty<SoundHandle>();
	float[] next = Array.Empty<float>();

	WaterGrid water;
	TimeSince sinceSea = 10f;
	float nearSea;

	protected override void OnEnabled()
	{
		city = new StreamedAmbience( "audio/City.wav" );
		sea = new StreamedAmbience( "audio/Water.wav" );
		placed = PlacedSound.Parse( Sounds );
		voices = placed.Select( s => s.Pause > 0 ? null : s.Samples.Select( n => new SfxVoice( n, s.Range, 3f ) ).ToArray() ).ToArray();
		playing = new SoundHandle[placed.Count];
		next = new float[placed.Count];
	}

	protected override void OnDisabled()
	{
		city?.Dispose();
		sea?.Dispose();
		foreach ( var set in voices )
			foreach ( var voice in set ?? Array.Empty<SfxVoice>() ) voice.Stop();
		foreach ( var handle in playing ) handle?.Stop();
	}

	protected override void OnUpdate()
	{
		if ( Scene.Camera is not { } camera ) return;
		var ear = camera.WorldPosition / Metre;

		if ( sinceSea > 0.5f )
		{
			sinceSea = 0;
			water ??= WaterGrid.Parse( Scene.GetAllComponents<MapWater>().FirstOrDefault()?.Grid );
			float d = DistanceToSea( ear );
			nearSea = 1f - Math.Clamp( (d - WaterNear) / MathF.Max( 1f, WaterFar - WaterNear ), 0f, 1f );
		}

		city.Update( CityVolume * (1f - nearSea * 0.85f) );
		sea.Update( WaterVolume * nearSea );

		for ( int i = 0; i < placed.Count; i++ )
		{
			var sound = placed[i];
			var at = sound.Position * Metre;
			bool near = (sound.Position - ear).Length < sound.Range;

			if ( voices[i] is { } set )
			{
				foreach ( var voice in set ) voice.Update( at, near ? PlacedVolume : 0f );
				continue;
			}

			if ( !near || playing[i].IsValid() && playing[i].IsPlaying ) continue;
			if ( playing[i] is not null )
			{
				playing[i] = null;
				next[i] = Time.Now + sound.Pause * (sound.Pause < 1f ? 1f : Random.Shared.Float( 0.5f, 1.5f ));
			}
			if ( Time.Now >= next[i] )
				playing[i] = Sfx.Play( sound.Samples[Random.Shared.Next( sound.Samples.Length )], at, PlacedVolume, 1f, sound.Range );
		}
	}

	/// How far the nearest sea block is, metres, up to <see cref="WaterFar"/>; height counts too.
	float DistanceToSea( Vector3 ear )
	{
		if ( water is null ) return float.MaxValue;
		const float size = WaterGrid.CellSize;
		int cx = (int)MathF.Floor( (ear.x - WaterGrid.Origin) / size ), cy = (int)MathF.Floor( (ear.y - WaterGrid.Origin) / size );
		int reach = (int)MathF.Ceiling( WaterFar / size );
		float best = float.MaxValue;
		for ( int x = cx - reach; x <= cx + reach; x++ )
			for ( int y = cy - reach; y <= cy + reach; y++ )
			{
				// Past the grid it's all sea.
				bool inside = x >= 0 && y >= 0 && x < WaterGrid.Cells && y < WaterGrid.Cells;
				int level = inside ? water.Blocks[x, y] : 0;
				if ( level < 0 ) continue;
				float x0 = WaterGrid.Origin + x * size, y0 = WaterGrid.Origin + y * size;
				float dx = MathF.Max( 0, MathF.Max( x0 - ear.x, ear.x - x0 - size ) );
				float dy = MathF.Max( 0, MathF.Max( y0 - ear.y, ear.y - y0 - size ) );
				float dz = MathF.Max( 0, ear.z - (inside ? water.Levels[level] : 0f) );
				best = MathF.Min( best, MathF.Sqrt( dx * dx + dy * dy + dz * dz ) );
			}
		return best;
	}
}
