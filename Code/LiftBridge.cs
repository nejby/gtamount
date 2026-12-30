using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The lift bridge between Staunton Island and Shoreside Vale. About every minute its middle goes up for shipping, stays
/// there a few seconds and comes down again, the counterweight going the other way, with the warning horn, the
/// lamps on its towers and the traffic held back from ten seconds before. Everybody's goes by the same time.
[Title( "GTA III Lift Bridge" ), Category( "GTA III" ), Icon( "swap_vert" )]
public sealed class LiftBridge : Component
{
	const float Metre = DffModelLoader.Scale;

	[ConVar( "gta3_bridge", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "GTA III: the lift bridge goes up and down, for everyone; the host's to set. Off, it stays down" )]
	public static bool BridgeOn { get; set; } = true;

	/// The models that go up, the one that goes down, and their stand-ins for far away.
	static readonly string[] Lifted = { "bridge_liftsec", "subbridge_lift", "loddge_liftsec" }, Weights = { "bridge_liftweight", "loddge_liftweight" };

	/// The part of the bridge that's the road.
	const string Road = "subbridge_lift";

	/// Once round, seconds: coming down until the first, down until the second, about to go up until the third, going up until the fourth, and then up.
	const float Cycle = 65.536f, Down = 10f, Warned = 40f, Rising = 50f, Raised = 60f;

	/// How far it goes up, metres.
	const float Lift = 25f;

	/// How far off it's heard, metres.
	const float WarningHeard = 450f, MotorHeard = 400f;

	public enum Stage { ComingDown, Down, AboutToRise, Rising, Up }

	/// What it's doing now.
	public static Stage Now { get; private set; } = Stage.Down;

	/// The horn's sounding, the lamps are flashing and nobody should drive onto it.
	public static bool Closed => Now != Stage.Down;

	/// The road that moves, inches: nothing of it if there's no bridge.
	static BBox span;

	sealed class Part
	{
		public GameObject Object;
		public Vector3 Home;
		public float Way;
	}

	readonly List<Part> parts = new();
	readonly SfxVoice warning = new( "bridge_open_warning", WarningHeard, 20f ), motor = new( "fishing_boat_idle", MotorHeard, 6f );
	float height, motorPitch = 1f;
	Vector3 middle;
	int settling = 30;

	static Stage StageAt( float t ) => t < Down ? Stage.ComingDown : t < Warned ? Stage.Down : t < Rising ? Stage.AboutToRise : t < Raised ? Stage.Rising : Stage.Up;

	static float HeightAt( float t ) => StageAt( t ) switch
	{
		Stage.ComingDown => Lift * (1f - t / Down),
		Stage.Rising => Lift * (t - Rising) / (Raised - Rising),
		Stage.Up => Lift,
		_ => 0f,
	};

	/// Whether a place on the road is on the part that goes up, or so many metres short of it.
	internal static bool IsOn( Vector3 at, float margin = 0f )
	{
		if ( span.Size.x < 1f ) return false;
		float more = margin * Metre;
		return at.x > span.Mins.x - more && at.x < span.Maxs.x + more && at.y > span.Mins.y - more && at.y < span.Maxs.y + more && at.z > span.Mins.z - 10f * Metre && at.z < span.Maxs.z + (Lift + 10f) * Metre;
	}

	/// Whether the lamps on its towers are lit: LIGHT_BRIDGE_FLASH1 and 2 of the game's kinds.
	internal static bool Flash( int mode, float time )
	{
		if ( !Closed ) return false;
		int ms = (int)((long)(time * 1000f) & 0x3FF);
		return mode == 13 ? (ms & 0x200) != 0 : (ms & 0x1FF) < 60;
	}

	void Find()
	{
		span = default;
		foreach ( var area in GameObject.Parent.Children )
			foreach ( var go in area.Children )
			{
				float way = Lifted.Contains( go.Name ) ? 1f : Weights.Contains( go.Name ) ? -1f : 0f;
				if ( way == 0f ) continue;
				parts.Add( new Part { Object = go, Home = go.WorldPosition, Way = way } );
				// Solid, but not part of the ground any more.
				if ( go.GetComponent<ModelCollider>() is { } solid ) solid.Static = false;
				if ( go.Name == Road && go.GetComponent<ModelRenderer>( true ) is { } road ) span = road.Bounds;
			}
		middle = span.Center;
		int rate = GTA3Mount.Current?.SampleRate( "fishing_boat_idle" ) ?? 0;
		if ( rate > 0 ) motorPitch = 5500f / rate;
	}

	protected override void OnFixedUpdate()
	{
		// After what's drawn near and what far has been worked out, which goes by where things are.
		if ( settling > 0 )
		{
			if ( --settling == 0 && !Scene.IsEditor ) Find();
			return;
		}
		if ( parts.Count == 0 ) return;

		float t = Time.Now % Cycle;
		var was = Now;
		Now = BridgeOn ? StageAt( t ) : height > 0.01f ? Stage.ComingDown : Stage.Down;
		float to = BridgeOn ? HeightAt( t ) : 0f;
		// After a stutter it hurries rather than jumps: there may be somebody on it.
		height = MathF.Abs( to - height ) > Lift * 0.5f ? to : height.Approach( to, Time.Delta * Lift / 10f * 1.6f );
		bool moved = false;
		foreach ( var part in parts )
		{
			if ( !part.Object.IsValid() ) continue;
			var at = part.Home + Vector3.Up * (height * part.Way * Metre);
			if ( part.Object.WorldPosition == at ) continue;
			part.Object.WorldPosition = at;
			moved = true;
		}
		if ( moved && sinceWoken > 0.1f ) Wake();

		// The clang as it starts and as it stops.
		if ( was != Now && Now != Stage.AboutToRise ) Sfx.Play( "col_container_1", middle, 1f, 1f, MotorHeard );
	}

	TimeSince sinceWoken = 0;

	/// What's come to rest on it (parked cars, wrecks, anything lying about) sleeps, and would stay where it is in the air as
	/// the road goes from under it.
	void Wake()
	{
		sinceWoken = 0;
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
			if ( !body.IsProxy && IsOn( body.WorldPosition, 3f ) && body.PhysicsBody is { Sleeping: true } asleep ) asleep.Sleeping = false;
	}

	protected override void OnUpdate()
	{
		if ( parts.Count == 0 ) return;
		warning.Update( middle, Closed ? 100f / 127f : 0f );
		motor.Update( middle + Vector3.Up * height * Metre, Now is Stage.ComingDown or Stage.Rising ? 1f : 0f, motorPitch );
	}

	protected override void OnDisabled()
	{
		warning.Stop();
		motor.Stop();
		foreach ( var part in parts ) if ( part.Object.IsValid() ) part.Object.WorldPosition = part.Home;
		parts.Clear();
		settling = 30;
		height = 0f;
		Now = Stage.Down;
		span = default;
	}
}
