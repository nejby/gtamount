using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;
using Sandbox.Mounting;
using NVector3 = System.Numerics.Vector3;

namespace GTA3;

/// One of the game's weapons as something for a player to use. It's made of one of the Sandbox game's own, which has the shooting,
/// the ammunition, the hands and their animations, given the game's model, sounds and numbers (data/weapon.dat).
/// Places on the model are in the hand's own space, as the game has it, inches.
sealed record PlayerWeapon( string Name, string Row, string Title )
{
	/// The Sandbox weapon it works like, and the one it's held like.
	public string Body { get; init; }
	public string Hands { get; init; }

	/// Where the hand goes, and the line of the barrel: from the back of it to where the shot comes out.
	public Vector3 Grip { get; init; }
	public Vector3 Back { get; init; }
	public Vector3 Muzzle { get; init; }

	/// What's up on it. For what's held upright this is exact, and the barrel is only which way it faces.
	public Vector3 Top { get; init; } = Vector3.Up;
	public bool Upright { get; init; }

	public string Icon { get; init; }

	/// What its ammunition is called. Each has a kind of its own, as in the game, and there's room for as much as there.
	public string Ammo { get; init; }
	public string AmmoFile => Rounds > 0 ? $"weapons/{Name}.ammo" : null;
	public const int MostRounds = 99999;
	public string HoldType { get; init; }

	/// What's picked up with it (the game's shops sell as much), and what it holds at a time: none for all there is.
	public int Rounds { get; init; }
	public int Clip { get; init; }

	/// Seconds between shots: the part of the animation the game repeats for each, at its 30 frames a second.
	public float Pause { get; init; }
	public float Reload { get; init; }

	/// The shot's sample, how loud, and how far it's heard (metres); the reload's, and the rate it's played at (0 for its own).
	public string Sound { get; init; }
	public float Volume { get; init; }
	public float Heard { get; init; }
	public string ReloadSound { get; init; }
	public int ReloadRate { get; init; }

	/// For what sees to its next round itself: how long before it's ready again that's heard, seconds.
	public float ReloadHeard { get; init; }

	/// Whether it fires from a muzzle of its own. With no clip, it's fed from all there is, and there's nothing to reload.
	public bool Barrel => Clip > 0 || Name is "shotgun" or "sniper" or "rocket" or "flame";

	public string File => new( Title.ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '_' ).ToArray() );
	public string ModelFile => $"weapons/held/{Name}.vmdl";

	public static readonly PlayerWeapon[] All =
	{
		new( "bat", "BaseballBat", "Baseball Bat" ) { Body = "crowbar", Hands = "crowbar", Grip = new( 1.7f, 0.95f, -3.7f ), Back = new( 0.98f, 1.07f, -7.26f ), Muzzle = new( 7.78f, -0.12f, 26.47f ), Top = new( 6.8f, -1.19f, 33.7f ), Upright = true, Icon = "bat" },
		new( "colt45", "Colt45", "Colt 45" ) { Body = "colt1911", Hands = "colt1911", Grip = new( 2.7f, 0.65f, -0.2f ), Back = new( 1.2f, 0.71f, 2.3f ), Muzzle = new( 10.8f, 0.01f, 3.18f ), Icon = "pistol",
			Rounds = 45, Clip = 12, Pause = 0.27f, Reload = 1f, Sound = "colt45_left", Volume = 0.9f, Heard = 50f, ReloadSound = "pistol_reload" },
		new( "uzi", "Uzi", "Uzi" ) { Body = "m4a1", Hands = "colt1911", HoldType = "pistol_two_handed", Grip = new( 3.6f, 0.33f, -0.8f ), Back = new( -0.76f, 0.65f, 3.03f ), Muzzle = new( 9.49f, -0.06f, 3.2f ), Icon = "uzi",
			Rounds = 125, Clip = 25, Pause = 0.13f, Reload = 1f, Sound = "uzi_left", Volume = 0.75f, Heard = 80f, ReloadSound = "m16_reload", ReloadRate = 39243 },
		new( "shotgun", "Shotgun", "Shotgun" ) { Body = "shotgun", Hands = "shotgun", Grip = new( 2.5f, 0.25f, -0.9f ), Back = new( 4.27f, 0.03f, 3.8f ), Muzzle = new( 31.8f, -3.42f, 3.8f ), Icon = "shotgun",
			Rounds = 25, Pause = 1.23f, Sound = "shotgun_left", Volume = 1f, Heard = 60f },
		new( "ak47", "AK47", "AK 47" ) { Body = "m4a1", Hands = "m4a1", Grip = new( 2.3f, 0.8f, -0.9f ), Back = new( 3.6f, 0.66f, 2.1f ), Muzzle = new( 25.1f, -1.87f, 3.4f ), Icon = "ak47",
			Rounds = 150, Clip = 30, Pause = 0.1f, Reload = 1.5f, Sound = "ak47_left", Volume = 0.75f, Heard = 80f, ReloadSound = "ak47_reload" },
		new( "m16", "M16", "M 16" ) { Body = "m4a1", Hands = "m4a1", Grip = new( 2.5f, 0.7f, 0.5f ), Back = new( 4.6f, 0.42f, 3.95f ), Muzzle = new( 29.2f, -2.59f, 5.38f ), Icon = "m16",
			Rounds = 300, Clip = 60, Pause = 0.067f, Reload = 1.5f, Sound = "m16_left", Volume = 0.75f, Heard = 80f, ReloadSound = "m16_reload" },
		new( "sniper", "SniperRifle", "Sniper Rifle" ) { Body = "sniper", Hands = "sniper", Grip = new( -0.3f, 1.1f, 1.3f ), Back = new( 3.8f, 0.43f, 3.3f ), Muzzle = new( 30.3f, -3.55f, 3.55f ), Icon = "sniper",
			Rounds = 25, Pause = 1.4f, Sound = "sniper_left", Volume = 1f, Heard = 60f, ReloadSound = "rifle_reload", ReloadHeard = 0.423f },
		new( "rocket", "RocketLauncher", "Rocket Launcher" ) { Body = "rpg", Hands = "rpg", Ammo = "Rockets", Grip = new( 3f, 0.2f, 0.3f ), Back = new( -2.4f, 4.5f, 30.8f ), Muzzle = new( 10.1f, -1.17f, -9.5f ), Top = Vector3.Forward, Icon = "rocket",
			Rounds = 5, Pause = 1.2f, Sound = "rocket_left", Volume = 0.85f, Heard = 90f, ReloadSound = "rocket_reload", ReloadHeard = 0.4f },
		new( "flame", "FlameThrower", "Flamethrower" ) { Body = "m4a1", Hands = "m4a1", Ammo = "Flamethrower Fuel", Grip = new( 2.3f, 0.5f, 0.3f ), Back = new( 5f, 0.35f, 4.1f ), Muzzle = new( 30.8f, -2.26f, 3.92f ), Icon = "flame",
			Rounds = 250, Pause = 0.1f },
		new( "grenade", "Grenade", "Grenade" ) { Body = "grenade", Hands = "grenade", Ammo = "Grenades", Grip = new( 3.3f, 1.4f, -0.1f ), Back = new( 0f, 1.4f, 0f ), Muzzle = new( 3.3f, 1.4f, 0f ), Upright = true, Icon = "grenade", Rounds = 5 },
		new( "molotov", "Molotov", "Molotov Cocktail" ) { Body = "grenade", Hands = "grenade", Ammo = "Molotov Cocktails", Grip = new( 3.1f, 0.87f, 2f ), Back = new( 0f, 0.87f, 2f ), Muzzle = new( 3.1f, 0.87f, 2f ), Top = new( -1.35f, 0f, 11.3f ), Upright = true, Icon = "molotov", Rounds = 5 },
	};

	/// The palm of the right hand: from the bone the held model is on, and from the bone the first person hands hold.
	public (Vector3 Held, Vector3 Viewed) Palm => Hands switch
	{
		"colt1911" => (new( -1.3f, 0f, -1f ), new( -0.5f, 0f, -2f )),
		"m4a1" => (new( -1f, 0f, -2.3f ), new( -2.8f, 0f, -3f )),
		"shotgun" => (new( -3.6f, 0f, -2.8f ), new( -2.4f, 0f, -3.9f )),
		"sniper" => (new( -3.5f, 0f, -1.7f ), new( -2.8f, 0f, -1.6f )),
		"rpg" => (new( -1.8f, 0f, -5f ), new( 13f, -1f, -7.5f )),
		"crowbar" => (new( 0f, 0f, -1f ), new( 0f, 0f, -4.4f )),
		_ => (new( 0f, 0f, 1.9f ), new( 0f, 0f, 0.5f )),
	};

	/// Turns the model so the barrel points straight ahead.
	Rotation Straight
	{
		get
		{
			var ahead = (Muzzle - Back).Normal;
			if ( Upright ) ahead = (Vector3.Forward - Top.Normal * Top.Normal.x).Normal;
			return Rotation.LookAt( ahead, Top.Normal ).Inverse;
		}
	}

	/// Where the shot comes out of the model as it's held: with the grip at its middle and the barrel straight ahead.
	public Vector3 MuzzleHeld => Straight * (Muzzle - Grip);

	/// Moves the game's model so.
	public List<DffMesh> Hold( List<DffMesh> meshes )
	{
		var turn = Straight;
		NVector3 Turned( NVector3 v ) { var r = turn * new Vector3( v.X, v.Y, v.Z ); return new NVector3( r.x, r.y, r.z ); }
		var grip = new NVector3( Grip.x, Grip.y, Grip.z ) / DffModelLoader.Scale;
		return meshes.Select( m => new DffMesh
		{
			FrameName = m.FrameName, Uvs = m.Uvs, Colours = m.Colours, Indices = m.Indices, TriangleMaterials = m.TriangleMaterials, Materials = m.Materials,
			Positions = m.Positions.Select( p => Turned( p - grip ) ).ToArray(),
			Normals = m.Normals?.Select( Turned ).ToArray(),
		} ).ToList();
	}
}

public partial class GTA3Mount
{
	readonly Dictionary<string, string> weaponFiles = new();

	/// Where one of the weapons' models, prefabs, sounds or kinds of ammunition is.
	internal string WeaponFile( string name ) => weaponFiles.GetValueOrDefault( name );

	/// One of the weapons' sounds or kinds of ammunition. Asked of the library, which is what makes it known by its path. Main thread.
	internal T WeaponResource<T>( string name ) where T : GameResource =>
		ResourceLibrary.LoadAsync<T>( WeaponFile( name ) ?? name ) is { IsCompletedSuccessfully: true } found ? found.Result : null;

	/// One of data/weapon.dat's rows: its reach and how wide it is (metres), and how hard it hits.
	internal (float Range, float Radius, float Damage) WeaponRow( string name )
	{
		static float F( string s ) => float.TryParse( s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f ) ? f : 0f;
		foreach ( var line in ReadText( "data/weapon.dat" ).Split( '\n' ) )
			if ( line.Split( new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries ) is { Length: > 8 } f && f[0] == name ) return (F( f[2] ), MathF.Max( 0f, F( f[8] ) ), F( f[6] ));
		return (30f, 0f, 20f);
	}

	/// The weapons for players: on the spawn menu's weapons page. Each is three prefabs (the weapon, what others see
	/// in its holder's hand, and what the holder does) and its sounds.
	void AddPlayerWeapons( MountContext context, Func<string, List<DffMesh>> meshes )
	{
		void Add( MountContext to, ResourceType type, string path, ResourceLoader loader )
		{
			to.Add( type, path, loader );
			weaponFiles[path] = loader.Path;
			if ( type == ResourceType.PrefabFile ) prefabLoaders.Add( loader );
		}

		Add( context, ResourceType.PrefabFile, "weapons/parts/flames.prefab", new FlamesLoader() );
		foreach ( var weapon in PlayerWeapon.All )
		{
			models[$"held_{weapon.Name}"] = new DffModelLoader( weapon.Name, () => weapon.Hold( meshes( weapon.Name ) ) ) { Hull = true };
			context.Add( ResourceType.Model, weapon.ModelFile, models[$"held_{weapon.Name}"] );
			weaponFiles[weapon.ModelFile] = models[$"held_{weapon.Name}"].Path;
			if ( weapon.AmmoFile is not null ) Add( context, ResourceType.GameResource, weapon.AmmoFile, new AmmoLoader( weapon.Ammo ?? $"{weapon.Title} Ammo", PlayerWeapon.MostRounds ) );
			if ( weapon.Sound is not null ) Add( context, ResourceType.GameResource, $"weapons/sounds/{weapon.Name}.sound", new WeaponSoundLoader( weapon.Sound, weapon.Volume, weapon.Heard, 0 ) );
			if ( weapon.ReloadSound is not null ) Add( context, ResourceType.GameResource, $"weapons/sounds/{weapon.Name}_reload.sound", new WeaponSoundLoader( weapon.ReloadSound, 0.75f, 30f, weapon.ReloadRate ) );
			Add( context, ResourceType.PrefabFile, $"weapons/parts/{weapon.Name}_wm.prefab", new HeldWeaponLoader( weapon, false ) );
			Add( context, ResourceType.PrefabFile, $"weapons/parts/{weapon.Name}_vm.prefab", new HeldWeaponLoader( weapon, true ) );
			if ( weapon.Body is "grenade" or "rpg" ) Add( context, ResourceType.PrefabFile, $"weapons/parts/{weapon.Name}_thrown.prefab", new ThrownLoader( weapon ) );
			var prefab = new WeaponLoader( weapon );
			prefab.Tags.Add( "weapon" );
			Add( context, ResourceType.PrefabFile, $"weapons/{weapon.File}.prefab", prefab );
		}
		var missile = models["held_missile"] = new DffModelLoader( "rocket", () => meshes( "missile" ) );
		context.Add( ResourceType.Model, "weapons/held/missile.vmdl", missile );
		weaponFiles["weapons/held/missile.vmdl"] = missile.Path;
	}
}

/// A kind of ammunition. The Sandbox game's own won't do: it stops at 6 rockets, 4 grenades and 40 shells.
sealed class AmmoLoader( string title, int most ) : ResourceLoader<GTA3Mount>
{
	protected override object Load() => new BaseAmmoResource { Title = title, MaxReserve = most };
}

/// A sample as something a weapon can be given to play.
sealed class WeaponSoundLoader( string sample, float volume, float range, int rate ) : ResourceLoader<GTA3Mount>
{
	protected override object Load()
	{
		float pitch = rate > 0 && Host.SampleRate( sample ) is > 0 and var own ? rate / (float)own : 1f;
		return new SoundEvent
		{
			Sounds = new List<SoundFile> { Host.Sample( sample ) },
			Volume = new RangedFloat( volume ),
			Pitch = new RangedFloat( pitch * 0.97f, pitch * 1.03f ),
			Distance = range * DffModelLoader.Scale,
			Falloff = Sfx.Fading,
		};
	}
}

/// A prefab made from one of the Sandbox game's.
abstract class CopiedPrefabLoader : ResourceLoader<GTA3Mount>
{
	PrefabFile built;

	protected abstract string Source { get; }
	protected virtual string Title => null;
	protected abstract void Change( GameObject root );

	protected override object Load()
	{
		GTA3Mount.ExposeTypes();
		if ( Source is not null && GameObject.GetPrefab( Source ) is null ) return null;
		var builder = new PrefabBuilder().WithName( Path );
		if ( Title is not null ) builder = builder.WithMetadata( "Title", Title );
		using ( builder.Scope() )
		{
			var root = Source is null ? new GameObject( true ) : GameObject.GetPrefab( Source ).Clone();
			root.BreakFromPrefab();
			Change( root );
		}
		return built = builder.Create();
	}

	protected override void Shutdown()
	{
		if ( built is not null ) PrefabBuilder.Destroy( built );
		built = null;
		base.Shutdown();
	}

	/// Another of the weapons' prefabs.
	protected GameObject Prefab( string file )
	{
		var path = Host.WeaponFile( file );
		return path is not null && PrefabFile.Load( path ) is not null ? GameObject.GetPrefab( path ) : null;
	}

	protected static void Set( object target, string name, object value )
	{
		if ( GameApi.Property( target, name ) is { CanWrite: true } property ) property.SetValue( target, value );
		else Log.Warning( $"GTA III weapons: {target?.GetType().Name} has no {name}" );
	}

	/// Where the shot comes out, and the empty case: the model's own, as it has no bones for them.
	protected static void Ends( BaseWeaponModel held, GameObject model, PlayerWeapon weapon )
	{
		var muzzle = new GameObject( model, true, "barrel" );
		muzzle.LocalPosition = weapon.MuzzleHeld;
		var eject = new GameObject( model, true, "breech" );
		eject.LocalPosition = new Vector3( MathF.Min( 4f, weapon.MuzzleHeld.x * 0.4f ), -0.6f, weapon.MuzzleHeld.z );
		if ( held.ShellEjectGameObject.IsValid() ) eject.LocalRotation = held.WorldRotation.Inverse * held.ShellEjectGameObject.WorldRotation;
		held.MuzzleGameObject = muzzle;
		held.ShellEjectGameObject = eject;
	}
}

/// The weapon in its holder's hand: as others see it, or in the first person.
sealed class HeldWeaponLoader( PlayerWeapon weapon, bool firstPerson ) : CopiedPrefabLoader
{
	protected override string Source => $"weapons/{weapon.Hands}/{weapon.Hands}_{(firstPerson ? "vm" : "wm")}.prefab";

	protected override void Change( GameObject root )
	{
		var held = root.GetComponent<BaseWeaponModel>( true );
		var theirs = held.Renderer.IsValid() ? held.Renderer : root.GetComponentInChildren<SkinnedModelRenderer>( true );
		var model = Model.Load( Host.WeaponFile( weapon.ModelFile ) );
		GameObject ours;
		if ( firstPerson )
		{
			// The hands go by the bones of the Sandbox weapon, which stays, unseen: ours is on the bone they hold.
			theirs.CreateBoneObjects = true;
			var bone = theirs.GetBoneObject( "weapon_root_children" ) ?? theirs.GetBoneObject( "weapon_root" ) ?? theirs.GameObject;
			ours = new GameObject( bone, true, weapon.Name );
			ours.LocalPosition = weapon.Palm.Viewed;
			var seen = ours.AddComponent<SkinnedModelRenderer>();
			seen.Model = model;
			seen.UseAnimGraph = false;
			seen.RenderType = ModelRenderer.ShadowRenderType.Off;
			seen.RenderOptions.Game = theirs.RenderOptions.Game;
			seen.RenderOptions.Overlay = theirs.RenderOptions.Overlay;
			foreach ( var other in root.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( other == seen || other is SkinnedModelRenderer { BoneMergeTarget: not null } ) continue;
				other.RenderOptions.Game = false;
				other.RenderOptions.Overlay = false;
			}

			var reload = new JsonArray();
			if ( weapon.ReloadSound is not null )
				reload.Add( new JsonObject { ["Time"] = 0.1f, ["Sound"] = Host.WeaponResource<SoundEvent>( $"weapons/sounds/{weapon.Name}_reload.sound" )?.ResourcePath } );
			if ( GameApi.Property( held, "ReloadSoundEvents" ) is { } sounds ) sounds.SetValue( held, Json.FromNode( reload, sounds.PropertyType ) );
		}
		else
		{
			foreach ( var child in theirs.GameObject.Children.ToList() ) child.DestroyImmediate();
			ours = theirs.GameObject;
			theirs.Model = model;
			theirs.UseAnimGraph = false;
			theirs.LocalPosition = weapon.Palm.Held;
			theirs.LocalRotation = Rotation.Identity;
			theirs.LocalScale = Vector3.One;
		}

		if ( weapon.Barrel ) Ends( held, ours, weapon );
		if ( weapon.Name is not "flame" ) return;
		held.MuzzleEffect = Prefab( "weapons/parts/flames.prefab" );
		held.EjectBrass = null;
		held.TracerEffect = null;
	}
}

/// The weapon itself, as it's spawned, dropped and picked up.
sealed class WeaponLoader( PlayerWeapon weapon ) : CopiedPrefabLoader
{
	const float Metre = DffModelLoader.Scale;

	protected override string Source => $"weapons/{weapon.Body}/{weapon.Body}.prefab";
	protected override string Title => weapon.Title;

	protected override void Change( GameObject root )
	{
		root.AddComponent<GameWeapon>().Weapon = weapon.Name;
		var model = Model.Load( Host.WeaponFile( weapon.ModelFile ) );
		root.GetComponent<ModelCollider>( true ).Model = model;
		// The round ones would roll about for ever.
		if ( root.GetComponent<Rigidbody>( true ) is { } body ) body.AngularDamping = 2f;
		if ( root.GetComponentInChildren<BaseWeaponModel>( true ) is { } dropped )
		{
			var seen = dropped.Renderer.IsValid() ? dropped.Renderer : dropped.GetComponentInChildren<SkinnedModelRenderer>( true );
			foreach ( var child in seen.GameObject.Children.ToList() ) child.DestroyImmediate();
			seen.Model = model;
			seen.UseAnimGraph = false;
			seen.LocalTransform = Transform.Zero;
			if ( weapon.Barrel ) Ends( dropped, seen.GameObject, weapon );
			if ( weapon.Name == "flame" ) (dropped.MuzzleEffect, dropped.EjectBrass, dropped.TracerEffect) = (Prefab( "weapons/parts/flames.prefab" ), null, null);
		}
		else foreach ( var renderer in root.GetComponentsInChildren<ModelRenderer>( true ) ) renderer.Model = model;

		var gun = root.GetComponent<BaseCombatWeapon>( true );
		gun.DisplayName = weapon.Title;
		if ( Texture.Load( $"mount://gta3/models/txd/hud.txd/{weapon.Icon}.vtex" ) is { } icon ) gun.DisplayIcon = icon;
		gun.WorldModelPrefab = Prefab( $"weapons/parts/{weapon.Name}_wm.prefab" );
		gun.ViewModelPrefab = Prefab( $"weapons/parts/{weapon.Name}_vm.prefab" );
		if ( weapon.HoldType is not null ) gun.HoldType = weapon.HoldType;
		if ( weapon.AmmoFile is not null ) gun.PrimaryAmmoType = Host.WeaponResource<BaseAmmoResource>( weapon.AmmoFile );
		if ( weapon.Rounds > 0 ) gun.StartingAmmo = weapon.Rounds;
		gun.AttackSound = weapon.Sound is not null ? Host.WeaponResource<SoundEvent>( $"weapons/sounds/{weapon.Name}.sound" ) : weapon.Name == "flame" ? null : gun.AttackSound;

		var data = Host.WeaponRow( weapon.Row );
		var reach = data.Range * Metre;
		switch ( weapon.Body )
		{
			case "crowbar":
				Set( gun, "Damage", data.Damage );
				// The game's reach is from the middle of whoever swings it, and as far again as the bat's end is wide.
				Set( gun, "Range", reach + data.Radius * Metre );
				return;
			case "grenade":
				Set( gun, "Prefab", Prefab( $"weapons/parts/{weapon.Name}_thrown.prefab" ) );
				// The game's explosions: 9 metres for a grenade, 6 for a molotov, which burns when it breaks and not before.
				Set( gun, "Radius", (weapon.Name == "molotov" ? 6f : 9f) * Metre );
				if ( weapon.Name == "molotov" ) Set( gun, "Lifetime", 3600f );
				return;
			case "rpg":
				Set( gun, "ProjectilePrefab", Prefab( $"weapons/parts/{weapon.Name}_thrown.prefab" ) );
				Set( gun, "IsTrackedAim", false );
				break;
		}

		gun.UsesClips = weapon.Clip > 0;
		if ( weapon.Clip > 0 ) gun.ClipMaxSize = weapon.Clip;
		gun.PrimaryDelay = weapon.Pause;
		if ( weapon.Reload > 0f ) gun.ReloadTime = weapon.Reload;
		gun.IncrementalReloading = false;
		var shot = gun.Ballistics;
		shot.Damage = data.Damage;
		shot.Range = reach;
		if ( weapon.Name == "shotgun" )
		{
			// Five at once, 7.5 degrees apart, across.
			shot.Pellets = 5;
			shot.SpreadBase = new Vector2( 15f, 2f );
			shot.SpreadGrowth = Vector2.Zero;
		}
		// The bolt's heard when it's nearly ready again (GameWeapon), not as the trigger's let go.
		if ( weapon.Name == "sniper" ) Set( gun, "BoltPullSound", null );
		// Its flames do the harm (Flames), not a bullet.
		if ( weapon.Name == "flame" ) (shot.Damage, shot.Range) = (0f, 1f);
		gun.Ballistics = shot;
	}
}

/// What's thrown, or fired: the grenade, the molotov, the rocket.
sealed class ThrownLoader( PlayerWeapon weapon ) : CopiedPrefabLoader
{
	protected override string Source => weapon.Name == "rocket" ? "weapons/rpg/rpg_projectile.prefab" : "weapons/grenade/thrown_grenade.prefab";

	protected override void Change( GameObject root )
	{
		if ( weapon.Name == "molotov" ) root.AddComponent<MolotovBottle>();
		else root.AddComponent<Bang>();
		var model = Model.Load( Host.WeaponFile( weapon.Name == "rocket" ? "weapons/held/missile.vmdl" : weapon.ModelFile ) );
		if ( root.GetComponent<ModelCollider>( true ) is { } collider ) collider.Model = model;
		var renderer = root.GetComponentsInChildren<ModelRenderer>( true ).First();
		renderer.Model = model;
		if ( renderer is SkinnedModelRenderer skinned ) skinned.UseAnimGraph = false;
	}
}

/// The flamethrower's flames, which come out of its muzzle.
sealed class FlamesLoader : CopiedPrefabLoader
{
	protected override string Source => null;
	protected override void Change( GameObject root ) => root.AddComponent<Flames>();
}

/// Which of the game's weapons this is.
[Title( "GTA III Weapon" ), Category( "GTA III" ), Icon( "sports_martial_arts" )]
public sealed class GameWeapon : Component
{
	[Property] public string Weapon { get; set; }

	public static string Of( GameObject weapon ) => weapon.IsValid() ? weapon.GetComponentInParent<GameWeapon>( true )?.Weapon : null;

	/// How many times its next round's been heard going in, for testing.
	internal int Loaded { get; private set; }

	BaseCombatWeapon gun;
	PlayerWeapon what;
	int rounds;
	float loadsAt = -1f;

	protected override void OnStart()
	{
		gun = GetComponent<BaseCombatWeapon>();
		what = Array.Find( PlayerWeapon.All, w => w.Name == Weapon );
	}

	/// The sniper rifle and the rocket launcher see to their next round themselves, with nothing to press.
	protected override void OnUpdate()
	{
		if ( what is not { ReloadHeard: > 0f } || !gun.IsValid() ) return;
		if ( Weapon == "rocket" && Networking.IsHost ) LetGo();
		// Only whoever's holding it knows.
		if ( gun.IsProxy ) return;
		int now = gun.Ammo1;
		if ( now == rounds - 1 && now > 0 ) loadsAt = Time.Now + gun.PrimaryDelay - what.ReloadHeard;
		rounds = now;
		if ( loadsAt < 0f || Time.Now < loadsAt ) return;
		// Not if it was put away meanwhile.
		if ( Time.Now < loadsAt + 0.2f ) { Sfx.Play( what.ReloadSound, WorldPosition, 0.75f, 1f, 30f ); Loaded++; }
		loadsAt = -1f;
	}

	/// The Sandbox game's launcher waits for its last rocket to go off. The game's doesn't: once it's away, unless it's being steered, it's forgotten.
	void LetGo()
	{
		if ( GameApi.Get( gun, "Projectile" ) is Component { IsValid: true } && GameApi.Get( gun, "IsTrackedAim" ) is false )
			GameApi.Property( gun, "Projectile" )?.SetValue( gun, null );
	}
}

/// The game's own explosion, heard when this goes off.
[Hide]
public sealed class Bang : Component
{
	protected override void OnDestroy()
	{
		if ( Game.IsPlaying && Scene.IsValid() && !Scene.IsLoading && WorldPosition != Vector3.Zero )
			Sfx.Play( Sfx.Take( "explosion", 3 ), WorldPosition, 1f, Random.Shared.Float( 0.92f, 1.08f ), 260f );
	}
}

/// A bottle of petrol with a lit rag in it: breaks on whatever it hits, and there's a fire.
[Hide]
public sealed class MolotovBottle : Component, Component.ICollisionListener
{
	bool broken;

	void ICollisionListener.OnCollisionStart( Collision hit )
	{
		if ( broken || !Networking.IsHost ) return;
		broken = true;
		var by = GameApi.Get( Components.Get( GameApi.TypeOf( "TimedExplosive" ), FindMode.EverythingInSelf ), "Attacker" ) as GameObject;
		// It goes down to the ground from there.
		var at = hit.Contact.Point + hit.Contact.Normal * 4f;
		var ground = Scene.Trace.Ray( at, at + Vector3.Down * 400f ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", "trigger" ).Run();
		var go = new GameObject( true, "Molotov fire" ) { WorldPosition = ground.Hit ? ground.HitPosition : at };
		go.AddComponent<PetrolFire>().By = by;
		go.NetworkSpawn();
		GameObject.Destroy();
	}
}

/// The flames out of a flamethrower: made anew by every shot, on each computer, and carried on by the one that's already there.
/// What they touch burns (the host's part).
[Hide]
public sealed class Flames : Component
{
	const float Metre = DffModelLoader.Scale;

	/// How long one shot keeps them coming, a flame lasts, and how far it gets in that (the game's 5.1 metres).
	const float Shot = 0.17f, Life = 0.42f, Reach = 5.1f * Metre;
	const int Count = 30;

	readonly SpriteRenderer[] flames = new SpriteRenderer[Count];
	readonly float[] born = new float[Count];
	readonly Vector3[] from = new Vector3[Count], way = new Vector3[Count];
	readonly SfxVoice sound = new( "flamethrower_left", 60f, 20f );
	GameObject pool;
	PointLight light;
	float until, nextAt, nextBurn;
	int next;

	protected override void OnStart()
	{
		foreach ( var other in GameObject.Parent?.Children.ToArray() ?? Array.Empty<GameObject>() )
		{
			if ( other == GameObject || other.GetComponent<Flames>() is not { } on || !on.pool.IsValid() ) continue;
			on.until = Time.Now + Shot;
			GameObject.Destroy();
			return;
		}
		until = Time.Now + Shot;
		pool = Fire.Pool( "Flames", flames );
		light = Fire.Light( pool );
		Array.Fill( born, -10f );
	}

	protected override void OnDestroy()
	{
		sound.Stop();
		pool?.Destroy();
	}

	protected override void OnUpdate()
	{
		if ( !pool.IsValid() ) return;
		bool on = Time.Now < until;
		var holder = GameObject.GetComponentInParent<PlayerController>( true );
		// Where they're aimed, not where the gun swings to as it's carried.
		var ahead = holder.IsValid() ? holder.EyeTransform.Rotation.Forward : WorldRotation.Forward;
		sound.Update( WorldPosition, on ? 0.9f : 0f );

		// Evenly along the stream, however long a frame takes.
		nextAt = MathF.Max( nextAt, Time.Now - 0.1f );
		for ( ; on && Time.Now >= nextAt; nextAt += Life / Count )
		{
			int i = next++ % Count;
			born[i] = nextAt;
			from[i] = WorldPosition;
			way[i] = (ahead + Vector3.Random * 0.07f).Normal * Reach * Random.Shared.Float( 0.85f, 1.05f ) + (holder.IsValid() ? holder.Velocity * Life : 0f);
			flames[i].GameObject.Enabled = true;
		}

		bool any = false;
		for ( int i = 0; i < Count; i++ )
		{
			float age = (Time.Now - born[i]) / Life;
			if ( age >= 1f ) { if ( flames[i].GameObject.Enabled ) flames[i].GameObject.Enabled = false; continue; }
			any = true;
			// Slowing down, spreading and rising.
			flames[i].WorldPosition = from[i] + way[i] * (age * (1.5f - 0.5f * age)) + Vector3.Up * (14f * age * age);
			Fire.Draw( flames[i], 9f + 42f * age, MathF.Min( age * 10f, 1f ) * (1f - age * age) * 1.6f );
		}
		Fire.Shine( light, on, WorldPosition + ahead * 90f, 1f );
		if ( on && Networking.IsHost && Time.Now >= nextBurn )
		{
			nextBurn = Time.Now + 0.1f;
			Burn( ahead );
		}
		if ( !on && !any ) GameObject.Destroy();
	}

	void Burn( Vector3 ahead )
	{
		var gun = GetComponentInParent<BaseCombatWeapon>( true )?.GameObject;
		var by = Culprit.Of( GameObject ) ?? gun;
		var mine = by ?? GameObject.Root;
		foreach ( var hit in Scene.Trace.Sphere( 12f, WorldPosition - ahead * 10f, WorldPosition + ahead * Reach ).IgnoreGameObjectHierarchy( mine ).WithoutTags( "trigger" ).UseHitboxes().RunAll().OrderBy( h => h.Distance ) )
		{
			if ( !hit.GameObject.IsValid() ) continue;
			if ( !Burning.Start( hit.GameObject, by, gun, hit.HitPosition ) && hit.Body?.BodyType != PhysicsBodyType.Dynamic ) break;
		}
	}
}

/// Something that's alight: hurt for as long as it burns. The host's; everyone sees its flames.
[Hide]
public sealed class Burning : Component
{
	/// The game's: 60 a second, and a third of that for a player; a player burns for 3.3 seconds, others for up to 10.
	const float Every = 0.25f, Hurt = 15f, PlayerHurt = 5f, PlayerFor = 3.3f, OthersFor = 10f;

	static readonly List<Burning> all = new();

	[Sync( SyncFlags.FromHost )] public float Strength { get; set; } = 1f;

	GameObject what, by, gun;
	Vector3 middle;
	CarFire fire;
	float until, nextAt;
	bool player;

	/// Sets something alight, or keeps it alight. False if it's nothing that burns.
	internal static bool Start( GameObject hit, GameObject by, GameObject gun, Vector3 at )
	{
		var target = hit.GetComponentInParent<IDamageable>( true ) as Component;
		if ( !target.IsValid() ) return false;
		var what = target.GameObject;
		if ( what.GetComponentInParent<PlayerController>( true ) is { } person ) what = person.GameObject;
		if ( what.GetComponent<Ped>() is { Dead: true } ) return true;
		bool player = what.GetComponent<PlayerController>( true ).IsValid();
		float until = Time.Now + (player ? PlayerFor : OthersFor);
		if ( all.FirstOrDefault( b => b.what == what ) is { } already )
		{
			already.until = until;
			return true;
		}

		bool someone = player || what.GetComponent<Ped>() is not null;
		var go = new GameObject( true, "On fire" ) { WorldPosition = someone ? what.WorldPosition + Vector3.Up * 40f : at };
		var burning = go.AddComponent<Burning>();
		(burning.what, burning.by, burning.gun, burning.until, burning.player) = (what, by, gun, until, player);
		burning.middle = what.WorldTransform.PointToLocal( go.WorldPosition );
		burning.Strength = someone ? 0.9f : 0.6f;
		go.NetworkSpawn();
		return true;
	}

	protected override void OnEnabled() => all.Add( this );

	protected override void OnDisabled()
	{
		all.Remove( this );
		fire?.Destroy();
		fire = null;
	}

	protected override void OnUpdate()
	{
		fire ??= new CarFire( GameObject, Vector3.Zero );
		fire.Update( Strength );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( !what.IsValid() || Time.Now > until || Scene.GetAllComponents<MapWater>().FirstOrDefault()?.LevelAt( WorldPosition ) is { } sea && sea * DffModelLoader.Scale > WorldPosition.z ) { GameObject.Destroy(); return; }
		WorldPosition = what.WorldTransform.PointToWorld( middle );
		if ( Time.Now < nextAt ) return;
		nextAt = Time.Now + Every;

		var person = what.GetComponent<Ped>();
		if ( person is { Dead: true } )
		{
			// On the ground, and going out.
			until = MathF.Min( until, Time.Now + 2.5f );
			middle = Vector3.Up * 10f;
			return;
		}
		var damage = new DamageInfo( player ? PlayerHurt : Hurt, by.IsValid() ? by : GameObject, gun ) { Position = WorldPosition, Origin = WorldPosition };
		damage.Tags.Add( "burn" );
		foreach ( var hurt in what.GetComponents<IDamageable>().ToList() ) hurt.OnDamage( damage );
	}
}

/// What a molotov leaves: petrol burning on the ground for ten seconds. Everyone within six metres is alight at once, and
/// then whoever walks into it.
[Hide]
public sealed class PetrolFire : Component
{
	const float Metre = DffModelLoader.Scale, First = 6f * Metre, After = 1.8f * Metre, For = 10f;

	internal GameObject By;
	readonly CarFire[] fires = new CarFire[4];
	float started, nextAt;

	protected override void OnStart()
	{
		started = Time.Now;
		Sfx.Play( "explosion_3", WorldPosition, 0.8f, Fire.PetrolPitch, 200f );
		Sfx.Play( "glass_smash", WorldPosition, 0.7f, 1f, 50f );
		if ( !Networking.IsHost ) return;
		foreach ( var crowd in Scene.GetAllComponents<MapPeds>() ) crowd.Explosion( WorldPosition );
		Spread( First );
	}

	protected override void OnDisabled()
	{
		foreach ( var fire in fires ) fire?.Destroy();
		Array.Clear( fires );
	}

	void Spread( float radius )
	{
		var seen = new HashSet<GameObject>();
		foreach ( var thing in Scene.FindInPhysics( new Sphere( WorldPosition + Vector3.Up * 20f, radius ) ).ToList() )
		{
			if ( !thing.IsValid() || (thing.GetComponentInParent<IDamageable>( true ) as Component) is not { } hurt || !seen.Add( hurt.GameObject ) ) continue;
			// Not through walls.
			var middle = thing.GetBounds().Center;
			var way = Scene.Trace.Ray( WorldPosition + Vector3.Up * 20f, middle ).IgnoreGameObjectHierarchy( hurt.GameObject.Root ).WithTag( "world" ).Run();
			if ( !way.Hit ) Burning.Start( thing, By, null, middle );
		}
	}

	protected override void OnUpdate()
	{
		float age = Time.Now - started;
		// A burst of flame, wide, then what's left on the ground.
		float strength = age < 1.2f ? 1.6f : 1.3f * Math.Clamp( (For - age) / 2f, 0f, 1f );
		for ( int i = 0; i < fires.Length; i++ )
		{
			fires[i] ??= new CarFire( GameObject, i == 0 ? Vector3.Zero : Rotation.FromYaw( i * 120f ).Forward * 42f, i == 0 ? 60f : 40f, i == 0 );
			fires[i].Update( strength );
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || Time.Now < nextAt ) return;
		nextAt = Time.Now + 0.25f;
		if ( Time.Now - started > For ) { GameObject.Destroy(); return; }
		Spread( After );
	}
}
