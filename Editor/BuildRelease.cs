using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Editor;
using Sandbox;

/// Puts together what people install, in build/gtamount: the mount compiled to a .dll instead of its Code folder, its shaders,
/// the map's picture and "Choose GTA III folder.bat". That folder goes in s&box's mounts folder as it is.
/// The .dll is what the editor itself has just compiled from Code, by the rules every mount is held to.
/// Editor only; not part of the mount.
public static class BuildRelease
{
	[Menu( "Editor", "GTA III/Build release", "inventory_2" )]
	[ConCmd( "gta3_build_release", Help = "GTA III: compiles the mount into build/gtamount, ready to be put in s&box's mounts folder" )]
	public static void Build()
	{
		try
		{
			var project = Project.Current;
			var root = project.GetRootPath();
			var name = $"package.local.{project.Config.Ident}.dll";
			var dll = Compiled( project ) ?? throw new Exception( "the code hasn't compiled; see the errors in the console" );

			var release = Path.Combine( root, "build", "gtamount" );
			if ( System.IO.Directory.Exists( release ) ) System.IO.Directory.Delete( release, true );
			System.IO.Directory.CreateDirectory( release );
			File.WriteAllBytes( Path.Combine( release, name ), dll );

			int shaders = Copy( root, release, Path.Combine( "Assets", "shaders" ), "*.shader_c" );
			int pictures = Copy( root, release, Path.Combine( "Mounts", "gta3", "thumbs" ), "*.vtex_c" );
			File.Copy( Path.Combine( root, "Choose GTA III folder.bat" ), Path.Combine( release, "Choose GTA III folder.bat" ) );

			// Without them the map looks wrong, or not at all.
			int sources = System.IO.Directory.GetFiles( Path.Combine( root, "Assets", "shaders" ), "*.shader" ).Length;
			if ( shaders != sources ) Log.Warning( $"GTA III: {sources} shaders but {shaders} of them compiled" );
			Log.Info( $"GTA III: release built in {release}: {name} ({dll.Length / 1024} KB), {shaders} shaders, {pictures} picture(s)" );
		}
		catch ( Exception e ) { Log.Warning( $"GTA III: couldn't build the release: {(e.InnerException ?? e).Message}" ); }
	}

	/// What the editor's compiler last made of the project's Code. It offers no public way to it, so it's reached by name.
	static byte[] Compiled( Project project )
	{
		var output = Get( Get( project, "Compiler" ), "Output" );
		return Get( output, "Successful" ) is false ? null : Get( output, "AssemblyData" ) as byte[];
	}

	static object Get( object from, string name ) => from?.GetType().GetProperty( name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic )?.GetValue( from );

	static int Copy( string root, string release, string folder, string pattern )
	{
		var to = System.IO.Directory.CreateDirectory( Path.Combine( release, folder ) ).FullName;
		var files = System.IO.Directory.GetFiles( Path.Combine( root, folder ), pattern );
		foreach ( var file in files ) File.Copy( file, Path.Combine( to, Path.GetFileName( file ) ) );
		return files.Length;
	}
}
