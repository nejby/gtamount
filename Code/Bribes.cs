using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GTA3;

/// The police bribes: the game's own stars, spinning where its script puts them. Walked or driven through they take one
/// star off, and are back five minutes later. Only there with the police switched on.
[Title( "GTA III Police Bribes" ), Category( "GTA III" ), Icon( "stars" )]
public sealed class MapBribes : Component
{
	const float Metre = DffModelLoader.Scale;

	/// Until there's another, seconds; how near is taking it, on foot and by car; and how far off they're shown: metres.
	const float Again = 300f, OnFoot = 1.35f, ByCar = 2f, Shown = 120f;

	readonly Dictionary<int, GameObject> stars = new();
	List<Vector3> places;
	readonly Dictionary<int, float> grounds = new();
	TimeSince sinceLook = 10f;

	Vector3 At( int i )
	{
		var at = places[i];
		// Some are put on whatever ground there is.
		if ( at.z < -50f )
		{
			if ( !grounds.TryGetValue( i, out float ground ) )
			{
				var hit = Scene.Trace.Ray( at.WithZ( 120f ) * Metre, at.WithZ( -20f ) * Metre ).WithoutTags( "player", "trigger", "water", "debris", Ped.Tag ).IgnoreDynamic().Run();
				if ( !hit.Hit ) return at * Metre;
				grounds[i] = ground = hit.HitPosition.z / Metre + 1f;
			}
			at.z = ground;
		}
		return at * Metre;
	}

	protected override void OnUpdate()
	{
		if ( sinceLook > 0.2f )
		{
			sinceLook = 0;
			Look();
		}
		foreach ( var star in stars.Values ) if ( star.IsValid() ) star.LocalRotation = Rotation.FromYaw( Time.Now * 105f % 360f );
	}

	protected override void OnDisabled()
	{
		foreach ( var star in stars.Values ) star?.Destroy();
		stars.Clear();
	}

	void Look()
	{
		if ( GTA3Mount.Current is not { } host || Scene.Camera is not { } camera || CitySession.Current is not { } session ) return;
		places ??= host.Bribes.ToList();
		for ( int i = 0; i < places.Count; i++ )
		{
			var at = At( i );
			bool there = MapWanted.On && !(session.Bribed.TryGetValue( i, out float back ) && Time.Now < back);
			bool near = there && (at - camera.WorldPosition).Length < Shown * Metre;
			if ( near != stars.ContainsKey( i ) )
			{
				if ( near ) stars[i] = Show( host, at );
				else { stars[i]?.Destroy(); stars.Remove( i ); }
			}
			if ( !there || !Networking.IsHost ) continue;
			foreach ( var viewer in Viewers.Of( Scene ) )
			{
				if ( !viewer.Player.IsValid() || MapWanted.LevelOf( viewer.Player ) == 0 ) continue;
				var car = PassengerSeat.RideOf( viewer.Player );
				var to = at - (car ?? viewer.Player).WorldPosition;
				bool touched = car.IsValid() ? Touches( car, at ) : MathF.Abs( to.z ) < 2f * Metre && to.WithZ( 0 ).Length < OnFoot * Metre;
				if ( !touched ) continue;
				session.Bribed[i] = Time.Now + Again;
				MapWanted.Bribe( viewer.Player );
				Everyone.Hear( "pickup_1_left", at, 1f, 1f, 25f );
				break;
			}
		}
	}

	static bool Touches( GameObject car, Vector3 at )
	{
		var box = car.GetComponent<ModelRenderer>()?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 100f );
		return box.Grow( ByCar * 0.5f * Metre ).Contains( car.WorldTransform.PointToLocal( at ) );
	}

	GameObject Show( GTA3Mount host, Vector3 at )
	{
		var go = new GameObject( GameObject, true, "Bribe" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.WorldPosition = at;
		if ( host.FindModel( "bribe" ) is { } model ) go.Components.Create<ModelRenderer>().Model = Model.Load( model.Path );
		return go;
	}
}
