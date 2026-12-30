using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;

namespace GTA3;

/// Grand Theft Auto III, the original PC release (not the Definitive Edition): its models,
/// textures and Liberty City.
public sealed partial class GTA3Mount : BaseGameMount
{
	const long AppId = 12100;

	public override string Ident => "gta3";
	public override string Title => "Grand Theft Auto III";
	public override long? SteamAppId => AppId;

	/// The folder holding gta3.exe, data/ and models/.
	BaseFileSystem gameFiles;

	/// The mount in use, for the map's and the cars' components.
	internal static GTA3Mount Current { get; private set; }

	/// Texture dictionaries by name (lower case, no extension).
	readonly Dictionary<string, TxdSource> txds = new();

	/// The textures in each dictionary, and the first dictionary holding each texture name.
	readonly Dictionary<string, HashSet<string>> txdContents = new();
	readonly Dictionary<string, string> textureHome = new();

	readonly Dictionary<string, DffModelLoader> models = new();
	readonly Dictionary<string, ObjectDefinition> definitions = new();

	/// Collision entries by model name: the .col file's bytes and where the entry starts.
	readonly Dictionary<string, (byte[] Data, int Offset)> collision = new();

	/// The 2dfx lights on each model, by model id.
	readonly Dictionary<int, List<ModelLight>> modelLights = new();

	/// Where models steam or smoke.
	readonly List<ModelVent> modelVents = new();
	internal IEnumerable<ModelVent> VentsOf( int modelId ) => modelVents.Where( v => v.ModelId == modelId );

	/// The map's .ipl files, in the order gta3.dat lists them.
	readonly List<string> ipls = new();

	/// Drivable cars: their definitions, handling, colours and names in the game's text.
	readonly Dictionary<string, HandlingData> handling = new();
	Dictionary<string, List<CarPaint>> carColours = new();
	Dictionary<string, string> gameText = new();
	readonly Dictionary<string, CarLayout> carLayouts = new();
	Dictionary<string, DffMesh> wheelModels;

	/// The sound bank's samples by name, and each car's sounds from model 90 on.
	readonly Dictionary<string, (SfxLoader Loader, SfxEntry Entry)> samples = new();
	CarSoundData[] carSounds = Array.Empty<CarSoundData>();

	/// What the game says of movable objects (data/object.dat), by model.
	Dictionary<string, ObjectData> objects = new();

	readonly Dictionary<string, CarModelLoader> carModels = new();

	/// The sky's colours by the hour (data/timecyc.dat), or null.
	internal TimeCycle TimeCycle { get; private set; }

	/// Where its clouds and stars are, and what the weather does.
	internal SkyTables SkyTables { get; private set; } = new();

	/// A picture of the game's effects (particle.txd), decoded, or null. Any thread.
	internal TxdTexture EffectImage( string name ) => txds.TryGetValue( "particle", out var source ) ? Txd.Decode( source.Data(), name ) : null;

	/// The same as a texture. Main thread.
	internal Texture EffectTexture( string name ) => txds.TryGetValue( "particle", out var source ) ? Textures.Get( source, name )?.Texture : null;

	protected override void Initialize( InitializeContext context )
	{
		// Steam's copy, unless the settings file says otherwise. Without the one asked for, the other's better than none.
		bool retail = WantsRetail();
		gameFiles = retail ? ChosenFolder( context ) : SteamFolder( context );
		if ( gameFiles is null )
		{
			gameFiles = retail ? SteamFolder( context ) : ChosenFolder( context );
			if ( retail ) Log.Warning( $"GTA III: {ConfigFile} asks for the retail copy, but there's none in a folder chosen for it: run \"Choose GTA III folder.bat\" in s&box's mounts/gtamount folder{(gameFiles is null ? "" : ". Using Steam's instead")}" );
			else if ( gameFiles is null ) Log.Info( "GTA III: no copy from Steam. For one from Rockstar's launcher or a CD, run \"Choose GTA III folder.bat\" in s&box's mounts/gtamount folder, then restart s&box" );
		}
		IsInstalled = gameFiles is not null;
	}

	/// The settings file: which copy of the game to use. It's in s&box's core folder, as a mount's own files can't be
	/// seen from here outside the editor.
	const string ConfigFile = "gta3_mount/gta3_config.txt";

	/// Whether it says "copy = retail" rather than "copy = steam", which goes without saying.
	static bool WantsRetail()
	{
		try
		{
			if ( FileSystem.Mounted is not { } own || !own.FileExists( ConfigFile ) ) return false;
			foreach ( var line in own.ReadAllText( ConfigFile ).Split( '\n' ) )
			{
				var parts = line.Split( '#' )[0].Split( '=', 2 );
				if ( parts.Length == 2 && parts[0].Trim().Equals( "copy", StringComparison.OrdinalIgnoreCase ) ) return parts[1].Trim().ToLowerInvariant() is "retail" or "rgl" or "rockstar" or "cd";
			}
		}
		catch ( Exception ) { }
		return false;
	}

	static BaseFileSystem SteamFolder( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) || context.GetFileSystem( AppId ) is not { } steam ) return null;
		if ( steam.FileExists( "gta3.exe" ) ) return steam;
		context.AddError( "GTA III is installed but gta3.exe wasn't found" );
		return null;
	}

	/// The link "Choose GTA III folder.bat" makes beside it.
	const string ChosenLink = "gta3_mount/game";

	/// The copy of the game its owner chose, from Rockstar's launcher or a CD, if they did. A mount can only open what
	/// Steam installed and s&box's own files, so it's a link among those, which they make themselves.
	BaseFileSystem ChosenFolder( InitializeContext context )
	{
		try
		{
			if ( FileSystem.Mounted is not { } own || !own.DirectoryExists( ChosenLink ) ) return null;
			if ( own.FileExists( $"{ChosenLink}/gta3.exe" ) && own.FileExists( $"{ChosenLink}/models/gta3.img" ) )
			{
				Log.Info( "GTA III: using the retail copy in the folder chosen for it" );
				return own.CreateSubSystem( ChosenLink );
			}
			context.AddError( "GTA III isn't in the folder chosen for it any more: run \"Choose GTA III folder.bat\" again" );
		}
		catch ( Exception e ) { context.AddError( $"GTA III's chosen folder: {e.Message}" ); }
		return null;
	}

	protected override Task Mount( MountContext context )
	{
		var timer = Stopwatch.StartNew();
		ExposeTypes();
		txds.Clear(); txdContents.Clear(); textureHome.Clear();
		models.Clear(); definitions.Clear(); collision.Clear(); ipls.Clear(); modelLights.Clear(); modelVents.Clear();
		handling.Clear(); carColours.Clear(); gameText.Clear(); carLayouts.Clear(); wheelModels = null;
		samples.Clear(); objects.Clear(); carModels.Clear();
		pedModels.Clear(); pedAnimations = null; peds = null; carPrefabs.Clear(); prefabLoaders.Clear(); weaponFiles.Clear(); ready = false; vehicles.Clear(); roads = null;
		Textures.Clear();
		Materials.Clear();

		int files = 0;
		var archives = new List<ImgArchive>();
		foreach ( var path in new[] { "models/gta3.img", "models/txd.img" } )
		{
			if ( !gameFiles.FileExists( path ) ) continue;
			try { archives.Add( ImgArchive.Open( gameFiles, path ) ); }
			catch ( Exception e ) { context.AddError( $"{path}: {e.Message}" ); }
		}

		// The game reads textures from txd.img when it's there (a copy of gta3.img's it makes for
		// quicker loading), so its dictionaries replace gta3.img's.
		foreach ( var archive in archives )
		{
			var folder = archive.Path[..^".img".Length];
			foreach ( var entry in archive.Entries )
			{
				var file = entry.Name.ToLowerInvariant();
				var name = System.IO.Path.GetFileNameWithoutExtension( file );
				switch ( System.IO.Path.GetExtension( file ) )
				{
					case ".txd":
						{
							var e = entry;
							txds[name] = new TxdSource( name, () => archive.Read( e ) );
							break;
						}
					case ".dff":
						models[name] = new DffModelLoader( archive, entry, name );
						context.Add( ResourceType.Model, $"{folder}/{file}.vmdl", models[name] );
						break;
					default:
						context.Add( ResourceType.Binary, $"{folder}/{file}", new ImgEntryLoader( archive, entry ) );
						files++;
						break;
				}
			}
		}

		// Loose dictionaries: generic.txd (shared car parts), misc.txd, the HUD and menus.
		foreach ( var file in gameFiles.FindFile( "models", "*.txd", false ) )
		{
			var path = $"models/{file.Replace( '\\', '/' ).TrimStart( '/' )}";
			var name = System.IO.Path.GetFileNameWithoutExtension( path ).ToLowerInvariant();
			txds.TryAdd( name, new TxdSource( name, () => gameFiles.ReadAllBytes( path ).ToArray() ) );
		}

		IndexTextures( context );
		ReadGameData( context );

		context.Add( ResourceType.Scene, "data/maps/liberty_city.scene", new LibertyCitySceneLoader() );
		int cars = RegisterCars( context );
		int people = RegisterPeds( context );
		int sounds = RegisterSounds( context );

		try { objects = ObjectData.Read( ReadText( "data/object.dat" ) ); }
		catch ( Exception e ) { context.AddError( $"object.dat: {e.Message}" ); }
		try { TimeCycle = TimeCycle.Read( ReadText( "data/timecyc.dat" ) ) is { Weathers: > 0 } cycle ? cycle : null; }
		catch ( Exception e ) { context.AddError( $"timecyc.dat: {e.Message}" ); }
		try { SkyTables = SkyTables.Read( ReadBytes( "gta3.exe" ) ); }
		catch ( Exception e ) { context.AddError( $"the sky in gta3.exe: {e.Message}" ); }

		Log.Info( $"GTA III: indexed {models.Count} models, {textureHome.Count} textures in {txds.Count} dictionaries, {collision.Count} collision entries, {cars} drivable cars, {people} people, {sounds} sounds and {files} other files in {timer.ElapsedMilliseconds}ms" );
		Current = this;
		IsMounted = true;
		return Task.CompletedTask;
	}

	/// Lists every dictionary's textures (read in parallel) and registers them.
	void IndexTextures( MountContext context )
	{
		var sources = txds.Values.OrderBy( x => x.Name ).ToArray();
		var names = new List<string>[sources.Length];
		var errors = new string[sources.Length];

		Workers.For( sources.Length, i =>
		{
			try { names[i] = Txd.Names( sources[i].Data() ); }
			catch ( Exception e ) { errors[i] = $"{sources[i].Name}.txd: {e.Message}"; names[i] = new List<string>(); }
		} );

		for ( int i = 0; i < sources.Length; i++ )
		{
			if ( errors[i] is not null ) context.AddError( errors[i] );
			var set = new HashSet<string>( names[i] );
			txdContents[sources[i].Name] = set;
			foreach ( var texture in set )
			{
				textureHome.TryAdd( texture, sources[i].Name );
				context.Add( ResourceType.Texture, $"models/txd/{sources[i].Name}.txd/{texture}.vtex", new TxdTextureLoader( sources[i], texture ) );
			}
		}
	}

	/// gta3.dat: the map's definitions, collision files and placements.
	void ReadGameData( MountContext context )
	{
		var ides = new List<string> { "data/default.ide" };
		var cols = new List<string>();

		foreach ( var raw in ReadText( "data/gta3.dat" ).Split( '\n' ) )
		{
			var line = raw.Trim();
			if ( line.Length == 0 || line.StartsWith( '#' ) ) continue;
			var parts = line.Split( new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
			if ( parts.Length < 2 ) continue;
			var path = parts[^1].Replace( '\\', '/' ).ToLowerInvariant();

			switch ( parts[0].ToUpperInvariant() )
			{
				case "IDE": ides.Add( path ); break;
				case "COLFILE": cols.Add( path ); break;
				case "IPL": if ( path.EndsWith( ".ipl" ) ) ipls.Add( path ); break;
			}
		}

		definitionFiles = ides;
		foreach ( var ide in ides )
		{
			try
			{
				var text = ReadText( ide );
				foreach ( var definition in MapText.ReadIde( text ) )
					definitions.TryAdd( definition.Name, definition );
				foreach ( var light in MapText.ReadLights( text ) )
				{
					if ( !modelLights.TryGetValue( light.ModelId, out var list ) ) modelLights[light.ModelId] = list = new List<ModelLight>();
					list.Add( light );
				}
				modelVents.AddRange( MapText.ReadVents( text ) );
			}
			catch ( Exception e ) { context.AddError( $"{ide}: {e.Message}" ); }
		}

		// Cars, weapons and peds have theirs in models/coll; the map's are listed in gta3.dat.
		foreach ( var file in gameFiles.FindFile( "models/coll", "*.col", false ) )
			cols.Add( $"models/coll/{file.Replace( '\\', '/' ).TrimStart( '/' )}".ToLowerInvariant() );

		foreach ( var col in cols.Distinct() )
		{
			try
			{
				var data = gameFiles.ReadAllBytes( col ).ToArray();
				foreach ( var (name, offset) in Col.List( data ) )
					collision.TryAdd( name, (data, offset) );
			}
			catch ( Exception e ) { context.AddError( $"{col}: {e.Message}" ); }
		}
	}

	/// Each car with four wheels gets a model with wheel bones (vehicles/model.vmdl) and a drivable
	/// prefab tagged for the spawn menu, named as the game names the car (vehicles/mr_whoopee.prefab),
	/// since the menu titles prefabs by file name until they're built. Boats float. The airliner and the train are left out.
	int RegisterCars( MountContext context )
	{
		List<CarDefinition> cars;
		try
		{
			cars = VehicleData.ReadCars( ReadText( "data/default.ide" ) );
			foreach ( var (id, data) in VehicleData.ReadHandling( ReadText( "data/handling.cfg" ) ) ) handling[id] = data;
			carColours = VehicleData.ReadCarColours( ReadText( "data/carcols.dat" ) );
			if ( gameFiles.FileExists( "text/american.gxt" ) ) gameText = VehicleData.ReadGxt( ReadBytes( "text/american.gxt" ) );
		}
		catch ( Exception e )
		{
			context.AddError( $"car data: {e.Message}" );
			return 0;
		}

		int count = 0;
		var names = new HashSet<string>();
		foreach ( var car in cars )
		{
			if ( car.Type == "boat" && models.ContainsKey( car.Name ) )
			{
				var hull = carModels[car.Name] = new CarModelLoader( car );
				context.Add( ResourceType.Model, $"vehicles/{car.Name}.vmdl", hull );
				var launch = new BoatPrefabLoader( car, hull );
				context.Add( ResourceType.PrefabFile, $"vehicles/{car.Name}.prefab", launch );
				launch.Tags.Add( "item" );
				carPrefabs[car.Name] = launch.Path;
				prefabLoaders.Add( launch );
				vehicles[car.Id] = car;
				names.Add( car.Name );
				continue;
			}
			if ( car.Name == "chopper" && models.ContainsKey( car.Name ) )
				foreach ( var part in ChopperModelLoader.Parts )
					context.Add( ResourceType.Model, $"vehicles/parts/chopper_{part}.vmdl", chopperParts[part] = new ChopperModelLoader( car, part ) );
			if ( car.Type == "plane" && models.ContainsKey( car.Name ) )
			{
				context.Add( ResourceType.Model, $"vehicles/{car.Name}.vmdl", planeModels[car.Name] = new PlaneModelLoader( car ) );
				if ( car.Name == "deaddodo" )
					context.Add( ResourceType.Model, $"vehicles/parts/{car.Name}_{PlaneModelLoader.Propeller}.vmdl", planeModels[$"{car.Name}_{PlaneModelLoader.Propeller}"] = new PlaneModelLoader( car, PlaneModelLoader.Propeller ) );
				continue;
			}
			if ( car.Type != "car" || car.WheelId < 0 || !models.ContainsKey( car.Name ) || !handling.ContainsKey( car.Handling ) ) continue;
			var model = carModels[car.Name] = new CarModelLoader( car );
			context.Add( ResourceType.Model, $"vehicles/{car.Name}.vmdl", model );
			foreach ( var part in CarLayout( car )?.Parts ?? new List<CarPart>() )
				context.Add( ResourceType.Model, $"vehicles/parts/{car.Name}_{part.Name}.vmdl", model.PartLoaders[part.Name] = new CarPartLoader( model, part.Name ) );
			var prefab = new CarPrefabLoader( car, model );
			var file = string.Concat( CarTitle( car ).ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '_' ) ).Trim( '_' );
			if ( file.Length == 0 || !names.Add( file ) ) file = car.Name;
			context.Add( ResourceType.PrefabFile, $"vehicles/{file}.prefab", prefab );
			prefab.Tags.Add( "item" );
			carPrefabs[car.Name] = prefab.Path;
			prefabLoaders.Add( prefab );
			vehicles[car.Id] = car;
			count++;
		}
		return count;
	}

	List<string> definitionFiles = new();
	readonly Dictionary<string, PedModelLoader> pedModels = new();
	Dictionary<string, IfpAnimation> pedAnimations;
	PedData peds;

	/// The map's .ide files.
	internal IReadOnlyList<string> DefinitionFiles => definitionFiles;

	/// Each of default.ide's people, with their animations (peds/male02.vmdl).
	int RegisterPeds( MountContext context )
	{
		try
		{
			AddWeapons( context );
			AddTrain( context );
			foreach ( var ped in PedDefinition.Read( ReadText( "data/default.ide" ) ) )
			{
				if ( !models.ContainsKey( ped.Name ) || pedModels.ContainsKey( ped.Name ) ) continue;
				context.Add( ResourceType.Model, $"peds/{ped.Name}.vmdl", pedModels[ped.Name] = new PedModelLoader( ped ) );
			}
		}
		catch ( Exception e ) { context.AddError( $"peds: {e.Message}" ); }
		return pedModels.Count;
	}

	bool ready;

	/// Everybody and every vehicle, loaded before the streets fill up. Each used to be made the first time one of them was
	/// about, and that held the game up for a few frames' time, again and again on the way through the city. The workers only
	/// read the files: the engine's models and materials are for the main thread, and making them on several at once breaks its lists.
	internal void MakeReady()
	{
		if ( ready ) return;
		ready = true;
		var timer = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			var people = pedModels.Values.ToArray();
			var cars = carModels.Values.ToArray();
			Workers.For( people.Length + cars.Length, i => { if ( i < people.Length ) people[i].Prepare(); else cars[i - people.Length].Prepare(); } );
			double read = timer.Elapsed.TotalSeconds;
			foreach ( var one in people ) one.GetOrCreate();
			double made = timer.Elapsed.TotalSeconds;
			// With them go their models and parts.
			foreach ( var prefab in prefabLoaders ) prefab.GetOrCreate();
			Log.Info( $"GTA III: {people.Length} people and {cars.Length} vehicles ready in {timer.Elapsed.TotalSeconds:0.0}s ({read:0.0} to read, {made - read:0.0} people)" );
		}
		// Whatever isn't ready is made when it's wanted.
		catch ( Exception e ) { Log.Warning( $"GTA III people and vehicles: {e.Message}" ); }
	}

	readonly List<ResourceLoader> prefabLoaders = new();

	/// A person's model, loaded. Main thread.
	internal PedModelLoader PedModel( string name )
	{
		if ( !pedModels.TryGetValue( name, out var loader ) ) return null;
		return loader.GetOrCreate().IsCompletedSuccessfully ? loader : null;
	}

	/// One of ped.ifp's animations. "weapon_pump:7-43" is a part of one, by its frames, and "...+idle_armed" at the end
	/// is where the bones it leaves alone are taken from. "floor_hit>kd_front" is a blow to someone lying as the second leaves them. Worker threads too, as people are loaded.
	internal IfpAnimation PedAnimation( string name )
	{
		lock ( models )
		{
			pedAnimations ??= IfpAnimation.Read( ReadBytes( "anim/ped.ifp" ) );
			if ( pedAnimations.TryGetValue( name, out var found ) ) return found;
			if ( name.Split( '>' ) is { Length: 2 } lying )
				return pedAnimations[name] = pedAnimations.GetValueOrDefault( lying[0] ) is { } back && pedAnimations.GetValueOrDefault( lying[0] + "_f" ) is { } front
					&& pedAnimations.GetValueOrDefault( lying[1] ) is { } fall ? IfpAnimation.Jolt( back, front, fall ) : null;
			var (rest, under) = name.Split( '+' ) is { Length: 2 } two ? (two[0], two[1]) : (name, null);
			var part = rest.Split( ':', '-' );
			if ( part.Length != 3 || !pedAnimations.TryGetValue( part[0], out var whole ) ) return null;
			return pedAnimations[name] = whole.Cut( int.Parse( part[1] ), int.Parse( part[2] ), under is null ? null : pedAnimations.GetValueOrDefault( under ) );
		}
	}

	/// Who's on the streets, and the pavements they walk; read when first asked for.
	internal PedData Peds => peds ??= PedData.Load( this );

	/// The areas the script closes to people on foot (022B, opened by 022A) or to cars (01E8, opened by 01E7) when
	/// the game starts: the hideouts, backyards, the runways. Those it opens later in the story are left open. Metres.
	internal List<BBox> ClosedAreas( bool cars )
	{
		// The first thing the script does, before any mission.
		const int Setup = 0x8000;
		var scm = ReadBytes( "data/main.scm" );
		var (closed, opened) = (new List<BBox>(), new HashSet<BBox>());
		var (off, on) = cars ? ((byte)0xE8, (byte)0xE7) : ((byte)0x2B, (byte)0x2A);
		byte high = (byte)(cars ? 0x01 : 0x02);
		for ( int at = 0; at + 20 <= scm.Length; at++ )
		{
			if ( scm[at + 1] != high || scm[at] != off && scm[at] != on ) continue;
			var f = new float[6];
			bool good = true;
			for ( int i = 0; i < 6 && good; i++ )
			{
				good = scm[at + 2 + i * 3] == 6;
				if ( good ) f[i] = BitConverter.ToInt16( scm, at + 3 + i * 3 ) / 16f;
			}
			if ( !good ) continue;
			var (a, b) = (new Vector3( f[0], f[1], f[2] ), new Vector3( f[3], f[4], f[5] ));
			var area = new BBox( Vector3.Min( a, b ), Vector3.Max( a, b ) );
			if ( scm[at] == on ) opened.Add( area );
			else if ( at < Setup ) closed.Add( area );
		}
		closed.RemoveAll( opened.Contains );
		return closed;
	}

	/// Where the script puts an object of its own as the game starts (029B): doors, mostly, which no map file has. Metres, or null.
	/// It names a model by its place, counted down from 0, in a list of names after the first jump.
	internal Vector3? ScriptObject( string name )
	{
		var scm = ReadBytes( "data/main.scm" );
		int list = BitConverter.ToInt32( scm, 3 ), count = BitConverter.ToInt32( scm, list + 8 ), index = -1;
		for ( int i = 0; i < count && index < 0; i++ )
			if ( System.Text.Encoding.ASCII.GetString( scm, list + 12 + i * 24, 24 ).Split( '\0' )[0].Equals( name, StringComparison.OrdinalIgnoreCase ) ) index = i;
		if ( index < 0 ) return null;
		for ( int at = 0; at + 16 < scm.Length; at++ )
		{
			if ( scm[at] != 0x9B || scm[at + 1] != 0x02 ) continue;
			var (model, next) = scm[at + 2] switch { 4 => ((int)(sbyte)scm[at + 3], at + 4), 5 => (BitConverter.ToInt16( scm, at + 3 ), at + 5), _ => (0, at) };
			if ( model == -index && next > at && Fixed( scm, next, out var place ) ) return place;
		}
		return null;
	}

	/// The guns and bats people carry, in models/generic/weapons.dff all together: each as a model of its own.
	void AddWeapons( MountContext context )
	{
		List<DffMesh> meshes = null;
		var guard = new object();
		List<DffMesh> Of( string name )
		{
			lock ( guard ) meshes ??= Dff.Read( ReadBytes( "models/generic/weapons.dff" ), useFrames: false );
			return meshes.Where( m => m.FrameName.Equals( name + "_l0", StringComparison.OrdinalIgnoreCase ) ).ToList();
		}
		foreach ( var name in new[] { "colt45", "uzi", "shotgun", "ak47", "m16", "sniper", "rocket", "flame", "grenade", "molotov", "bat" } )
		{
			models[name] = new DffModelLoader( name, () => Of( name ) );
			context.Add( ResourceType.Model, $"weapons/{name}.vmdl", models[name] );
		}
		AddPlayerWeapons( context, Of );
	}

	/// The train: its body and the two leaves of its doors, those that slide back and those that slide forward.
	void AddTrain( MountContext context )
	{
		if ( !models.TryGetValue( "train", out var whole ) ) return;
		foreach ( var (name, piece) in new[] { ("train_body", "chassis_hi"), ("train_door_a", "door_rhs_hi"), ("train_door_b", "door_lhs_hi") } )
		{
			models[name] = new DffModelLoader( name, () => Dff.Read( whole.ReadData() ).Where( m => m.FrameName.Equals( piece, StringComparison.OrdinalIgnoreCase ) ).ToList() );
			context.Add( ResourceType.Model, $"trains/{name}.vmdl", models[name] );
		}
	}

	List<BBox> sprayShops;

	/// The three resprays, metres: main.scm's garages (0219: a corner, the other corner, a kind) of kind 5.
	internal IReadOnlyList<BBox> SprayShops
	{
		get
		{
			if ( sprayShops is not null ) return sprayShops;
			sprayShops = new();
			var scm = ReadBytes( "data/main.scm" );
			for ( int at = 0; at + 24 < scm.Length; at++ )
			{
				if ( scm[at] != 0x19 || scm[at + 1] != 0x02 ) continue;
				// Six 16-bit fixed-point numbers, and a small one.
				var f = new float[6];
				bool good = scm[at + 20] == 4 && scm[at + 21] == 5;
				for ( int i = 0; i < 6 && good; i++ )
				{
					good = scm[at + 2 + i * 3] == 6;
					f[i] = BitConverter.ToInt16( scm, at + 3 + i * 3 ) / 16f;
				}
				if ( !good ) continue;
				var (a, b) = (new Vector3( f[0], f[1], f[2] ), new Vector3( f[3], f[4], f[5] ));
				sprayShops.Add( new BBox( Vector3.Min( a, b ), Vector3.Max( a, b ) ) );
			}
			return sprayShops;
		}
	}

	List<(Vector3 At, float Yaw)> policeStations;
	List<Vector3> bribes;

	/// Outside each police station, facing the street, where the script lets people go again; metres, the height left out where it's the ground's.
	internal IReadOnlyList<(Vector3 At, float Yaw)> PoliceStations
	{
		get
		{
			if ( policeStations is not null ) return policeStations;
			policeStations = new();
			var scm = ReadBytes( "data/main.scm" );
			for ( int at = 0; at + 16 < scm.Length; at++ )
			{
				if ( scm[at] != 0x6d || scm[at + 1] != 0x01 || !Fixed( scm, at + 2, out var place ) || scm[at + 11] != 6 || MathF.Abs( place.x ) < 10f && MathF.Abs( place.y ) < 10f ) continue;
				// Its angles are from north.
				policeStations.Add( (place, BitConverter.ToInt16( scm, at + 12 ) / 16f + 90f) );
			}
			return policeStations;
		}
	}

	/// Where the script puts the police bribes, metres; not those that are only for having found the packages, in rows by the hideouts.
	internal IReadOnlyList<Vector3> Bribes
	{
		get
		{
			if ( bribes is not null ) return bribes;
			var all = new List<Vector3>();
			var scm = ReadBytes( "data/main.scm" );
			// Model 30 of the script's own list, and a pickup that comes back.
			for ( int at = 0; at + 16 < scm.Length; at++ )
				if ( scm[at] == 0x13 && scm[at + 1] == 0x02 && scm[at + 2] == 4 && scm[at + 3] == 0xe2 && scm[at + 4] == 4 && scm[at + 5] == 14 && Fixed( scm, at + 6, out var place ) ) all.Add( place );
			return bribes = all.Where( a => !all.Any( b => a != b && a.Distance( b ) < 3f ) ).ToList();
		}
	}

	/// A place in the script: three 16-bit fixed-point numbers, each after a six.
	static bool Fixed( byte[] scm, int at, out Vector3 place )
	{
		place = default;
		if ( scm[at] != 6 || scm[at + 3] != 6 || scm[at + 6] != 6 ) return false;
		place = new Vector3( BitConverter.ToInt16( scm, at + 1 ), BitConverter.ToInt16( scm, at + 4 ), BitConverter.ToInt16( scm, at + 7 ) ) / 16f;
		return true;
	}

	readonly Dictionary<string, PlaneModelLoader> planeModels = new();

	/// One of the planes that fly over the city (deaddodo, airtrain).
	internal PlaneModelLoader PlaneModel( string name ) => planeModels.GetValueOrDefault( name );

	readonly Dictionary<string, ChopperModelLoader> chopperParts = new();
	Dictionary<string, System.Numerics.Vector3> chopperFrames;

	/// One of the police helicopter's models: its body, or a rotor.
	internal string ChopperPart( string part ) => chopperParts.GetValueOrDefault( part )?.Path;

	/// Where its parts go.
	internal Dictionary<string, System.Numerics.Vector3> ChopperFrames => chopperFrames ??= FindModel( "chopper" ) is { } model ? Dff.FramePositions( model.ReadData() ) : new();

	/// The sound bank, each sample by name (audio/sfx/car_idle_1.vsnd), and which car makes which.
	int RegisterSounds( MountContext context )
	{
		int count = 0;
		try
		{
			var bank = new SfxBank( gameFiles );
			for ( int i = 0; i < bank.Entries.Count; i++ )
			{
				var entry = bank.Entries[i];
				if ( entry.Blank ) continue;
				var name = SfxBank.NameOf( i );
				var loader = new SfxLoader( bank, entry );
				if ( !samples.TryAdd( name, (loader, entry) ) ) continue;
				context.Add( ResourceType.Sound, $"audio/sfx/{name}.vsnd", loader );
				count++;
			}
			carSounds = CarSoundData.Read( ReadBytes( "gta3.exe" ) );
		}
		catch ( Exception e ) { context.AddError( $"sounds: {e.Message}" ); }
		return count;
	}

	/// A sample by name, or null: some are missing from the PC release. Main thread.
	internal SoundFile Sample( string name )
	{
		if ( !samples.TryGetValue( name, out var sample ) ) return null;
		var task = sample.Loader.GetOrCreate();
		return task.IsCompletedSuccessfully ? task.Result as SoundFile : null;
	}

	/// The rate a sample was recorded at, or 0.
	internal int SampleRate( string name ) => samples.TryGetValue( name, out var sample ) ? sample.Entry.Rate : 0;

	/// How long a sample lasts, seconds, or 0.
	internal float SampleLength( string name ) => samples.TryGetValue( name, out var sample ) ? sample.Entry.Length : 0f;

	/// The car's sounds; an ordinary saloon's if the table lacks it.
	internal CarSoundData CarSoundsOf( string car )
	{
		int i = (Definition( car ?? "" )?.Id ?? 0) - CarSoundData.FirstModel;
		return i >= 0 && i < carSounds.Length ? carSounds[i] : new CarSoundData( 284, 1, 4, 10842, 26, 9935, 1 );
	}

	/// What the game says of the model as a movable object, or null if it isn't one.
	internal ObjectData ObjectOf( string model ) => objects.GetValueOrDefault( model );

	/// The surface of the model's first collision shape that names one, 0 if none.
	internal int SurfaceOf( string model ) => collision.TryGetValue( model, out var entry ) ? Col.Surface( entry.Data, entry.Offset ) : 0;

	/// All the car's colours in carcols.dat.
	internal IReadOnlyList<CarPaint> CarPaints( string car ) => carColours.TryGetValue( car ?? "", out var list ) ? list : Array.Empty<CarPaint>();

	/// Repaints a car. Main thread.
	internal void Paint( ModelRenderer renderer, string car, CarPaint paint )
	{
		if ( !carModels.TryGetValue( car, out var model ) ) return;
		for ( int i = 0; i < renderer.Materials.Count; i++ )
			if ( renderer.Materials.GetOriginal( i ) is { } original && model.Painted.TryGetValue( original, out var source ) )
				renderer.Materials.SetOverride( i, Materials.Get( this, source.Txd, source.Material, paint ) );
	}

	readonly Dictionary<string, string> carPrefabs = new();
	RoadData roads;

	/// The path of a car's prefab, by its model's name; null for the ones that can't be driven.
	internal string CarPrefab( string car ) => carPrefabs.GetValueOrDefault( car );

	readonly Dictionary<int, CarDefinition> vehicles = new();

	/// The drivable prefab of a vehicle by the script's number for it, or null.
	internal string CarPrefab( int id ) => vehicles.TryGetValue( id, out var car ) ? CarPrefab( car.Name ) : null;

	internal bool IsBoat( int id ) => vehicles.TryGetValue( id, out var car ) && car.Type == "boat";

	/// How far above the road a car's middle is, inches.
	internal float RestingHeight( int id ) =>
		vehicles.TryGetValue( id, out var car ) && CarLayout( car ) is { } layout ? -(layout.Wheels.Min( w => w.Z ) - layout.WheelRadius) * DffModelLoader.Scale + 2f : 38f;

	/// The roads and what drives on them; read when first asked for.
	internal RoadData Roads => roads ??= RoadData.Load( this );

	internal HandlingData HandlingOf( string car ) => vehicles.Values.FirstOrDefault( v => v.Name == car ) is { } found ? HandlingOf( found ) : null;
	internal HandlingData HandlingOf( CarDefinition car ) => handling.GetValueOrDefault( car.Handling );

	internal CarLayout CarLayoutOf( string car ) => vehicles.Values.FirstOrDefault( v => v.Name == car ) is { } found ? CarLayout( found ) : null;

	/// The car's first colours from carcols.dat.
	internal CarPaint? CarPaintOf( string car ) => carColours.TryGetValue( car, out var list ) && list.Count > 0 ? list[0] : null;

	/// One of the game's own texts, or null.
	internal string GameText( string key ) => gameText.TryGetValue( key, out var text ) && text.Length > 0 ? text : null;

	/// The car's name as the game shows it ("Landstalker"), else its model's.
	internal string CarTitle( CarDefinition car )
	{
		if ( gameText.TryGetValue( car.GameName, out var title ) && title.Length > 0 ) return title;
		return char.ToUpperInvariant( car.Name[0] ) + car.Name[1..];
	}

	/// The wheels in models/generic/wheels.dff, by name (wheel_sport ...), most detailed level only.
	DffMesh WheelModel( string name )
	{
		lock ( carLayouts )
		{
			if ( wheelModels is null )
			{
				wheelModels = new Dictionary<string, DffMesh>();
				try
				{
					foreach ( var mesh in Dff.Read( ReadBytes( "models/generic/wheels.dff" ), useFrames: false ) )
					{
						var key = mesh.FrameName.ToLowerInvariant();
						int level = key.LastIndexOf( "_l" );
						if ( level > 0 ) key = key[..level];
						wheelModels.TryAdd( key, mesh );
					}
				}
				catch ( Exception e ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"GTA III wheels.dff: {e.Message}" ); }
			}
			return wheelModels.GetValueOrDefault( name );
		}
	}

	/// Where the car's wheels and driver's seat are, and its wheels' size. Null if it lacks a wheel dummy. Any thread.
	internal CarLayout CarLayout( CarDefinition car )
	{
		lock ( carLayouts )
			if ( carLayouts.TryGetValue( car.Name, out var hit ) ) return hit;

		CarLayout layout = null;
		try
		{
			var data = FindModel( car.Name ).ReadData();
			var frames = Dff.FramePositions( data );
			var wheelName = definitions.Values.FirstOrDefault( d => d.Id == car.WheelId )?.Name;
			var wheel = wheelName is null ? null : WheelModel( wheelName );
			if ( wheel is not null && CarLayout_Dummies( frames, out var wheels ) )
			{
				var meshes = Dff.Read( data );
				var parts = meshes.SelectMany( m => m.Positions ).ToArray();
				var seat = frames.GetValueOrDefault( "ped_frontseat", new System.Numerics.Vector3( 0.45f, -0.3f, 0f ) );
				float radius = 0, minX = float.MaxValue, maxX = float.MinValue;
				foreach ( var p in wheel.Positions )
				{
					radius = MathF.Max( radius, MathF.Sqrt( p.Y * p.Y + p.Z * p.Z ) );
					minX = MathF.Min( minX, p.X ); maxX = MathF.Max( maxX, p.X );
				}

				var min = parts.Aggregate( parts[0], System.Numerics.Vector3.Min );
				var max = parts.Aggregate( parts[0], System.Numerics.Vector3.Max );
				layout = new CarLayout
				{
					Headlight = frames.GetValueOrDefault( "headlights", new System.Numerics.Vector3( max.X * 0.7f, max.Y, 0f ) ),
					Taillight = frames.GetValueOrDefault( "taillights", new System.Numerics.Vector3( max.X * 0.7f, min.Y, 0f ) ),
					Wheels = wheels,
					Seat = seat,
					Headroom = GTA3.CarLayout.RoofAbove( meshes, new System.Numerics.Vector3( -MathF.Abs( seat.X ), seat.Y, seat.Z ) ),
					Min = min,
					Max = max,
					Wheel = wheel,
					WheelRadius = radius * car.WheelScale,
					WheelWidth = (maxX - minX) * car.WheelScale,
					Parts = CarPart.Find( Dff.Read( data, damaged: true ), frames ),
				};
				if ( frames.TryGetValue( "ped_backseat", out var behind ) ) layout.Back = behind;
				layout.Seats = GTA3.CarLayout.SeatsOf( car.Name, layout.Back is not null );
				layout.Rooms = Enumerable.Range( 0, layout.Seats ).Select( i => i > 1 && (layout.Seats > 4 || layout.Back is null) ? layout.Headroom : GTA3.CarLayout.RoofAbove( meshes, layout.Place( i ) ) ).ToArray();
				layout.FindSteering( meshes, new System.Numerics.Vector3( -MathF.Abs( seat.X ), seat.Y, seat.Z ) );
			}
		}
		catch ( Exception e ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"GTA III car {car.Name}: {e.Message}" ); }

		lock ( carLayouts ) carLayouts[car.Name] = layout;
		return layout;
	}

	static bool CarLayout_Dummies( Dictionary<string, System.Numerics.Vector3> frames, out System.Numerics.Vector3[] wheels )
	{
		wheels = new System.Numerics.Vector3[4];
		for ( int i = 0; i < 4; i++ )
			if ( !frames.TryGetValue( GTA3.CarLayout.Dummies[i], out wheels[i] ) ) return false;
		return true;
	}

	/// Makes this assembly's components (<see cref="MapWater"/>) known to games, so the map
	/// scene keeps them when played. The engine does this for the mounts the normal game loads
	/// (GTA3_IN_GAME, set in the .sbproj), not for one in an editor project, and offers no public way to, so it's reached by name. Main thread.
	internal static void ExposeTypes()
	{
#if !GTA3_IN_GAME
		// Asked of the library itself: after a recompile there's a new assembly to add.
		if ( Sandbox.Internal.GlobalGameNamespace.TypeLibrary.GetType( typeof( MapWater ) ) is not null ) return;

		try
		{
			var add = typeof( Sandbox.Mounting.Directory ).GetMethod( "AddTypeAssembly",
				System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public );
			add.Invoke( null, new object[] { typeof( GTA3Mount ).Assembly, false } );
		}
		catch ( Exception e )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"Couldn't make the GTA III mount's components known to games, so the water won't appear: {e.Message}" );
		}
#endif
	}

	internal byte[] ReadBytes( string path ) => gameFiles.ReadAllBytes( path ).ToArray();

	internal string ReadText( string path ) => System.Text.Encoding.ASCII.GetString( gameFiles.ReadAllBytes( path ) );

	internal IReadOnlyList<string> MapFiles => ipls;

	internal DffModelLoader FindModel( string name ) => models.GetValueOrDefault( name );

	internal ObjectDefinition Definition( string name ) => definitions.GetValueOrDefault( name );

	/// The model's 2dfx lights, or none.
	internal IReadOnlyList<ModelLight> LightsOf( int modelId ) => modelLights.TryGetValue( modelId, out var list ) ? list : Array.Empty<ModelLight>();

	/// The model's texture dictionary, from the .ide files; else one of the model's own name.
	internal string TxdOf( string model ) => definitions.TryGetValue( model, out var d ) ? d.Txd : model;

	/// A texture by name: from the model's dictionary, then generic.txd, then wherever one of that name is.
	internal Textures.Entry FindTexture( string name, string txd )
	{
		foreach ( var dictionary in new[] { txd, "generic" } )
		{
			if ( dictionary is not null && txdContents.TryGetValue( dictionary, out var set ) && set.Contains( name ) )
				return Textures.Get( txds[dictionary], name );
		}

		return textureHome.TryGetValue( name, out var home ) ? Textures.Get( txds[home], name ) : null;
	}

	/// The ball round the model's collision, and the lowest and highest corner of it, in the model's space (metres), or null without any.
	internal (float Radius, System.Numerics.Vector3 Centre, System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)? CollisionBounds( string model )
	{
		if ( !collision.TryGetValue( model, out var entry ) ) return null;
		int at = entry.Offset + 32;
		return (Rw.F32( entry.Data, at ), Rw.V3( entry.Data, at + 4 ), Rw.V3( entry.Data, at + 16 ), Rw.V3( entry.Data, at + 28 ));
	}

	/// The model's collision shapes, or an empty list. Any thread.
	internal List<ColShape> FindCollision( string model )
	{
		if ( !collision.TryGetValue( model, out var entry ) ) return new List<ColShape>();
		return Col.Read( entry.Data, entry.Offset );
	}
}
