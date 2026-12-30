using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sandbox;

namespace GTA3;

/// The Sandbox game's own components (its vehicles, its explosions) reached by name, since this
/// assembly doesn't reference the game. Through s&box's TypeLibrary: the normal game compiles
/// mounts with its code whitelist on, which rules out .NET reflection.
static class GameApi
{
	static TypeDescription TypeOf( object target ) => target is null ? null : TypeLibrary.GetType( target.GetType() );

	/// One of the game's components, by its name.
	public static Type TypeOf( string name ) => TypeLibrary.GetType( name )?.TargetType;

	public static PropertyDescription Property( object target, string name ) => TypeOf( target )?.GetProperty( name );

	public static FieldDescription Field( object target, string name ) => TypeOf( target )?.Fields.FirstOrDefault( f => f.IsNamed( name ) );

	public static object Get( object target, string name ) => Property( target, name )?.GetValue( target );

	/// Reads a property each time it's called, or null if the target has none of that name and type.
	public static Func<T> Getter<T>( object target, string name )
	{
		var property = Property( target, name );
		return property is null || property.PropertyType != typeof( T ) ? null : () => (T)property.GetValue( target );
	}

	/// One of the target's methods as a delegate, or null.
	public static T Method<T>( object target, string name ) where T : Delegate =>
		TypeOf( target )?.Methods.FirstOrDefault( m => m.IsNamed( name ) )?.CreateDelegate<T>( target );
}

/// Spreads work over the engine's worker threads.
static class Workers
{
	const int Helpers = 7;

	/// Runs the body for every index, here and on the workers, and returns when all are done. Never waits for a
	/// worker to start: none do while the engine holds the main thread, as when it's mounting, and then it's all done here.
	public static void For( int count, Action<int> body )
	{
		int next = -1, done = 0;
		Exception failed = null;
		void Work()
		{
			for ( int i = Interlocked.Increment( ref next ); i < count; i = Interlocked.Increment( ref next ) )
			{
				try { body( i ); }
				catch ( Exception e ) { failed = e; }
				Interlocked.Increment( ref done );
			}
		}

		for ( int i = Math.Min( Helpers, count - 1 ); i > 0; i-- ) _ = GameTask.RunInThreadAsync( Work );
		Work();
		// Only what the workers are in the middle of is left.
		while ( Interlocked.CompareExchange( ref done, 0, 0 ) < count ) { }
		if ( failed is not null ) throw new Exception( failed.Message, failed );
	}
}
