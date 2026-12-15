using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class TrevorNpcPrefab : ResourceLoader<GtaMount>
{
	const string ModelPath = "mount://gtav/models/characters/trevor.vmdl";
	const string CitizenPath = "models/citizen/citizen.vmdl";
	const string Template = "entities/sents/npc/scientist.prefab";

	internal static void Register( MountContext context )
	{
		var loader = new TrevorNpcPrefab();
		loader.Tags.Add( "npc" );
		loader.Tags.Add( "title:Trevor" );
		context.Add( ResourceType.PrefabFile, "characters/trevor", loader );
	}

	protected override object Load()
	{
		if ( PrefabFile.Load( Template )?.RootObject?.DeepClone() is not JsonObject root )
			return null;

		var model = Model.Load( ModelPath );
		var citizen = Model.Load( CitizenPath );
		if ( !model.IsValid() || model.IsError || !citizen.IsValid() || citizen.IsError )
			return null;

		var components = root["Components"].AsArray();
		var behavior = components.OfType<JsonObject>().First( component => (string)component["__type"] == "Sandbox.Npcs.Scientist.ScientistNpc" );
		behavior["DisplayName"] = "Trevor";
		foreach ( string voice in new[] { "FollowVoice", "IdleVoice", "ScaredVoice", "StayVoice", "StuckVoice" } )
			behavior.Remove( voice );
		components.Remove( components.OfType<JsonObject>().First( component => (string)component["__type"] == "Sandbox.Npcs.NpcOutfits" ) );
		var rootChildren = root["Children"].AsArray();
		foreach ( var child in rootChildren.OfType<JsonObject>().Where( child => child["Components"]?.AsArray().Any(
			component => (string)component["__type"] is "ThumbnailCamera" or "Sandbox.ThumbnailCamera" ) == true ).ToArray() )
			rootChildren.Remove( child );

		var driverNode = rootChildren.OfType<JsonObject>().First( child => (string)child["Name"] == "citizen" );
		var driverComponents = driverNode["Components"].AsArray();
		driverComponents.Remove( driverComponents.OfType<JsonObject>().First( component => (string)component["__type"] == "Sandbox.Dresser" ) );
		var rendererNode = driverComponents.OfType<JsonObject>().First( component => (string)component["__type"] == "Sandbox.SkinnedModelRenderer" );
		rendererNode["Model"] = CitizenPath;
		rendererNode.Remove( "Animation" );
		rendererNode["AnimationGraph"] = "models/citizen/citizen.vanmgrph";
		rendererNode["RenderOptions"] = new JsonObject { ["GameLayer"] = false };
		rendererNode["RenderType"] = "Off";
		var children = driverNode["Children"].AsArray();
		foreach ( var child in children.OfType<JsonObject>().Where( child => child["Components"]?.AsArray().Any(
			component => (string)component["__type"] == "Sandbox.SkinnedModelRenderer" ) == true ).ToArray() )
			children.Remove( child );

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", "Trevor" )
			.WithMetadata( "Category", "Npc/Humanoid" ).WithMetadata( "PreviewModel", ModelPath );
		using ( builder.Scope() )
		{
			SceneUtility.MakeIdGuidsUnique( root );
			var actor = new GameObject( false, "Trevor" );
			actor.Deserialize( root );
			actor.Name = "Trevor";
			var driver = actor.Children.First( child => child.Name == "citizen" ).Components.Get<SkinnedModelRenderer>();
			var skin = new GameObject( driver.GameObject, true, "Trevor model" ).Components.Create<SkinnedModelRenderer>();
			skin.Model = model;
			skin.UseAnimGraph = false;
#if !GTAV_STOCK_ENGINE
			skin.BoneRetargetMap = model.Bones.AllBones
				.Where( bone => bone.Name is not ("SKEL_ROOT" or "RB_L_ArmRoll" or "RB_R_ArmRoll" or "RB_L_ForeArmRoll" or "RB_R_ForeArmRoll")
					&& ManagedReader.CitizenBoneMap.CitizenName( bone.Name ) is not null )
				.ToDictionary( bone => bone.Name, bone => ManagedReader.CitizenBoneMap.CitizenName( bone.Name ) );
			actor.Components.Get<Sandbox.Npcs.BaseNpc>().RagdollRenderer = skin;
#endif
			skin.BoneMergeTarget = driver;
		}
		return builder.Create();
	}
}
