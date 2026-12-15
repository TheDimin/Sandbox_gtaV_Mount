using System;
using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponPrefab( string template, string title, string model, string heldPath, string modelName = null, string weaponId = null,
	string magazineComponent = null, ManagedReader.WeaponDefinitions.MountedComponent? gripComponent = null,
	ManagedReader.WeaponDefinitions.OpticComponent? opticComponent = null,
	ManagedReader.WeaponDefinitions.MountedComponent? lightComponent = null,
	ManagedReader.WeaponDefinitions.MountedComponent? suppressorComponent = null, int paletteRow = -1,
	ManagedReader.WeaponDefinitions.MountedComponent? barrelComponent = null,
	ManagedReader.WeaponDefinitions.BodyVariant? bodyVariant = null,
	ManagedReader.WeaponDefinitions.MountedComponent? railCoverComponent = null ) : ResourceLoader<GtaMount>
{
	PrefabFile prefab;

	readonly record struct Weapon( string Model, string Id, string Title, string Template );

	static readonly System.Linq.ILookup<string, Weapon> Weapons = new Weapon[]
	{
		new( "w_me_knife_01", "knife", "Knife", "crowbar" ),
		new( "w_me_nightstick", "nightstick", "Nightstick", "crowbar" ),
		new( "w_me_hammer", "hammer", "Hammer", "crowbar" ),
		new( "w_me_bat", "baseball_bat", "Baseball Bat", "crowbar" ),
		new( "w_me_gclub", "golfclub", "Golf Club", "crowbar" ),
		new( "w_me_crowbar", "crowbar", "Crowbar", "crowbar" ),
		new( "w_pi_pistol", "pistol", "Pistol", "usp" ),
		new( "w_pi_combatpistol", "combat_pistol", "Combat Pistol", "usp" ),
		new( "w_pi_appistol", "appistol", "AP Pistol", "usp" ),
		new( "w_pi_pistol50", "pistol50", "Pistol .50", "colt1911" ),
		new( "w_sb_microsmg", "microsmg", "Micro SMG", "mp5" ),
		new( "w_sb_smg", "smg", "SMG", "mp5" ),
		new( "w_sb_assaultsmg", "assaultsmg", "Assault SMG", "mp5" ),
		new( "w_ar_assaultrifle", "assault_rifle", "Assault Rifle", "m4a1" ),
		new( "w_ar_carbinerifle", "carbine_rifle", "Carbine Rifle", "m4a1" ),
		new( "w_ar_advancedrifle", "advancedrifle", "Advanced Rifle", "m4a1" ),
		new( "w_mg_mg", "mg", "MG", "m4a1" ),
		new( "w_mg_combatmg", "combatmg", "Combat MG", "m4a1" ),
		new( "w_sg_pumpshotgun", "pump_shotgun", "Pump Shotgun", "shotgun" ),
		new( "w_sg_sawnoff", "sawnoffshotgun", "Sawed-Off Shotgun", "shotgun" ),
		new( "w_sg_assaultshotgun", "assaultshotgun", "Assault Shotgun", "shotgun" ),
		new( "w_sg_bullpupshotgun", "bullpupshotgun", "Bullpup Shotgun", "shotgun" ),
		new( "w_pi_stungun", "stungun", "Stun Gun", "usp" ),
		new( "w_pi_stungun", "stungun_mp", "Stun Gun (GTA Online)", "usp" ),
		new( "w_pi_stungun", "tranquilizer", "Tranquilizer", "usp" ),
		new( "w_sr_sniperrifle", "sniper_rifle", "Sniper Rifle", "sniper" ),
		new( "w_sr_heavysniper", "heavysniper", "Heavy Sniper", "sniper" ),
		new( "w_lr_grenadelauncher", "grenadelauncher", "Grenade Launcher", "mp5" ),
		new( "w_lr_grenadelauncher", "grenadelauncher_smoke", "Tear Gas Launcher", "mp5" ),
		new( "w_lr_rpg", "rpg", "RPG", "rpg" ),
		new( "w_mg_minigun", "minigun", "Minigun", "m4a1" ),
		new( "w_ex_grenadefrag", "grenade", "Grenade", "grenade" ),
		new( "w_ex_pe", "stickybomb", "Sticky Bomb", "grenade" ),
		new( "w_ex_grenadesmoke", "smokegrenade", "Tear Gas", "grenade" ),
		new( "w_ex_grenadesmoke", "bzgas", "BZ Gas", "grenade" ),
		new( "w_ex_molotov", "molotov", "Molotov", "grenade" ),
		new( "w_am_fire_exting", "fireextinguisher", "Fire Extinguisher", "crowbar" ),
		new( "w_am_jerrycan", "petrolcan", "Jerry Can", "crowbar" ),
		new( "w_am_digiscanner", "digiscanner", "Digiscanner", "crowbar" ),
		new( "w_am_baseball", "ball", "Ball", "grenade" ),
		new( "w_am_flare", "flare", "Flare", "grenade" ),
		new( "w_me_bottle", "bottle", "Bottle", "crowbar" ),
		new( "w_pi_sns_pistol", "sns_pistol", "SNS Pistol", "usp" ),
		new( "w_pi_heavypistol", "heavy_pistol", "Heavy Pistol", "colt1911" ),
		new( "w_ar_bullpuprifle", "bullpuprifle", "Bullpup Rifle", "m4a1" ),
		new( "w_ar_specialcarbine", "specialcarbine", "Special Carbine", "m4a1" ),
		new( "w_pi_sns_pistolmk2", "snspistol_mk2", "SNS Pistol Mk II", "usp" ),
		new( "w_sr_marksmanriflemk2", "marksmanrifle_mk2", "Marksman Rifle Mk II", "sniper" ),
		new( "w_sg_pumpshotgunmk2", "pumpshotgun_mk2", "Pump Shotgun Mk II", "shotgun" ),
		new( "w_ar_bullpupriflemk2", "bullpup_rifle_mk2", "Bullpup Rifle Mk II", "m4a1" ),
		new( "w_ar_specialcarbinemk2", "special_carbine_mk2", "Special Carbine Mk II", "m4a1" ),
		new( "w_am_papers_xm3", "acidpackage", "Acid Package", "grenade" ),
		new( "w_me_candy_xm3", "candycane", "Candy Cane", "crowbar" ),
		new( "w_ar_railgun_xm3", "railgunxm3", "Railgun", "m4a1" ),
		new( "w_pi_pistol_xm3", "pistolxm3", "WM 29 Pistol", "usp" ),
		new( "w_pi_raygun", "raypistol", "Up-n-Atomizer", "usp" ),
		new( "w_ar_srifle", "raycarbine", "Unholy Hellbringer", null ),
		new( "w_mg_sminigun", "rayminigun", "Widowmaker", "m4a1" ),
		new( "w_pi_wep1_gun", "doubleaction", "Double-Action Revolver", "revolver" ),
		new( "w_ex_snowball", "snowball", "Snowball", "grenade" ),
		new( "w_ex_apmine", "proxmine", "Proximity Mine", "grenade" ),
		new( "w_lr_homing", "hominglauncher", "Homing Launcher", "rpg" ),
		new( "w_pi_revolvermk2", "revolver_mk2", "Heavy Revolver Mk II", "revolver" ),
		new( "w_sb_gusenberg", "gusenberg", "Gusenberg Sweeper", "m4a1" ),
		new( "w_me_dagger", "dagger", "Antique Cavalry Dagger", "crowbar" ),
		new( "w_pi_vintage_pistol", "vintagepistol", "Vintage Pistol", "colt1911" ),
		new( "w_ar_musket", "musket", "Musket", "shotgun" ),
		new( "w_lr_firework", "firework", "Firework Launcher", "rpg" ),
		new( "w_me_hatchet", "hatchet", "Hatchet", "crowbar" ),
		new( "w_ar_railgun", "railgun", "Railgun", "m4a1" ),
		new( "w_sg_heavyshotgun", "heavyshotgun", "Heavy Shotgun", "shotgun" ),
		new( "w_sr_marksmanrifle", "marksmanrifle", "Marksman Rifle", "sniper" ),
		new( "w_pi_ceramic_pistol", "ceramicpistol", "Ceramic Pistol", "usp" ),
		new( "w_ar_bullpuprifleh4", "militaryrifle", "Military Rifle", "m4a1" ),
		new( "w_sg_pumpshotgunh4", "combatshotgun", "Combat Shotgun", "shotgun" ),
		new( "w_ch_jerrycan", "hazardcan", "Hazardous Jerry Can", "crowbar" ),
		new( "w_pi_flaregun", "flaregun", "Flare Gun", "usp" ),
		new( "w_pi_singleshoth4", "gadgetpistol", "Perico Pistol", "usp" ),
		new( "w_pi_wep2_gun", "navyrevolver", "Navy Revolver", "revolver" ),
		new( "w_me_knuckle", "knuckle", "Knuckle Duster", "fists" ),
		new( "w_sb_pdw", "combatpdw", "Combat PDW", "mp5" ),
		new( "w_pi_singleshot", "marksmanpistol", "Marksman Pistol", null ),
		new( "w_sg_doublebarrel", "dbshotgun", "Double Barrel Shotgun", "shotgun" ),
		new( "w_me_machette_lr", "machete", "Machete", "crowbar" ),
		new( "w_sb_compactsmg", "machinepistol", "Machine Pistol", "mp5" ),
		new( "w_ar_assaultrifle_smg", "compactrifle", "Compact Rifle", "m4a1" ),
		new( "w_me_flashlight", "flashlight", "Flashlight", "crowbar" ),
		new( "w_me_switchblade", "switchblade", "Switchblade", "crowbar" ),
		new( "w_pi_revolver", "heavy_revolver", "Heavy Revolver", "revolver" ),
		new( "w_lr_compactgl", "compactlauncher", "Compact Grenade Launcher", "mp5" ),
		new( "w_sb_minismg", "minismg", "Mini SMG", "mp5" ),
		new( "w_me_wrench", "wrench", "Pipe Wrench", "crowbar" ),
		new( "w_sg_sweeper", "autoshotgun", "Sweeper Shotgun", "shotgun" ),
		new( "w_me_poolcue", "poolcue", "Pool Cue", "crowbar" ),
		new( "w_me_battleaxe", "battleaxe", "Battle Axe", "crowbar" ),
		new( "w_ex_pipebomb", "pipebomb", "Pipe Bomb", "grenade" ),
		new( "w_ar_carbineriflemk2", "carbine_rifle_mk2", "Carbine Rifle Mk II", "m4a1" ),
		new( "w_mg_combatmgmk2", "combatmg_mk2", "Combat MG Mk II", "m4a1" ),
		new( "w_sb_smgmk2", "smg_mk2", "SMG Mk II", "mp5" ),
		new( "w_ar_assaultriflemk2", "assault_rifle_mk2", "Assault Rifle Mk II", "m4a1" ),
		new( "w_sr_heavysnipermk2", "heavy_sniper_mk2", "Heavy Sniper Mk II", "sniper" ),
		new( "w_pi_pistolmk2", "pistol_mk2", "Pistol Mk II", "usp" ),
		new( "w_me_stonehatchet", "stone_hatchet", "Stone Hatchet", "crowbar" ),
		new( "w_ar_carbinerifle_reh", "tacticalrifle", "Service Carbine", "m4a1" ),
		new( "w_am_digiscanner_reh", "metaldetector", "Metal Detector", "crowbar" ),
		new( "w_sr_precisionrifle_reh", "precisionrifle", "Precision Rifle", "sniper" ),
		new( "w_ar_heavyrifleh", "heavyrifle", "Heavy Rifle", "m4a1" ),
		new( "w_am_jerrycan_sf", "fertilizercan", "Fertilizer Can", "crowbar" ),
		new( "w_lr_compactml", "emplauncher", "Compact EMP Launcher", "mp5" ),
		new( "w_pi_pistolsmg_m31", "tecpistol", "Tactical SMG", null ),
		new( "w_lr_compactsl_m32", "snowlauncher", "Snowball Launcher", "mp5" ),
		new( "w_sl_battlerifle_m32", "battlerifle", "Battle Rifle", "m4a1" ),
		new( "w_am_hackdevice_m32", "hackingdevice", "Hacking Device", "crowbar" ),
		new( "w_me_rod_m41", "stunrod", "The Shocker", "crowbar" ),
		new( "w_ar_bullpupriflem42", "strickler", "El Strickler", null ),
		new( "w_am_papers_xm3", "newspaper", "Newspaper", "grenade" ),
		new( "w_am_case", "briefcase", "Briefcase", "crowbar" ),
		new( "w_am_brfcase", "briefcase_02", "Briefcase Variant", "crowbar" ),
		new( "w_am_weaponcasem51", "briefcase_03", "Weapon Case", "crowbar" ),
		new( "w_ex_birdshat", "bird_crap", "Bird Droppings", "grenade" ),
	}.ToLookup( x => x.Model, System.StringComparer.OrdinalIgnoreCase );

	static string WeaponModelName( string name ) => name.StartsWith( "fragments/", System.StringComparison.OrdinalIgnoreCase )
		? name["fragments/".Length..]
		: name;

	internal static bool IsWeaponModel( string name ) => Weapons.Contains( WeaponModelName( name ) );
	internal static bool IsThrowableModel( string name ) => Weapons[WeaponModelName( name )].Any( weapon => weapon.Template == "grenade" );

	internal const string SwitchbladeViewDraw = "anim@weapons@first_person@aim_idle@generic@melee@switchblade@aim_trans@unholster_to_idle";
	internal const string SwitchbladeWorldDraw = "anim@melee@switchblade@holster";

	internal static (string Fire, string Reload) AnimationDictionaries( string name )
	{
		if ( name == "w_me_switchblade" )
			return (SwitchbladeWorldDraw, null);
		if ( name == "w_pi_raygun" )
			return ("anim@weapons@pistol@space_pistol", null);
		if ( name == "w_ar_srifle" )
			return ("anim@weapons@rifle@space_rifle", null);
		if ( name == "w_ar_railgun_xm3" )
			return ("weapons@rifle@lo@rail_gun", "weapons@rifle@lo@rail_gun_str");
		if ( name == "w_sb_smg" )
			return ("weapons@rifle@lo@smg", "weapons@first_person@aim_rng@generic@submachine_gun@smg@str");
		if ( name == "w_mg_mg" )
			return (null, "weapons@machinegun@mg_str");
		if ( name == "w_mg_sminigun" )
			return ("anim@weapons@heavy@space_cannon", null);
		if ( name is "w_ar_bullpupriflemk2" or "w_ar_bullpupriflem42" )
			return ("anim@weapons@submg@bullpup_rifle", null);
		if ( name == "w_ar_assaultriflemk2" )
			return ("weapons@rifle@hi@assault_rifle", null);
		if ( name == "w_sb_gusenberg" )
			return ("weapons@machinegun@combat_mg", "anim@weapons@machinegun@gusenberg_str");
		if ( name == "w_ar_bullpuprifleh4" )
			return ("anim@weapons@submg@military_rifle@", "anim@weapons@submg@military_rifle_str@");
		if ( name == "w_sg_pumpshotgunh4" )
			return ("anim@weapons@rifle@lo@combat_shotgun@", "anim@weapons@first_person@aim_rng@generic@rifle@combat_shotgun@str");
		if ( name == "w_pi_singleshoth4" )
			return ("anim@weapons@pistol@gadget_pistol@", "anim@weapons@first_person@aim_rng@generic@pistol@gadget_pistol@str");

		string fire = name switch
		{
			"w_pi_pistol" => "weapons@pistol@pistol",
			"w_pi_combatpistol" => "weapons@pistol@combat_pistol",
			"w_pi_pistol50" => "weapons@pistol@pistol_50",
			"w_pi_appistol" => "weapons@pistol@ap_pistol",
			"w_sb_microsmg" => "weapons@submg@micro_smg",
			"w_ar_assaultrifle" => "weapons@rifle@hi@assault_rifle",
			"w_ar_carbinerifle" => "weapons@rifle@lo@carbine",
			"w_ar_advancedrifle" => "weapons@submg@advanced_rifle",
			"w_ar_specialcarbine" => "anim@weapons@rifle@lo@spcarbine",
			"w_ar_bullpuprifle" => "anim@weapons@submg@bullpup_rifle",
			"w_sb_pdw" => "anim@weapons@rifle@lo@pdw",
			"w_mg_combatmg" or "w_mg_combatmgmk2" => "weapons@machinegun@combat_mg",
			"w_pi_ceramic_pistol" => "anim@weapons@pistol@ceramic_pistol",
			"w_sg_pumpshotgun" => "weapons@rifle@lo@pump",
			"w_sg_sweeper" => "anim@weapons@rifle@lo@sweeper",
			"w_sg_doublebarrel" => "anim@weapons@rifle@lo@dbshot",
			"w_sg_sawnoff" => "weapons@rifle@lo@sawnoff",
			"w_sg_assaultshotgun" => "weapons@rifle@lo@shotgun_assault",
			"w_sg_bullpupshotgun" => "weapons@rifle@lo@shotgun_bullpup",
			"w_sr_sniperrifle" => "weapons@rifle@hi@sniper_rifle",
			"w_sr_heavysniper" => "weapons@rifle@lo@sniper_heavy",
			_ => null
		};
		return fire is null ? default : (fire, fire + "_str");
	}

	internal static void Register( GtaMount mount, MountContext context, string modelName, AssetLoader asset, UnlistedCatalog unlisted )
	{
		string thumbnail = AssetLoader.RegisterThumbnail( context, asset.SourceEntry );
		var hands = new AssetLoader( new Entry( Kind.WeaponHands, 0, 0, modelName ) ) { Flags = ResourceFlags.DeveloperOnly };
		context.Add( ResourceType.Model, $"weapon-hands/{modelName}", hands );
		foreach ( var weapon in Weapons[WeaponModelName( modelName )] )
		{
			string model = $"mount://gtav/models/{modelName}.vmdl";
			string path = $"weapons/{weapon.Id}";
			string sourceTemplate = weapon.Template ?? FindStandardFirearmTemplate( mount, weapon );
			string title = sourceTemplate is null ? $"WIP {weapon.Title}" : weapon.Title;
			string template = null, heldPath = null;
			if ( sourceTemplate is { } source )
			{
				string authored = $"weapons/{source}/{source}";
				string worldTemplate = source == "fists" ? "weapons/crowbar/crowbar_wm.prefab" : authored + "_wm.prefab";
				string heldModel = model;
				if ( mount.NeedsWeaponAnimationVariant( modelName, weapon.Id ) )
				{
					string variant = $"models/{modelName}/weapon/{weapon.Id}";
					context.Add( ResourceType.Model, variant, new AssetLoader( asset.SourceEntry with { WeaponId = weapon.Id } ) );
					heldModel = $"mount://gtav/{variant}.vmdl";
				}
				context.Add( ResourceType.Model, $"weapon-hands/by-weapon/{weapon.Id}",
					new AssetLoader( new Entry( Kind.WeaponHands, 0, 0, modelName ) { WeaponId = weapon.Id } ) { Flags = ResourceFlags.DeveloperOnly } );
				context.Add( ResourceType.PrefabFile, $"{path}/world", new WeaponPrefab( worldTemplate, title, heldModel, null, modelName, weapon.Id ) );
				context.Add( ResourceType.PrefabFile, $"{path}/view", new WeaponPrefab( authored + "_vm.prefab", title, heldModel, null, modelName, weapon.Id ) );
				template = authored + ".prefab";
				heldPath = $"mount://gtav/{path}/world.prefab";
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalBodyVariants: { } bodies } finishDefinition )
				{
					foreach ( var body in bodies )
					{
						if ( !unlisted.TryFind( $"models/{body.Model}.vmdl", out var bodyEntry, out _ ) || bodyEntry.Kind != Kind.Model )
							continue;
						if ( finishDefinition.Attachments.Any( option => option.IsDefault &&
							body.ComponentModels.TryGetValue( option.Component, out var replacement ) &&
							!unlisted.TryFind( $"models/{replacement}.vmdl", out _, out _ ) ) )
							continue;
						string key = body.Id.ToLowerInvariant();
						string finish = $"{path}/finishes/{key}";
						string bodyAsset = $"models/{body.Model}/weapon/{weapon.Id}/{key}";
						string heldBody = $"mount://gtav/{bodyAsset}.vmdl";
						context.Add( ResourceType.Model, bodyAsset,
							new AssetLoader( bodyEntry with { WeaponId = weapon.Id, WeaponAnimationModel = modelName } ) );
						AssetLoader.RegisterThumbnail( context, bodyEntry );
						var magazineChoices = new System.Collections.Generic.List<(string Component, string Model)> { (null, heldBody) };
						if ( finishDefinition is { FireType: "INSTANT_HIT" or "DELAYED_HIT", Magazines: { } finishMagazines } )
						{
							foreach ( var option in finishDefinition.Attachments.Where( option => option.Bone == "WAPClip" && !option.IsDefault )
								.DistinctBy( option => option.Component ) )
							{
								if ( !finishMagazines.TryGetValue( option.Component, out var clip ) ||
									!SupportsMagazine( mount, clip ) || !HasReplacement( option.Component ) )
									continue;
								string magazineAsset = $"{bodyAsset}/{option.Component.ToLowerInvariant()}";
								context.Add( ResourceType.Model, magazineAsset, new AssetLoader( bodyEntry with
								{
									WeaponId = weapon.Id, WeaponAnimationModel = modelName, MagazineComponent = option.Component
								} ) );
								magazineChoices.Add( (option.Component, $"mount://gtav/{magazineAsset}.vmdl") );
							}
						}

						var finishLights = (finishDefinition.OptionalLights ?? []).DistinctBy( part => part.Id ).Where( part => HasReplacement( part.Id ) )
							.Select( part => (ManagedReader.WeaponDefinitions.MountedComponent?)part ).Prepend( null ).ToArray();
						var finishSuppressors = (finishDefinition.OptionalSuppressors ?? []).DistinctBy( part => part.Id ).Where( part => HasReplacement( part.Id ) )
							.Select( part => (ManagedReader.WeaponDefinitions.MountedComponent?)part ).Prepend( null ).ToArray();
						var finishOptics = (finishDefinition.OptionalOptics ?? []).DistinctBy( part => part.Id ).Where( part => HasReplacement( part.Id ) )
							.Select( part => (ManagedReader.WeaponDefinitions.OpticComponent?)part ).Prepend( null ).ToArray();
						foreach ( var (magazine, heldModelPath) in magazineChoices )
						foreach ( var light in finishLights )
						foreach ( var suppressor in finishSuppressors )
						foreach ( var optic in finishOptics )
						{
							if ( SameSlot( light?.WeaponBone, suppressor?.WeaponBone ) || SameSlot( light?.WeaponBone, optic?.WeaponBone ) ||
								SameSlot( suppressor?.WeaponBone, optic?.WeaponBone ) ||
								magazine is not null && (light?.WeaponBone == "WAPClip" || suppressor?.WeaponBone == "WAPClip" || optic?.WeaponBone == "WAPClip") )
								continue;
							string preset = finish + ComponentPath( "magazines", magazine ) + ComponentPath( "lights", light?.Id ) +
								ComponentPath( "suppressors", suppressor?.Id ) + ComponentPath( "optics", optic?.Id );
							AddPreset( context, preset, heldModelPath, magazine, light, suppressor, optic );
						}

						bool HasReplacement( string id ) => body.ComponentModels.TryGetValue( id, out var replacement ) &&
							unlisted.TryFind( $"models/{replacement}.vmdl", out _, out _ );

						static bool SameSlot( string a, string b ) => a is not null && string.Equals( a, b, StringComparison.OrdinalIgnoreCase );

						static string ComponentPath( string category, string id ) => id is null ? "" : $"/{category}/{id.ToLowerInvariant()}";

						void AddPreset( MountContext context, string variant, string heldModelPath, string magazine = null,
							ManagedReader.WeaponDefinitions.MountedComponent? light = null,
							ManagedReader.WeaponDefinitions.MountedComponent? suppressor = null,
							ManagedReader.WeaponDefinitions.OpticComponent? optic = null )
						{
							context.Add( ResourceType.PrefabFile, $"{variant}/world", Make( worldTemplate, heldModelPath ) );
							context.Add( ResourceType.PrefabFile, $"{variant}/view", Make( authored + "_vm.prefab", heldModelPath ) );
							context.Add( ResourceType.PrefabFile, variant,
								Make( template, $"mount://gtav/models/{body.Model}.vmdl", $"mount://gtav/{variant}/world.prefab" ) );

							WeaponPrefab Make( string donor, string assetPath, string world = null ) =>
								new( donor, title, assetPath, world, modelName, weapon.Id, magazine,
									opticComponent: optic, lightComponent: light, suppressorComponent: suppressor,
									paletteRow: body.TintIndex, bodyVariant: body );
						}
					}
				}
				if ( HasVerifiedPalette( weapon.Model ) &&
					mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) )?.TintSpecs is { } tints )
				{
					for ( int row = 1; row < Math.Min( tints.Rows.Count, 32 ); row++ )
					{
						if ( tints.Rows[row] is null ) continue;
						string variant = $"{path}/finishes/{row}";
						string variantTitle = $"{title} (Tint row {row})";
						context.Add( ResourceType.PrefabFile, $"{variant}/world",
							new WeaponPrefab( worldTemplate, variantTitle, heldModel, null, modelName, weapon.Id, paletteRow: row ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view",
							new WeaponPrefab( authored + "_vm.prefab", variantTitle, heldModel, null, modelName, weapon.Id, paletteRow: row ) );
						context.Add( ResourceType.PrefabFile, variant,
							new WeaponPrefab( template, variantTitle, model, $"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, paletteRow: row ) );
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalSuppressors: { } suppressors } )
				{
					foreach ( var suppressor in suppressors.DistinctBy( part => part.Id ) )
					{
						string variant = $"{path}/suppressors/{suppressor.Id.ToLowerInvariant()}";
						string variantTitle = $"{title} (Suppressor)";
						context.Add( ResourceType.PrefabFile, $"{variant}/world",
							new WeaponPrefab( worldTemplate, variantTitle, heldModel, null, modelName, weapon.Id, suppressorComponent: suppressor ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view",
							new WeaponPrefab( authored + "_vm.prefab", variantTitle, heldModel, null, modelName, weapon.Id, suppressorComponent: suppressor ) );
						context.Add( ResourceType.PrefabFile, variant,
							new WeaponPrefab( template, variantTitle, model, $"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, suppressorComponent: suppressor ) );
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalBarrels: { } barrels } barrelDefinition )
				{
					foreach ( var barrel in barrels.DistinctBy( part => part.Id ) )
					{
						string variant = $"{path}/barrels/{barrel.Id.ToLowerInvariant()}";
						AddBarrelVariant( context, variant, $"{title} (Barrel)", -1 );
						if ( barrelDefinition.TintSpecs is { } barrelTints )
						{
							for ( int row = 1; row < Math.Min( barrelTints.Rows.Count, 32 ); row++ )
							{
								if ( barrelTints.Rows[row] is not null )
									AddBarrelVariant( context, $"{variant}/finishes/{row}", $"{title} (Barrel, Tint row {row})", row );
							}
						}

						void AddBarrelVariant( MountContext context, string variantPath, string variantTitle, int row )
						{
							context.Add( ResourceType.PrefabFile, $"{variantPath}/world",
								new WeaponPrefab( worldTemplate, variantTitle, heldModel, null, modelName, weapon.Id, paletteRow: row, barrelComponent: barrel ) );
							context.Add( ResourceType.PrefabFile, $"{variantPath}/view",
								new WeaponPrefab( authored + "_vm.prefab", variantTitle, heldModel, null, modelName, weapon.Id, paletteRow: row, barrelComponent: barrel ) );
							context.Add( ResourceType.PrefabFile, variantPath,
								new WeaponPrefab( template, variantTitle, model, $"mount://gtav/{variantPath}/world.prefab", modelName, weapon.Id, paletteRow: row, barrelComponent: barrel ) );
						}
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalLights: { } lights } )
				{
					foreach ( var light in lights.DistinctBy( part => part.Id ) )
					{
						string variant = $"{path}/lights/{light.Id.ToLowerInvariant()}";
						string lightTitle = $"{title} (Flashlight)";
						context.Add( ResourceType.PrefabFile, $"{variant}/world",
							new WeaponPrefab( worldTemplate, lightTitle, heldModel, null, modelName, weapon.Id, lightComponent: light ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view",
							new WeaponPrefab( authored + "_vm.prefab", lightTitle, heldModel, null, modelName, weapon.Id, lightComponent: light ) );
						context.Add( ResourceType.PrefabFile, variant,
							new WeaponPrefab( template, lightTitle, model, $"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, lightComponent: light ) );
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalRailCovers: { } covers } )
				{
					foreach ( var cover in covers.DistinctBy( part => part.Id ) )
					{
						string variant = $"{path}/rail-covers/{cover.Id.ToLowerInvariant()}";
						string coverTitle = $"{title} (Rail Cover)";
						context.Add( ResourceType.PrefabFile, $"{variant}/world",
							new WeaponPrefab( worldTemplate, coverTitle, heldModel, null, modelName, weapon.Id, railCoverComponent: cover ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view",
							new WeaponPrefab( authored + "_vm.prefab", coverTitle, heldModel, null, modelName, weapon.Id, railCoverComponent: cover ) );
						context.Add( ResourceType.PrefabFile, variant,
							new WeaponPrefab( template, coverTitle, model, $"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, railCoverComponent: cover ) );
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalOptics: { } optics } )
				{
					foreach ( var optic in optics.DistinctBy( part => part.Id ) )
					{
						string variant = $"{path}/optics/{optic.Id.ToLowerInvariant()}";
						string opticTitle = $"{title} (Optic)";
						context.Add( ResourceType.PrefabFile, $"{variant}/world",
							new WeaponPrefab( worldTemplate, opticTitle, heldModel, null, modelName, weapon.Id, opticComponent: optic ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view",
							new WeaponPrefab( authored + "_vm.prefab", opticTitle, heldModel, null, modelName, weapon.Id, opticComponent: optic ) );
						context.Add( ResourceType.PrefabFile, variant,
							new WeaponPrefab( template, opticTitle, model, $"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, opticComponent: optic ) );
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { OptionalGrips: { } grips } )
				{
					foreach ( var grip in grips.DistinctBy( part => part.Id ) )
					{
						string variant = $"{path}/grips/{grip.Id.ToLowerInvariant()}";
						string gripTitle = $"{title} (Foregrip)";
						context.Add( ResourceType.PrefabFile, $"{variant}/world",
							new WeaponPrefab( worldTemplate, gripTitle, heldModel, null, modelName, weapon.Id, gripComponent: grip ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view",
							new WeaponPrefab( authored + "_vm.prefab", gripTitle, heldModel, null, modelName, weapon.Id, gripComponent: grip ) );
						context.Add( ResourceType.PrefabFile, variant,
							new WeaponPrefab( template, gripTitle, model, $"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, gripComponent: grip ) );
					}
				}
				if ( mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, WeaponModelName( modelName ) ) is { FireType: "INSTANT_HIT" or "DELAYED_HIT", Magazines: { } magazines } definition )
				{
					foreach ( var option in definition.Attachments.Where( option => option.Bone == "WAPClip" && !option.IsDefault ).DistinctBy( option => option.Component ) )
					{
						if ( !magazines.TryGetValue( option.Component, out var magazine ) || !SupportsMagazine( mount, magazine ) )
							continue;
						string key = option.Component.ToLowerInvariant();
						string variant = $"{path}/magazines/{key}";
						string weaponAsset = $"models/{modelName}/weapon/{weapon.Id}/{key}";
						string heldAsset = $"mount://gtav/{weaponAsset}.vmdl";
						context.Add( ResourceType.Model, weaponAsset, new AssetLoader( asset.SourceEntry with { WeaponId = weapon.Id, MagazineComponent = option.Component } ) );
						context.Add( ResourceType.Model, $"weapon-hands/by-weapon/{weapon.Id}/{key}",
							new AssetLoader( new Entry( Kind.WeaponHands, 0, 0, modelName ) { WeaponId = weapon.Id, MagazineComponent = option.Component } ) { Flags = ResourceFlags.DeveloperOnly } );
						context.Add( ResourceType.PrefabFile, $"{variant}/world", new WeaponPrefab( worldTemplate, title, heldAsset, null, modelName, weapon.Id, option.Component ) );
						context.Add( ResourceType.PrefabFile, $"{variant}/view", new WeaponPrefab( authored + "_vm.prefab", title, heldAsset, null, modelName, weapon.Id, option.Component ) );
						context.Add( ResourceType.PrefabFile, variant, new WeaponPrefab( template, title, model,
							$"mount://gtav/{variant}/world.prefab", modelName, weapon.Id, option.Component ) );
					}
				}
				if ( source == "grenade" )
					context.Add( ResourceType.PrefabFile, $"{path}/thrown",
						new WeaponPrefab( "weapons/grenade/thrown_grenade.prefab", title, model, null, weaponId: weapon.Id ) );
				if ( weapon.Id == "molotov" )
					context.Add( ResourceType.PrefabFile, $"{path}/fire", new GroundHazardPrefab( true, 5f ) );
				if ( IsPourable( weapon.Id ) )
					context.Add( ResourceType.PrefabFile, $"{path}/spill", new LiquidSpillPrefab( weapon.Id ) );
				if ( weapon.Id == "fireextinguisher" )
					context.Add( ResourceType.PrefabFile, $"{path}/spray", new ExtinguisherSprayPrefab() );
				if ( weapon.Id is "smokegrenade" or "bzgas" )
					context.Add( ResourceType.PrefabFile, $"{path}/cloud", new GroundHazardPrefab( false, weapon.Id == "bzgas" ? 4f : 2f ) );
				if ( source == "rpg" )
				{
					string projectile = $"{weapon.Model}_rocket";
					context.Add( ResourceType.PrefabFile, $"{path}/projectile",
						new WeaponPrefab( "weapons/rpg/rpg_projectile.prefab", title, $"mount://gtav/models/{projectile}.vmdl", null, modelName, weapon.Id ) );
				}
				if ( UsesPrimaryLauncher( weapon.Id ) )
				{
					string projectile = weapon.Id switch
					{
						"snowlauncher" => "w_ex_snowball",
						"flaregun" => "w_am_flare",
						_ => "w_lr_40mm"
					};
					context.Add( ResourceType.PrefabFile, $"{path}/projectile",
						new WeaponPrefab( "weapons/mp5/mp5_projectile.prefab", title, $"mount://gtav/models/{projectile}.vmdl", null, modelName, weapon.Id ) );
				}
			}
			var loader = new WeaponPrefab( template, title, model, heldPath, weaponId: weapon.Id );
			loader.Tags.Add( $"title:{title}" );
			loader.Tags.Add( "weapon" );
			loader.Tags.Add( $"thumbnail-model:{thumbnail}" );
			context.Add( ResourceType.PrefabFile, path, loader );
		}
	}

	static bool SupportsMagazine( GtaMount mount, ManagedReader.WeaponDefinitions.Magazine magazine ) =>
		magazine is { Model: not null, Capacity: > 0 } &&
		(string.IsNullOrWhiteSpace( magazine.AmmoOverride ) ||
			magazine.TracerSpacing > 0 && magazine.TracerEffect == "bullet_tracer_gr_tintable" && mount.IsTracerAmmo( magazine.AmmoOverride ));

	static bool HasVerifiedPalette( string model ) => model is
		"w_ar_advancedrifle" or "w_ar_assaultrifle" or "w_ar_assaultrifle_smg" or "w_ar_assaultriflemk2" or
		"w_ar_bullpuprifle" or "w_ar_bullpuprifleh4" or "w_ar_bullpupriflemk2" or "w_ar_carbinerifle" or
		"w_ar_carbinerifle_reh" or "w_ar_carbineriflemk2" or "w_ar_heavyrifleh" or "w_ar_musket" or
		"w_ar_railgun" or "w_ar_railgun_xm3" or "w_ar_specialcarbine" or "w_ar_srifle" or
		"w_lr_grenadelauncher" or "w_lr_homing" or "w_lr_rpg" or "w_mg_combatmg" or
		"w_mg_combatmgmk2" or "w_mg_mg" or "w_mg_minigun" or "w_mg_sminigun" or
		"w_pi_appistol" or "w_pi_combatpistol" or "w_pi_flaregun" or "w_pi_heavypistol" or
		"w_pi_pistol" or "w_pi_pistol50" or "w_pi_pistol_xm3" or "w_pi_pistolmk2" or
		"w_pi_pistolsmg_m31" or "w_pi_raygun" or "w_pi_revolver" or "w_pi_sns_pistol" or
		"w_pi_sns_pistolmk2" or "w_pi_stungun" or "w_pi_vintage_pistol" or "w_sb_assaultsmg" or
		"w_sb_compactsmg" or "w_sb_gusenberg" or "w_sb_microsmg" or "w_sb_pdw" or
		"w_sb_smg" or "w_sb_smgmk2" or "w_sg_assaultshotgun" or "w_sg_bullpupshotgun" or
		"w_sg_doublebarrel" or "w_sg_heavyshotgun" or "w_sg_pumpshotgun" or "w_sg_pumpshotgunh4" or
		"w_sg_pumpshotgunmk2" or "w_sg_sawnoff" or "w_sl_battlerifle_m32" or "w_sr_heavysniper" or
		"w_sr_heavysnipermk2" or "w_sr_marksmanrifle" or "w_sr_precisionrifle_reh" or "w_sr_sniperrifle";

	static bool UsesPrimaryLauncher( string id ) => id is "grenadelauncher" or "grenadelauncher_smoke" or "compactlauncher" or "snowlauncher" or "flaregun" or "emplauncher";
	static bool IsPourable( string id ) => id is "petrolcan" or "hazardcan" or "fertilizercan";
	static bool IsCase( string id ) => id is "briefcase" or "briefcase_02" or "briefcase_03";
	static bool IsUtility( string id ) => id is "digiscanner" or "metaldetector" or "hackingdevice";

	static string FindStandardFirearmTemplate( GtaMount mount, Weapon weapon )
	{
		var definition = mount.FindWeaponDefinition( "WEAPON_" + weapon.Id, weapon.Model );
		if ( definition is not { FireType: "INSTANT_HIT" or "DELAYED_HIT", ClipSize: > 0 } value ) return null;
		return value.Group switch
		{
			"GROUP_PISTOL" => "usp",
			"GROUP_SMG" => "mp5",
			"GROUP_RIFLE" or "GROUP_MG" => "m4a1",
			"GROUP_SNIPER" => "sniper",
			_ => null
		};
	}

	protected override object Load()
	{
		if ( template is null ) return BuildWorldProp();
		if ( PrefabFile.Load( template )?.RootObject?.DeepClone() is not JsonObject root ) return null;
		if ( weaponId is "molotov" or "smokegrenade" or "bzgas" && template == "weapons/grenade/thrown_grenade.prefab" && root["Components"] is JsonArray thrownComponents )
		{
			string effect = weaponId == "molotov" ? "fire" : "cloud";
			thrownComponents.Add( new JsonObject
			{
				["__type"] = "TimedExplosive",
				["__guid"] = Guid.NewGuid(),
				["DetonateOnCollision"] = weaponId == "molotov",
				["CollisionOnly"] = weaponId == "molotov",
				["ImpactEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = $"mount://gtav/weapons/{weaponId}/{effect}.prefab" }
			} );
		}
		if ( weaponId is "stickybomb" or "proxmine" && template == "weapons/grenade/thrown_grenade.prefab" && root["Components"] is JsonArray chargeComponents )
			chargeComponents.Add( new JsonObject
			{
				["__type"] = "TimedExplosive",
				["__guid"] = Guid.NewGuid(),
				["RemoteDetonation"] = weaponId == "stickybomb",
				["ProximityRadius"] = weaponId == "proxmine" ? 100f : 0f
			} );
		if ( template.EndsWith( "_vm.prefab", System.StringComparison.Ordinal ) )
		{
			bool animated = Host.HasWeaponAnimationSet( modelName, weaponId );
			var magazine = animated ? FindMagazineModel() : null;
			SetViewPresentation( root, animated, magazine );
		}
		else
		{
			string magazine = null;
			bool animateWorldModel = template.EndsWith( "_wm.prefab", StringComparison.Ordinal ) && Host.HasWeaponAnimationSet( modelName, weaponId );
			if ( animateWorldModel && FindMagazineModel() is { } defaultMagazine &&
				Model.Load( model )?.Attachments.Get( weaponId == "musket" ? "Gun_Feed" : "WAPClip" ) is not null )
				magazine = $"mount://gtav/models/{defaultMagazine}.vmdl";
			SetPresentation( root, magazine, animateWorldModel );
		}
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "PreviewModel", model )
			.WithMetadata( "ThumbnailModel", model.Replace( "/models/", "/thumbnails/" ) );
		using ( builder.Scope() )
		{
			SceneUtility.MakeIdGuidsUnique( root );
			var obj = new GameObject();
			obj.Deserialize( root );
#if !GTAV_STOCK_ENGINE
			if ( obj.GetAllObjects( false ).FirstOrDefault( child => child.Name == "mounted_suppressor_muzzle" ) is { IsValid: true } muzzle )
				foreach ( var weaponModel in obj.GetComponentsInChildren<BaseWeaponModel>( true ) )
					weaponModel.MuzzleAttachmentOverride = muzzle;
#endif
			if ( (weaponId == "knuckle" || IsCase( weaponId ) || IsUtility( weaponId )) && heldPath is not null && Model.Load( model ) is { IsError: false } pickupModel )
			{
				obj.GetComponent<ModelCollider>()?.Destroy();
				var box = obj.AddComponent<BoxCollider>();
				box.Center = pickupModel.Bounds.Center;
				box.Scale = pickupModel.Bounds.Size;
				obj.GetOrAddComponent<Rigidbody>();
			}
			if ( template == "weapons/grenade/thrown_grenade.prefab" && (weaponId is "pipebomb" or "molotov" or "smokegrenade" or "bzgas" or "stickybomb" or "proxmine" || IsNonExplosiveThrow( weaponId )) )
			{
				var mesh = Model.Load( model );
				if ( mesh.IsValid() && !mesh.IsError )
				{
					obj.WorldScale = Vector3.One;
					obj.GetComponent<ModelCollider>()?.Destroy();
					if ( weaponId is "ball" or "snowball" )
					{
						var sphere = obj.AddComponent<SphereCollider>();
						sphere.Center = mesh.Bounds.Center;
						var size = mesh.Bounds.Size;
						sphere.Radius = MathF.Max( size.x, MathF.Max( size.y, size.z ) ) * 0.5f;
					}
					else
					{
						var box = obj.AddComponent<BoxCollider>();
						box.Center = mesh.Bounds.Center;
						box.Scale = mesh.Bounds.Size;
					}
					if ( weaponId == "flare" )
					{
						var light = obj.AddComponent<PointLight>();
						light.LightColor = new Color( 1f, 0.16f, 0.04f );
						light.Radius = 350f;
						var lifetime = obj.AddComponent<TemporaryEffect>();
						lifetime.DestroyAfterSeconds = 25f;
						lifetime.WaitForChildEffects = false;
					}
					if ( weaponId == "bird_crap" )
					{
						var lifetime = obj.AddComponent<TemporaryEffect>();
						lifetime.DestroyAfterSeconds = 15f;
						lifetime.WaitForChildEffects = false;
					}
				}
			}
		}
		return prefab = builder.Create();
	}

	PrefabFile BuildWorldProp()
	{
		var mesh = Model.Load( model );
		if ( !mesh.IsValid() || mesh.IsError ) return null;
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "PreviewModel", model )
			.WithMetadata( "ThumbnailModel", model.Replace( "/models/", "/thumbnails/" ) );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, title );
			root.AddComponent<ModelRenderer>().Model = mesh;
			var box = root.AddComponent<BoxCollider>();
			box.Center = mesh.Bounds.Center;
			box.Scale = mesh.Bounds.Size;
			root.AddComponent<Rigidbody>();
		}
		return prefab = builder.Create();
	}

	void ApplyReloadAudio( JsonObject component, bool includeWorld )
	{
		string sourceModel = WeaponModelName( modelName );
		var timeline = Host.ReadWeaponReloadAudio( sourceModel, weaponId, magazineComponent, firstPerson: true )
			.Concat( Host.ReadWeaponPumpAudio( sourceModel, weaponId, firstPerson: true ) );
		if ( !includeWorld ) timeline = timeline.Concat( Host.ReadWeaponDrawAudio( sourceModel, weaponId ) );
		if ( includeWorld )
			timeline = timeline.Concat( Host.ReadWeaponReloadAudio( sourceModel, weaponId, magazineComponent, firstPerson: false ) )
				.Concat( Host.ReadWeaponPumpAudio( sourceModel, weaponId, firstPerson: false ) );
		var cues = new JsonArray();
		foreach ( var cue in timeline )
			cues.Add( new JsonObject
			{
				["Sequence"] = cue.Sequence,
				["Phase"] = cue.Phase,
				["Path"] = WeaponAudioLoader.PathFor( cue.Layer )
			} );
		if ( cues.Count > 0 ) component["MountedReloadAudio"] = cues;
	}

	void SetViewPresentation( JsonObject obj, bool animated, string magazine )
	{
		if ( obj["Components"] is JsonArray viewSettings )
			foreach ( var component in viewSettings.OfType<JsonObject>() )
				if ( (string)component["__type"] == "ViewModel" )
				{
					component["MountedHandsModelPath"] = $"mount://gtav/weapon-hands/by-weapon/{weaponId}{(magazineComponent is null ? "" : "/" + magazineComponent.ToLowerInvariant())}.vmdl";
					component["DeploySound"] = null;
					if ( !Application.IsHeadless )
					{
						ApplyReloadAudio( component, includeWorld: false );
					}
					ApplyWeaponEffects( component, firstPerson: true );
				}

		string gripPoint = weaponId switch
		{
			"baseball_bat" => "0.027,0.01,0.165",
			"bottle" => "1.7205,0,0.135",
			"golfclub" => "0.029,0,-2.14",
			_ => null
		};
		if ( gripPoint is not null && obj["Components"] is JsonArray gripComponents )
			foreach ( var component in gripComponents.OfType<JsonObject>() )
				if ( (string)component["__type"] == "ViewModel" )
					component["MountedMeleeGripPoint"] = gripPoint;

		if ( weaponId == "knuckle" && obj["Components"] is JsonArray fistsComponents )
			foreach ( var component in fistsComponents.OfType<JsonObject>() )
				if ( (string)component["__type"] == "ViewModel" )
					component["RightHandModel"] = model;

		if ( magazine is not null && obj["Components"] is JsonArray viewComponents )
			foreach ( var component in viewComponents.OfType<JsonObject>() )
				if ( (string)component["__type"] == "ViewModel" )
				{
					component["MountedMagazine"] = $"mount://gtav/models/{magazine}.vmdl";
					if ( weaponId == "musket" ) component["MountedMagazineAttachment"] = "Gun_Feed";
					else ApplyMagazineVisibility( component, includeWorld: false );
				}

		if ( obj["Name"]?.GetValue<string>() == "weapon_root" && obj["Components"] is JsonArray boneComponents )
		{
			var renderer = new JsonObject
			{
				["__type"] = animated ? "Sandbox.SkinnedModelRenderer" : "Sandbox.ModelRenderer",
				["__guid"] = System.Guid.NewGuid(),
				["Model"] = model,
				["RenderOptions"] = new JsonObject { ["GameLayer"] = false, ["OverlayLayer"] = true }
			};
			if ( animated ) renderer["UseAnimGraph"] = false;
			if ( template == "weapons/crowbar/crowbar_vm.prefab" && WeaponModelName( modelName ).StartsWith( "w_me_", StringComparison.Ordinal ) )
			{
				if ( obj["Children"] is not JsonArray visuals )
					obj["Children"] = visuals = new JsonArray();
				var mountedMelee = new JsonObject
				{
					["__guid"] = Guid.NewGuid(),
					["Name"] = "mounted_melee",
					["Enabled"] = true,
					["Components"] = new JsonArray( renderer )
				};
				AddDefaultMountedComponents( mountedMelee, firstPerson: true );
				visuals.Add( mountedMelee );
			}
			else
			{
				boneComponents.Add( renderer );
				AddMountedPalette( boneComponents );
				AddDefaultMountedComponents( obj, firstPerson: true );
			}
		}
		if ( string.Equals( (string)obj["Name"], "Viewmodel", System.StringComparison.OrdinalIgnoreCase ) && obj["Components"] is JsonArray components )
			foreach ( var component in components )
				if ( (string)component["__type"] == "Sandbox.SkinnedModelRenderer" && component["RenderOptions"] is JsonObject options )
				{
					options["GameLayer"] = false;
					options["OverlayLayer"] = false;
				}
		if ( obj["Children"] is JsonArray children )
			foreach ( var child in children.OfType<JsonObject>() ) SetViewPresentation( child, animated, magazine );
	}

	string FindMagazineModel()
	{
		var definition = Host.FindWeaponDefinition( "WEAPON_" + weaponId, WeaponModelName( modelName ) );
		string component = FindMagazineComponent( definition );
		if ( component is not null && bodyVariant?.ComponentModels.TryGetValue( component, out var replacement ) == true )
			return replacement;
		if ( magazineComponent is null ) return definition?.MagazineModel;
		return definition?.Magazines?.TryGetValue( magazineComponent, out var magazine ) == true ? magazine.Model : null;
	}

	string FindMagazineComponent( ManagedReader.WeaponDefinitions.Definition? definition ) =>
		magazineComponent ?? definition?.Attachments?.FirstOrDefault( option => option.Bone == "WAPClip" && option.IsDefault ).Component;

	void ApplyWeaponEffects( JsonObject component, bool firstPerson )
	{
		if ( weaponId is null || modelName is null ||
			Host.FindWeaponDefinition( "WEAPON_" + weaponId, WeaponModelName( modelName ) ) is not { } definition )
			return;

		var effects = definition.Effects;
		string flash = suppressorComponent?.MuzzleEffect ?? (firstPerson ? effects.FirstPersonFlash ?? effects.Flash : effects.Flash);
		string shell = firstPerson ? effects.FirstPersonShell ?? effects.Shell : effects.Shell;
		if ( flash == "" ) component["MuzzleEffect"] = null;
		else if ( flash is not null )
		{
			if ( WeaponMuzzlePrefab.PathFor( flash ) is { } muzzle )
				component["MuzzleEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = muzzle };
			if ( effects.FlashScale is > 0f and { } scale ) component["MuzzleEffectScale"] = scale;
		}
		if ( shell == "" ) component["EjectBrass"] = null;
		else
		{
			if ( WeaponMuzzlePrefab.PathFor( shell ) is { } smoke )
				component["ShellEjectEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = smoke };
			if ( WeaponCasingPrefab.PathFor( shell ) is { } casing )
				component["EjectBrass"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = casing };
		}
		string tracer = magazineComponent is not null && definition.Magazines?.TryGetValue( magazineComponent, out var magazine ) == true &&
			!string.IsNullOrWhiteSpace( magazine.TracerEffect ) ? magazine.TracerEffect : effects.Tracer;
		if ( tracer == "" ) component["TracerEffect"] = null;
		else if ( tracer == "bullet_tracer" )
			component["TracerEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = $"mount://gtav/{WeaponTracerPrefab.PathName}.prefab" };
		else if ( tracer == "bullet_tracer_gr_tintable" )
			component["TracerEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = $"mount://gtav/{WeaponTracerPrefab.TintablePathName}.prefab" };
	}

	void AddDefaultMountedComponents( JsonObject root, bool firstPerson )
	{
		if ( weaponId is null ) return;
		string sourceModel = modelName is null ? System.IO.Path.GetFileNameWithoutExtension( model ) : WeaponModelName( modelName );
		if ( Host.FindWeaponDefinition( "WEAPON_" + weaponId, sourceModel ) is not { } definition )
			return;

		foreach ( var part in definition.DefaultMountedComponents ?? [] )
		{
			if ( part.WeaponBone == gripComponent?.WeaponBone || part.WeaponBone == lightComponent?.WeaponBone ||
				part.WeaponBone == suppressorComponent?.WeaponBone || part.WeaponBone == barrelComponent?.WeaponBone ||
				part.WeaponBone == railCoverComponent?.WeaponBone ||
				(opticComponent.HasValue && (part.Id == definition.DefaultOptic?.Id || part.WeaponBone == opticComponent.Value.WeaponBone)) )
				continue;
			string name = part.Id == definition.DefaultOptic?.Id ? "mounted_optic" : part.Id.ToLowerInvariant();
			AddMountedComponent( root, part, name, firstPerson );
		}
		if ( gripComponent is { } grip )
			AddMountedComponent( root, grip, "mounted_foregrip", firstPerson );
		if ( opticComponent is { } optic )
			AddMountedComponent( root, new( optic.Id, optic.Model, optic.WeaponBone, optic.ComponentBone ), "mounted_optic", firstPerson );
		if ( lightComponent is { } light )
			AddMountedComponent( root, light, "mounted_flashlight", firstPerson );
		if ( suppressorComponent is { } suppressor )
			AddMountedComponent( root, suppressor, "mounted_suppressor", firstPerson );
		if ( barrelComponent is { } barrel )
			AddMountedComponent( root, barrel, "mounted_barrel", firstPerson );
		if ( railCoverComponent is { } cover )
			AddMountedComponent( root, cover, "mounted_rail_cover", firstPerson );
		if ( firstPerson && definition.Optics.ScopeFov > 0f &&
			Host.ReadFrontSight( model, separateSight: false ) is { } frontSight )
			AddAimPoint( root, "mounted_front_sight", frontSight );
	}

	static void AddAimPoint( JsonObject root, string name, Vector3 point )
	{
		if ( root["Children"] is not JsonArray children ) root["Children"] = children = new JsonArray();
		children.Add( new JsonObject
		{
			["__guid"] = Guid.NewGuid(),
			["Name"] = name,
			["Enabled"] = true,
			["Position"] = FormattableString.Invariant( $"{point.x},{point.y},{point.z}" )
		} );
	}

	void AddMountedComponent( JsonObject root, GtaV.ManagedReader.WeaponDefinitions.MountedComponent part, string name, bool firstPerson )
	{
		string componentModel = bodyVariant?.ComponentModels.TryGetValue( part.Id, out var replacement ) == true ? replacement : part.Model;
		string componentPath = $"mount://gtav/models/{componentModel}.vmdl";
		if ( Host.ReadWeaponAttachmentFrame( model, part.WeaponBone ) is not { } mountFrame ||
			Host.ReadWeaponAttachmentFrame( componentPath, part.ComponentBone ) is not { } componentFrame )
			return;

		var rotation = mountFrame.Rotation * componentFrame.Rotation.Inverse;
		var position = mountFrame.Position - rotation * componentFrame.Position;
		if ( root["Children"] is not JsonArray children ) root["Children"] = children = new JsonArray();
		if ( children.OfType<JsonObject>().Any( child => (string)child["Name"] == name ) ) return;
		var attached = new JsonObject
		{
			["__guid"] = Guid.NewGuid(),
			["Name"] = name,
			["Enabled"] = true,
			["Position"] = FormattableString.Invariant( $"{position.x},{position.y},{position.z}" ),
			["Rotation"] = FormattableString.Invariant( $"{rotation.x},{rotation.y},{rotation.z},{rotation.w}" ),
			["Components"] = new JsonArray( new JsonObject
			{
				["__type"] = "Sandbox.ModelRenderer",
				["__guid"] = Guid.NewGuid(),
				["Model"] = componentPath,
				["RenderOptions"] = new JsonObject { ["GameLayer"] = !firstPerson, ["OverlayLayer"] = firstPerson }
			} )
		};
		if ( part.ApplyWeaponTint ) AddMountedPalette( (JsonArray)attached["Components"] );
		children.Add( attached );
		if ( firstPerson && name == "mounted_optic" )
		{
			if ( Host.ReadScopeLensCenter( componentPath ) is { } lens )
				AddAimPoint( attached, "mounted_optic_lens", lens );
			else if ( part.ComponentBone == "AAPSight" && Host.ReadFrontSight( componentPath, separateSight: true ) is { } post )
				AddAimPoint( attached, "mounted_front_sight", post );
		}
		if ( heldPath is null && part.MuzzleBone is { Length: > 0 } muzzleBone &&
			(Host.ReadWeaponAttachmentFrame( componentPath, muzzleBone ) ?? ReadSuppressorTip()) is { } muzzle )
		{
			attached["Children"] = new JsonArray( new JsonObject
			{
				["__guid"] = Guid.NewGuid(),
				["Name"] = "mounted_suppressor_muzzle",
				["Enabled"] = true,
				["Position"] = FormattableString.Invariant( $"{muzzle.Position.x},{muzzle.Position.y},{muzzle.Position.z}" ),
				["Rotation"] = FormattableString.Invariant( $"{muzzle.Rotation.x},{muzzle.Rotation.y},{muzzle.Rotation.z},{muzzle.Rotation.w}" )
			} );
		}
		if ( heldPath is not null || part.Light is not { } light ||
			Host.ReadWeaponAttachmentFrame( componentPath, light.EmitterBone ) is not { } emitter ) return;
		var beams = new JsonArray( SerializeBeam( light.Main ), SerializeBeam( light.Secondary ) );
		if ( light.CoronaIntensity is > 0f and { } intensity && light.CoronaSize is > 0f and { } metres )
		{
			float size = metres * PacketReader.UnitsPerMetre;
			beams.Add( new JsonObject
			{
				["__type"] = "Sandbox.SpriteRenderer",
				["__guid"] = Guid.NewGuid(),
				["__enabled"] = false,
				["Sprite"] = $"mount://gtav/{CoronaLoader.PathName}",
				["Size"] = FormattableString.Invariant( $"{size},{size}" ),
				["Color"] = BeamColor( light.Main.Color, intensity ),
				["Additive"] = true,
				["RenderOptions"] = new JsonObject { ["GameLayer"] = !firstPerson, ["OverlayLayer"] = firstPerson }
			} );
		}
		if ( light.AimDistance is > 0f and { } distance )
		{
			beams.Add( new JsonObject
			{
				["__type"] = "MountedFlashlightAim",
				["__guid"] = Guid.NewGuid(),
				["__enabled"] = true,
				["AimDistance"] = distance * PacketReader.UnitsPerMetre
			} );
		}
		attached["Children"] = new JsonArray( new JsonObject
		{
			["__guid"] = Guid.NewGuid(),
			["Name"] = "mounted_flashlight_origin",
			["Enabled"] = true,
			["Position"] = FormattableString.Invariant( $"{emitter.Position.x},{emitter.Position.y},{emitter.Position.z}" ),
			["Rotation"] = FormattableString.Invariant( $"{emitter.Rotation.x},{emitter.Rotation.y},{emitter.Rotation.z},{emitter.Rotation.w}" ),
			["Components"] = beams
		} );

		static JsonObject SerializeBeam( ManagedReader.WeaponDefinitions.LightBeam beam ) => new()
		{
			["__type"] = "Sandbox.SpotLight",
			["__guid"] = Guid.NewGuid(),
			["__enabled"] = false,
			["Radius"] = beam.Range * PacketReader.UnitsPerMetre,
			["Intensity"] = beam.Intensity,
			["ConeInner"] = beam.InnerAngle,
			["ConeOuter"] = beam.OuterAngle,
			["LightColor"] = BeamColor( beam.Color )
		};

		static string BeamColor( uint rgb, float intensity = 1f ) => FormattableString.Invariant(
			$"{((rgb >> 16) & 255) / 255f * intensity},{((rgb >> 8) & 255) / 255f * intensity},{(rgb & 255) / 255f * intensity},1" );

		Transform? ReadSuppressorTip()
		{
			var suppressor = Model.Load( componentPath );
			if ( !suppressor.IsValid() || suppressor.IsError || suppressor.Bounds.Size.x <= 0f ) return null;
			var position = componentFrame.Position.WithX( suppressor.Bounds.Maxs.x );
			return componentFrame.WithPosition( position );
		}
	}

	sealed class GroundHazardPrefab( bool fire, float damagePerTick ) : ResourceLoader<GtaMount>
	{
		protected override object Load()
		{
			var builder = new PrefabBuilder().WithName( Path );
			using ( builder.Scope() )
			{
				var root = new GameObject( true, fire ? "Ground Fire" : "Gas Cloud" );
				if ( fire ) root.Tags.Add( "gtav_ground_fire" );
				var trigger = root.AddComponent<SphereCollider>();
				trigger.IsTrigger = true;
				trigger.Radius = fire ? 70f : 100f;
				var damage = root.AddComponent<TriggerHurt>();
				damage.DamageTags.Add( fire ? "fire" : "gas" );
				if ( fire ) damage.DamageTags.Add( "burn" );
				damage.Damage = damagePerTick;
				damage.Rate = 0.25f;
				var expiry = root.AddComponent<TemporaryEffect>();
				expiry.DestroyAfterSeconds = 12f;
				expiry.WaitForChildEffects = false;
				var effect = ResourceLibrary.Get<PrefabFile>( fire ? "/prefabs/engine/ignite.prefab" : "weapons/mp5/grenade_smoke.prefab" );
				if ( effect.IsValid() )
				{
					var visual = GameObject.Clone( effect, new CloneConfig { Parent = root, Transform = Transform.Zero, StartEnabled = true } );
					if ( fire ) visual.GetComponent<FireDamage>()?.Destroy();
					else foreach ( var emitter in visual.GetComponentsInChildren<ParticleBoxEmitter>( true ) )
						emitter.Size = new Vector3( 140f, 140f, 60f );
				}
			}
			return builder.Create();
		}
	}

	sealed class LiquidSpillPrefab( string id ) : ResourceLoader<GtaMount>
	{
		protected override object Load()
		{
			var builder = new PrefabBuilder().WithName( Path );
			using ( builder.Scope() )
			{
				bool fuel = id == "petrolcan";
				var root = new GameObject( true, fuel ? "Spilled Fuel" : "Spilled Liquid" );
				if ( fuel )
				{
					root.Deserialize( new JsonObject
					{
						["Components"] = new JsonArray( new JsonObject
						{
							["__type"] = "TimedExplosive",
							["__guid"] = Guid.NewGuid(),
							["IgniteOnDamageOnly"] = true,
							["ImpactEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = "mount://gtav/weapons/molotov/fire.prefab" }
						} )
					} );
					var hitbox = root.AddComponent<ManualHitbox>();
					hitbox.Shape = ManualHitbox.HitboxShape.Box;
					hitbox.CenterB = new Vector3( 36f, 36f, 2f );
				}
				var expiry = root.AddComponent<TemporaryEffect>();
				expiry.DestroyAfterSeconds = 30f;
				expiry.WaitForChildEffects = false;
				var mark = ResourceLibrary.Get<DecalDefinition>( "decals/scorchmarks/decal_scorchmark_01.decal" );
				if ( mark.IsValid() )
				{
					var visual = new GameObject( root, true, "Fuel Mark" ) { LocalRotation = Rotation.LookAt( Vector3.Down, Vector3.Forward ) };
					var decal = visual.AddComponent<Decal>();
					decal.Decals.Add( mark );
					decal.Size = new Vector2( 36f, 36f );
					decal.Depth = 8f;
					if ( !fuel ) decal.ColorTint = id == "hazardcan" ? new Color( 0.45f, 0.68f, 0.24f ) : new Color( 0.72f, 0.52f, 0.25f );
				}
			}
			return builder.Create();
		}
	}

	sealed class ExtinguisherSprayPrefab : ResourceLoader<GtaMount>
	{
		protected override object Load()
		{
			var donor = PrefabFile.Load( "entities/thruster/fireextinguisher.prefab" );
			if ( donor?.RootObject?["Children"] is not JsonArray children ||
				children.OfType<JsonObject>().FirstOrDefault( child => (string)child["Name"] == "effect" )?.DeepClone() is not JsonObject spray ) return null;
			spray.Remove( "Children" );
			spray["Name"] = "Extinguisher Spray";
			spray["Position"] = "0,0,0";
			spray["Rotation"] = "0,0,0,1";
			spray["Enabled"] = true;
			if ( spray["Components"] is JsonArray components )
				foreach ( var emitter in components.OfType<JsonObject>().Where( component => (string)component["__type"] == "Sandbox.ParticleConeEmitter" ) )
				{
					emitter["Loop"] = false;
					emitter["Duration"] = 0.2f;
				}
			var builder = new PrefabBuilder().WithName( Path );
			using ( builder.Scope() )
			{
				SceneUtility.MakeIdGuidsUnique( spray );
				var obj = new GameObject();
				obj.Deserialize( spray );
				var expiry = obj.AddComponent<TemporaryEffect>();
				expiry.DestroyAfterSeconds = 0.2f;
			}
			return builder.Create();
		}
	}

	void SetPresentation( JsonObject obj, string magazine, bool animateWorldModel )
	{
		var donorChildren = (obj["Children"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
		if ( (weaponId == "knuckle" || IsCase( weaponId ) || IsUtility( weaponId )) && template.EndsWith( "_wm.prefab", StringComparison.Ordinal ) && (string)obj["Name"] == "Object" )
		{
			obj["Position"] = "0,0,0";
			obj["Rotation"] = "0,0,0,1";
		}
		if ( obj["Components"] is JsonArray components )
		{
			bool hasWeaponRenderer = false;
			foreach ( var component in components )
			{
				if ( weaponId == "knuckle" && heldPath is not null && (string)component?["__type"] == "FistsWeapon" )
				{
					component["CanDrop"] = true;
					component["HoldBone"] = "hand_R";
					component["WorldModelPrefab"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = heldPath };
				}
				if ( weaponId is "snowlauncher" or "flaregun" or "grenadelauncher_smoke" or "emplauncher" && (string)component?["__type"] == "ImpactGrenade" )
				{
					component["Explodes"] = false;
					component["SmokePrefab"] = null;
					if ( weaponId == "emplauncher" ) component["EngineShutdownDuration"] = 5f;
					if ( weaponId == "flaregun" )
						component["ImpactPrefab"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = "mount://gtav/weapons/flare/thrown.prefab" };
					if ( weaponId == "grenadelauncher_smoke" )
						component["ImpactPrefab"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = "mount://gtav/weapons/smokegrenade/cloud.prefab" };
				}
				if ( (string)component?["__type"] == "Sandbox.BaseWeaponModel" )
				{
					ApplyWeaponEffects( component.AsObject(), firstPerson: false );
					if ( animateWorldModel )
					{
						component["__type"] = "MountedWeaponWorldModel";
						if ( !Application.IsHeadless ) ApplyReloadAudio( component.AsObject(), includeWorld: true );
						if ( magazine is not null && weaponId != "musket" ) ApplyMagazineVisibility( component.AsObject(), includeWorld: true );
					}
					if ( weaponId == "musket" ) component["ReloadCharge"] = magazine;
				}
				if ( UsesPrimaryLauncher( weaponId ) && (string)component?["__type"] == "ImpactGrenade" )
				{
					var flight = Host.ReadWeaponProjectile( weaponId, WeaponModelName( modelName ) );
					if ( flight.LifeTime is > 0f and { } lifeTime ) component["FlightLifetime"] = lifeTime;
					if ( flight.GravityFactor is { } gravity ) component["FlightGravityScale"] = gravity;
					if ( flight.LaunchSpeed is > 0f ) component["UseMountedFlightSpeed"] = true;
					if ( flight.ImpactDamage is > 0f and { } impactDamage ) component["DirectImpactDamage"] = impactDamage;
					if ( flight.AlignWithTrajectory is { } align ) component["AlignWithTrajectory"] = align;
					ApplyExplosionTuning( component, flight.Blast, "ExplosionRadius", "ExplosionDamage", "ExplosionEdgeDamage" );
				}
				if ( template == "weapons/rpg/rpg_projectile.prefab" && modelName is not null )
				{
					var flight = Host.ReadWeaponProjectile( weaponId, WeaponModelName( modelName ) );
					if ( (string)component?["__type"] == "RpgProjectile" )
					{
						if ( flight.LifeTime is > 0f and { } lifeTime ) component["FlightLifetime"] = lifeTime;
						if ( flight.SeparationTime is { } delay ) component["MotorIgnitionDelay"] = delay;
						if ( flight.HomingDelay is { } homingDelay ) component["HomingDelay"] = homingDelay;
						if ( flight.PitchChangeRate is { } pitch ) component["GuidancePitchResponse"] = pitch;
						if ( flight.YawChangeRate is { } yaw ) component["GuidanceYawResponse"] = yaw;
						ApplyExplosionTuning( component, flight.Blast, "ExplosionRadius", "ExplosionDamage", "ExplosionEdgeDamage" );
						if ( flight.VehicleBlasts is { Count: > 0 } profiles )
						{
							var overrides = new JsonObject();
							foreach ( var (tag, blast) in profiles )
								overrides[tag] = FormattableString.Invariant( $"{blast.Radius * PacketReader.UnitsPerMetre},{blast.CentreDamage},{blast.EdgeDamage}" );
							component["TargetExplosionProfiles"] = overrides;
						}
					}
					if ( (string)component?["__type"] == "Sandbox.Rigidbody" && flight.GravityFactor is { } gravity )
					{
						component["Gravity"] = gravity > 0f;
						component["GravityScale"] = gravity;
					}
				}
				if ( component?["WorldModelPrefab"] is JsonObject reference && heldPath is not null )
				{
					reference["prefab"] = heldPath;
					if ( component["ViewModelPrefab"] is JsonObject view ) view["prefab"] = heldPath[..^"world.prefab".Length] + "view.prefab";
					component["DisplayName"] = title;
					if ( gripComponent is { } foregrip ) component["MountedSupportGripSocket"] = foregrip.WeaponBone;
					if ( template == "weapons/rpg/rpg.prefab" && component["ProjectilePrefab"] is JsonObject rocket )
					{
						rocket["prefab"] = heldPath[..^"world.prefab".Length] + "projectile.prefab";
						var flight = Host.ReadWeaponProjectile( weaponId, System.IO.Path.GetFileNameWithoutExtension( model ) );
						if ( flight.LaunchSpeed is > 0f and { } speed ) component["ProjectileSpeed"] = speed * PacketReader.UnitsPerMetre;
						if ( weaponId == "firework" || flight is { PitchChangeRate: 0f, YawChangeRate: 0f } )
						{
							component["IsTrackedAim"] = false;
							component["SupportsGuidance"] = false;
						}
					}
					if ( weaponId == "flaregun" )
					{
						component["__type"] = "Mp5Weapon";
						component["GrenadePrefab"] = new JsonObject { ["_type"] = "gameobject" };
						component["StartingGrenades"] = 0;
					}
					if ( UsesPrimaryLauncher( weaponId ) && component["GrenadePrefab"] is JsonObject grenade )
					{
						grenade["prefab"] = heldPath[..^"world.prefab".Length] + "projectile.prefab";
						component["GrenadePrimary"] = true;
						component["PrimaryAutomatic"] = false;
						if ( Host.ReadWeaponProjectile( weaponId, System.IO.Path.GetFileNameWithoutExtension( model ) ).LaunchSpeed is > 0f and { } launchSpeed )
							component["GrenadeSpeed"] = launchSpeed * PacketReader.UnitsPerMetre;
						if ( weaponId != "flaregun" ) component["PrimaryAmmoType"] = component["SecondaryAmmoType"]?.DeepClone();
						component["SecondaryAmmoType"] = null;
						component["SecondaryClipSize"] = -1;
					}
					if ( template == "weapons/grenade/grenade.prefab" && component["Prefab"] is JsonObject projectile )
					{
						projectile["prefab"] = heldPath[..^"world.prefab".Length] + "thrown.prefab";
						var flight = Host.ReadWeaponProjectile( weaponId, System.IO.Path.GetFileNameWithoutExtension( model ) );
						if ( flight.LaunchSpeed is > 0f and { } speed )
							component["ThrowPower"] = speed * PacketReader.UnitsPerMetre;
						if ( flight is { HasFuse: true, LifeTime: > 0f and { } fuse } )
							component["Lifetime"] = fuse;
						ApplyExplosionTuning( component, flight.Blast, "Radius", "MaxDamage", "EdgeDamage" );
						if ( weaponId is "molotov" or "stickybomb" or "proxmine" )
						{
							component["CookFuse"] = false;
							component["PinPullSound"] = null;
							if ( weaponId == "stickybomb" ) component["RemoteDetonation"] = true;
						}
						if ( IsNonExplosiveThrow( weaponId ) )
						{
							component["Explodes"] = false;
							component["PinPullSound"] = null;
							component["PrimaryAmmoType"] = null;
							component["UsesClips"] = true;
							component["ClipMaxSize"] = 1;
							component["StartingAmmo"] = 0;
						}
					}
					if ( weaponId == "musket" ) component["IncrementalReloading"] = false;
					string sourceModel = modelName is null ? System.IO.Path.GetFileNameWithoutExtension( model ) : WeaponModelName( modelName );
					var retailDefinition = Host.FindWeaponDefinition( "WEAPON_" + weaponId, sourceModel );
					if ( retailDefinition is { } definition )
					{
						if ( definition.FireType is "INSTANT_HIT" or "DELAYED_HIT" or "PROJECTILE" && !Application.IsHeadless )
						{
							AddFiringSoundPaths( component, "MountedLocalFireSounds", definition.AudioId, player: true, automatic: definition.Combat.Automatic == true );
							AddFiringSoundPaths( component, "MountedNpcFireSounds", definition.AudioId, player: false, automatic: false );
						}
						if ( definition.Combat.SuppressDryFireAnimation )
							component["SuppressMountedDryFireAnimation"] = true;
						if ( !string.IsNullOrWhiteSpace( definition.Effects.Tracer ) )
						{
							if ( definition.Effects.TracerChanceSp is >= 0f and <= 1f and { } singlePlayer )
								component["TracerChanceSinglePlayer"] = singlePlayer;
							if ( definition.Effects.TracerChanceMp is >= 0f and <= 1f and { } multiplayer )
								component["TracerChanceMultiplayer"] = multiplayer;
						}
						if ( !string.IsNullOrWhiteSpace( definition.Effects.Flash ) || !string.IsNullOrWhiteSpace( definition.Effects.FirstPersonFlash ) )
						{
							if ( definition.Effects.FlashChanceSp is >= 0f and <= 1f and { } singlePlayer )
								component["MuzzleFlashChanceSinglePlayer"] = singlePlayer;
							if ( definition.Effects.FlashChanceMp is >= 0f and <= 1f and { } multiplayer )
								component["MuzzleFlashChanceMultiplayer"] = multiplayer;
						}
						if ( definition.MeleeTypes is { Count: > 0 } )
						{
							var heightRanges = new JsonObject();
							var npcSelections = new JsonObject();
							var targetConditions = new JsonObject();
							AddEntry( "ACT_forward_short_armed", "melee_swing_targeted", "MountedShortTargetRange", "MountedShortSelection" );
							AddEntry( "ACT_forward_close_mid", "melee_swing_close", "MountedCloseTargetRange", "MountedCloseSelection" );
							AddEntry( "ACT_forward_medium_armed", "melee_swing_medium", "MountedMediumTargetRange", "MountedMediumSelection" );
							AddEntry( "ACT_forward_long_mid_running", "melee_swing_running", "MountedRunningTargetRange", null );
							if ( heightRanges.Count > 0 ) component["MountedTargetHeightRanges"] = heightRanges;
							if ( npcSelections.Count > 0 ) component["MountedNpcActionSelections"] = npcSelections;
							if ( targetConditions.Count > 0 ) component["MountedEntryTargetConditions"] = targetConditions;

							void AddEntry( string action, string sequence, string rangeProperty, string selectionProperty )
							{
								if ( Host.FindMeleeTargetRange( action ) is not { } range ) return;
								var target = Host.FindMeleeEntryTargetConditions( action );
								if ( target != default )
									targetConditions[sequence] = new JsonObject
									{
										["Living"] = target.Living,
										["OnFoot"] = target.OnFoot,
										["BlocksRunning"] = target.BlocksRunning,
										["BlocksFriendly"] = target.BlocksFriendly,
										["BlocksRagdoll"] = target.BlocksRagdoll
									};
								component[rangeProperty] = SerializeTargetRange( range );
								if ( range is { MinGroundHeight: { } minimum, MaxGroundHeight: { } maximum } )
									heightRanges[sequence] = FormattableString.Invariant( $"{minimum * PacketReader.UnitsPerMetre},{maximum * PacketReader.UnitsPerMetre}" );
								if ( selectionProperty is not null && Host.FindMeleeEntrySelection( action ) is { } player )
									component[selectionProperty] = FormattableString.Invariant( $"{player.Priority},{player.Weight}" );
								if ( Host.FindMeleeEntrySelection( action, npc: true ) is { } npc )
									npcSelections[sequence] = FormattableString.Invariant( $"{npc.Priority},{npc.Weight}" );
							}
						}
						bool usesFixedScope = (string)component["__type"] == "SniperWeapon";
						var activeOptic = opticComponent ?? definition.DefaultOptic;
						float? attachmentFov = definition.Optics.AttachmentFov is > 0f ? definition.Optics.AttachmentFov : null;
						float? selectedFov = activeOptic is { } optic
							? usesFixedScope ? optic.MinimumFov ?? attachmentFov : attachmentFov ?? optic.MinimumFov
							: null;
						if ( (selectedFov ?? definition.Optics.ScopeFov) is > 0f and < 179f and { } scopeFov )
							component[usesFixedScope ? "ScopedFov" : "MountedAimFov"] = scopeFov;
						else if ( usesFixedScope && definition.DefaultOptic?.MinimumFov is { } minimumFov )
							component["ScopedFov"] = minimumFov;
						if ( usesFixedScope && (opticComponent ?? definition.DefaultOptic)?.MaximumFov is { } maximumFov )
							component["ScopedWideFov"] = maximumFov;
						if ( usesFixedScope && (opticComponent ?? definition.DefaultOptic) is { Reticle: > 0 } selectedOptic )
							component["MountedReticleId"] = selectedOptic.Reticle;
						if ( weaponId == "knuckle" && float.IsFinite( definition.Damage ) && definition.Damage > 0 )
							component["Damage"] = definition.Damage;
						if ( definition.FireType == "MELEE" && (string)component["__type"] is "CrowbarWeapon" or "FistsWeapon" )
						{
							var damageBySequence = new JsonObject();
							AddDamage( "melee_swing_targeted", "ACT_forward_short_armed" );
							AddDamage( "melee_swing_close", "ACT_forward_close_mid" );
							AddDamage( "melee_swing_medium", "ACT_forward_medium_armed" );
							AddDamage( "melee_swing_running", "ACT_forward_long_mid_running" );
							foreach ( var step in Host.ReadWeaponMeleeCombo( sourceModel, weaponId ) )
								AddDamage( step.Sequence, step.Action );
							if ( damageBySequence.Count > 0 ) component["MountedActionDamage"] = damageBySequence;

							void AddDamage( string sequence, string action )
							{
								if ( Host.FindWeaponMeleeDamage( sourceModel, weaponId, action ) is { } damage && damage.Minimum == damage.Maximum )
									damageBySequence[sequence] = damage.Minimum;
							}
						}
						if ( weaponId == "knuckle" )
						{
							var steps = new JsonArray();
							foreach ( var step in Host.ReadWeaponMeleeCombo( sourceModel, weaponId ) )
							{
								var next = new JsonArray();
								foreach ( string action in step.Next ) next.Add( action );
								steps.Add( new JsonObject
								{
									["Action"] = step.Action,
									["Sequence"] = step.Sequence,
									["Stage"] = step.Stage,
									["Window"] = step.Window,
									["Range"] = SerializeTargetRange( step.Range ),
									["GroundMin"] = step.Range.MinGroundHeight * PacketReader.UnitsPerMetre,
									["GroundMax"] = step.Range.MaxGroundHeight * PacketReader.UnitsPerMetre,
									["Priority"] = step.Selection.Priority,
									["Weight"] = step.Selection.Weight,
									["StationaryOrStrafing"] = step.Conditions.StationaryOrStrafing,
									["TargetOnFoot"] = step.Conditions.TargetOnFoot,
									["RequiresKnockout"] = step.Conditions.RequiresKnockout,
									["BlocksFriendly"] = step.Conditions.BlocksFriendly,
									["Next"] = next
								} );
							}
							if ( steps.Count > 0 ) component["MountedCombo"] = steps;
						}
						int capacity = magazineComponent is not null && definition.Magazines?.TryGetValue( magazineComponent, out var selectedMagazine ) == true
							? selectedMagazine.Capacity : definition.ClipSize;
						if ( capacity > 0 ) component["ClipMaxSize"] = capacity;
						if ( float.IsFinite( definition.TimeBetweenShots ) && definition.TimeBetweenShots > 0 )
							component["PrimaryDelay"] = definition.TimeBetweenShots;
						if ( (bool?)component["IncrementalReloading"] != true &&
							float.IsFinite( definition.ReloadTime ) && definition.ReloadTime > 0 )
							component["ReloadTime"] = definition.ReloadTime;
						if ( definition.FireType is "INSTANT_HIT" or "DELAYED_HIT" && definition.Pellets > 0 && component["Ballistics"] is JsonObject ballistics )
						{
							ballistics["Pellets"] = definition.Pellets;
							if ( definition.Pellets == 1 && float.IsFinite( definition.Damage ) && definition.Damage > 0 )
								ballistics["Damage"] = definition.Damage;
						}
						if ( definition.FireType is "INSTANT_HIT" or "DELAYED_HIT" && definition.Accuracy is { } recoil )
						{
							float gripAccuracy = gripComponent?.AccuracyModifier
								?? definition.DefaultMountedComponents?.FirstOrDefault( part => part.ComponentBone == "AAPGrip" ).AccuracyModifier
								?? 1f;
							var settings = new JsonObject
							{
								["AccuracySpread"] = gripAccuracy > 0f ? recoil.AccuracySpread / gripAccuracy : recoil.AccuracySpread,
								["RecoilAccuracyMax"] = recoil.RecoilAccuracyMax,
								["RecoilErrorTime"] = recoil.RecoilErrorTime,
								["RecoilRecoveryRate"] = recoil.RecoilRecoveryRate,
								["BatchSpread"] = recoil.BatchSpread,
								["ResponsiveRecovery"] = recoil.ResponsiveRecovery,
								["ShakeInterval"] = recoil.ShakeInterval
							};
							if ( recoil.ShakeAmplitude is { } amplitude ) settings["ShakeAmplitude"] = amplitude;
							if ( recoil.AccurateModeModifier is { } accurate ) settings["AccurateModeModifier"] = accurate;
							if ( recoil.RunAndGunModifier is { } running ) settings["RunAndGunModifier"] = running;
							if ( recoil.RunAndGunMinimum is { } minimum ) settings["RunAndGunMinimum"] = minimum;
							component["MountedRecoil"] = settings;
						}
					}
					if ( retailDefinition is { Identity.Flags.Length: > 0 } useDefinition )
					{
						var flags = useDefinition.Identity.Flags.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
						component["BlocksUseWhileClimbing"] = !flags.Contains( "UsableClimbing", StringComparer.Ordinal );
						component["BlocksUseUnderwater"] = !flags.Contains( "UsableUnderwater", StringComparer.Ordinal );
						component["BlocksUseInCover"] = !flags.Contains( "UsableInCover", StringComparer.Ordinal );
						if ( (string)component["__type"] == "UspWeapon" )
							component["DisplayRechargeTime"] = flags.Contains( "DisplayRechargeTimeHUD", StringComparer.Ordinal );
					}

					if ( weaponId == "appistol" ) component["AutomaticTrigger"] = true;
					if ( weaponId is "stungun" or "stungun_mp" or "tranquilizer" )
					{
						component["UsesAmmo"] = false;
						component["ClipMaxSize"] = 1;
						component["AttackDamageTags"] = "stun";
					}
					if ( weaponId == "stunrod" ) component["AttackDamageTags"] = "melee,stun";
					if ( weaponId == "raypistol" )
					{
						component["UsesAmmo"] = false;
						component["PulseRadius"] = 100f;
					}
					if ( weaponId == "flashlight" ) component["ControlsFlashlight"] = true;
					if ( IsCase( weaponId ) )
					{
						component["CarryOnly"] = true;
						component["HoldType"] = WeaponHolds.Item;
						component["UsableByNpcs"] = false;
					}
					if ( IsUtility( weaponId ) )
					{
						component["__type"] = "MountedUtilityWeapon";
						component["UsesAmmo"] = false;
						component["AttackSound"] = null;
						component["UsableByNpcs"] = false;
						component["HoldType"] = WeaponHolds.Item;
						component["TargetTag"] = weaponId switch
						{
							"digiscanner" => "gtav_scan_target",
							"metaldetector" => "gtav_metal_target",
							_ => "gtav_hack_target"
						};
						component["ActivatesButton"] = weaponId == "hackingdevice";
						component["PrimaryDelay"] = 0.333f;
					}
					if ( weaponId == "fireextinguisher" )
					{
						component["ExtinguishesFire"] = true;
						component["SprayEffect"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = "mount://gtav/weapons/fireextinguisher/spray.prefab" };
						component["AttackSound"] = null;
						component["HoldType"] = WeaponHolds.Item;
						component["PrimaryAutomatic"] = true;
						component["PrimaryDelay"] = 0.2f;
						component["Range"] = 160f;
					}
					if ( IsPourable( weaponId ) )
					{
						component["SpillPrefab"] = new JsonObject { ["_type"] = "gameobject", ["prefab"] = $"mount://gtav/weapons/{weaponId}/spill.prefab" };
						component["HoldType"] = WeaponHolds.Item;
						component["AttackSound"] = null;
						component["UsesAmmo"] = true;
						component["UsesClips"] = true;
						component["ClipMaxSize"] = 20;
						component["PrimaryAutomatic"] = true;
						component["PrimaryDelay"] = 0.3f;
						component["Range"] = 110f;
					}
					if ( weaponId is "gadgetpistol" or "musket" ) component["ClipMaxSize"] = 1;
					if ( weaponId is "railgun" or "railgunxm3" ) component["PrimaryAutomatic"] = false;
					if ( weaponId is "sawnoffshotgun" or "dbshotgun" )
					{
						component["ClipMaxSize"] = 2;
						component["IncrementalReloading"] = false;
						component["ReloadTime"] = weaponId == "dbshotgun" ? 2.5f : 2.167f;
					}
					if ( model == "mount://gtav/models/w_sg_assaultshotgun.vmdl" )
					{
						component["ClipMaxSize"] = 8;
						component["IncrementalReloading"] = false;
						component["ReloadTime"] = 2.467f;
						component["AutomaticTrigger"] = true;
					}
					if ( weaponId == "autoshotgun" )
					{
						component["IncrementalReloading"] = false;
						component["ReloadTime"] = 2.3f;
						component["AutomaticTrigger"] = true;
					}
					if ( weaponId == "heavyshotgun" )
					{
						component["IncrementalReloading"] = false;
						component["AutomaticTrigger"] = true;
					}
					if ( weaponId == "musket" && component["Ballistics"] is JsonObject musketBallistics )
						musketBallistics["Pellets"] = 1;

					if ( retailDefinition is { ReloadTime: <= 0f } timedReload &&
						(bool?)component["IncrementalReloading"] != true )
					{
						if ( Host.FindSharedMagazineReloadDuration( sourceModel, weaponId, magazineComponent, timedReload.ReloadAnimationRate, cover: false ) is > 0f and { } duration )
							component["ReloadTime"] = duration;
						if ( Host.FindSharedMagazineReloadDuration( sourceModel, weaponId, magazineComponent, timedReload.ReloadAnimationRate, cover: true ) is > 0f and { } coverDuration )
							component["MountedCoverReloadDuration"] = coverDuration;
					}
					if ( retailDefinition is { ReloadTime: <= 0f } phasedReload &&
						(bool?)component["IncrementalReloading"] == true &&
						Host.FindIncrementalReloadDurations( sourceModel, weaponId, magazineComponent, phasedReload.ReloadAnimationRate ) is { } phases )
					{
						component["ReloadStartTime"] = phases.Intro;
						component["ReloadTime"] = phases.Loop;
						component["ReloadExitTime"] = phases.Exit;
						component["EmptyReloadExitTime"] = phases.EmptyExit;
					}

					if ( retailDefinition is { } armed && component["PrimaryAmmoType"] is not null && (bool?)component["UsesAmmo"] != false )
					{
						string ammo = armed.Combat.Ammo;
						if ( magazineComponent is not null && armed.Magazines?.TryGetValue( magazineComponent, out var clip ) == true &&
							clip.AmmoOverride is { Length: > 0 } overrideAmmo && Host.HasWeaponAmmo( overrideAmmo ) )
						{
							ammo = overrideAmmo;
							if ( clip.TracerSpacing > 0 )
							{
								component["MagazineTracerSpacing"] = clip.TracerSpacing;
								component["MagazineTracerForceLast"] = clip.TracerForceLast;
							}
						}
						if ( ammo is { Length: > 0 } && Host.HasWeaponAmmo( ammo ) )
						{
							component["PrimaryAmmoType"] = "mount://gtav/" + WeaponAmmoLoader.PathFor( ammo );
							if ( armed.Pickup is { } pickup && string.Equals( pickup.Ammo, ammo, StringComparison.OrdinalIgnoreCase ) )
								component["PickupAmmoAmount"] = pickup.Amount;
						}
					}

					if ( retailDefinition is { FireType: "INSTANT_HIT" or "DELAYED_HIT" } retail && component["Ballistics"] is JsonObject retailBallistics )
					{
						if ( retail.FireType == "DELAYED_HIT" && retail.Combat.BulletSpeed is > 0f and { } speed )
							retailBallistics["HitTravelSpeed"] = speed * PacketReader.UnitsPerMetre;
						if ( retail.Combat.Range is > 0f and { } range )
							retailBallistics["Range"] = range * PacketReader.UnitsPerMetre;
						if ( retail.Combat is { FalloffStart: { } start, FalloffEnd: { } end, FalloffModifier: >= 0f and < 1f and { } multiplier } && end > start )
						{
							var barrel = barrelComponent ?? retail.DefaultMountedComponents?.FirstOrDefault( part => part.ComponentBone == "AAPBarrel" );
							float rangeScale = barrel?.Falloff?.RangeMultiplier ?? 1f;
							float damageScale = barrel?.Falloff?.DamageMultiplier ?? 1f;
							retailBallistics["RangeFalloff"] = new JsonObject
							{
								["Start"] = start * rangeScale * PacketReader.UnitsPerMetre,
								["End"] = end * rangeScale * PacketReader.UnitsPerMetre,
								["EndMultiplier"] = Math.Clamp( multiplier * damageScale, 0f, 1f )
							};
						}
						if ( retail.Combat.Automatic is { } automatic )
						{
							component["PrimaryAutomatic"] = automatic;
							if ( (string)component["__type"] is "UspWeapon" or "ShotgunWeapon" )
								component["AutomaticTrigger"] = automatic;
						}
					}
				}
				if ( (string)component?["__type"] is "Sandbox.ModelRenderer" or "Sandbox.SkinnedModelRenderer" )
				{
					hasWeaponRenderer = true;
					component["Model"] = model;
					AddDefaultMountedComponents( obj, firstPerson: false );
					if ( heldPath is not null && (magazineComponent is not null || bodyVariant is not null) && FindMagazineModel() is { } pickupMagazine )
					{
						string clip = FindMagazineComponent( Host.FindWeaponDefinition( "WEAPON_" + weaponId, WeaponModelName( modelName ) ) );
						if ( clip is not null && (magazineComponent is not null || bodyVariant?.ComponentModels.ContainsKey( clip ) == true) )
							AddMountedComponent( obj, new( clip, pickupMagazine, "WAPClip", "AAPClip" ), "mounted_pickup_magazine", firstPerson: false );
					}
					if ( animateWorldModel && (string)component["__type"] == "Sandbox.SkinnedModelRenderer" )
						component["UseAnimGraph"] = false;
					if ( magazine is not null && weaponId != "musket" )
					{
						component["CreateAttachments"] = true;
						AddWorldMagazine( obj, magazine );
						magazine = null;
					}
				}
			}
			if ( hasWeaponRenderer ) AddMountedPalette( components );
		}
		foreach ( var child in donorChildren )
			if ( (string)child["Name"] is not ("WAPClip" or "mounted_optic") )
				SetPresentation( child, magazine, animateWorldModel );
	}

	void AddMountedPalette( JsonArray components )
	{
		if ( weaponId is null || modelName is null ) return;
		var tints = Host.FindWeaponDefinition( "WEAPON_" + weaponId, WeaponModelName( modelName ) )?.TintSpecs;
		int finish = Math.Max( 0, paletteRow );
		var tuning = tints is not null && finish < tints.Rows.Count ? tints.Rows[finish] : null;
		if ( paletteRow < 0 && tuning is null ) return;
		var appearance = new JsonObject
		{
			["__type"] = "MountedWeaponPalette",
			["__guid"] = Guid.NewGuid(),
			["Row"] = paletteRow
		};
		if ( tuning is { } spec )
		{
			appearance["SpecularFinish"] = FormattableString.Invariant( $"{spec.Fresnel},{spec.FalloffMultiplier},{spec.IntensityMultiplier},1" );
			uint rgb = spec.SecondaryRgb;
			float red = ((rgb >> 16) & 255) / 255f;
			float green = ((rgb >> 8) & 255) / 255f;
			float blue = (rgb & 255) / 255f;
			appearance["SecondarySpecularColor"] = FormattableString.Invariant( $"{red},{green},{blue},{spec.SecondaryIntensity}" );
			appearance["SecondarySpecularFactor"] = spec.SecondaryFactor;
		}
		components.Add( appearance );
	}

	void ApplyMagazineVisibility( JsonObject component, bool includeWorld )
	{
		string source = WeaponModelName( modelName );
		var windows = new JsonObject();
		AddWindows( firstPerson: true );
		if ( includeWorld ) AddWindows( firstPerson: false );
		if ( windows.Count > 0 ) component["MountedMagazineHideWindows"] = windows;

		void AddWindows( bool firstPerson )
		{
			foreach ( var window in Host.ReadWeaponMagazineVisibility( source, weaponId, magazineComponent, firstPerson ) )
				windows[window.Sequence] = FormattableString.Invariant( $"{window.Release},{window.Create}" );
		}
	}

	void AddFiringSoundPaths( JsonNode component, string property, uint audioId, bool player, bool automatic )
	{
		bool suppressed = suppressorComponent.HasValue;
		if ( Host.FindWeaponFireRetrigger( audioId, suppressed, player, automatic ) is { } cue )
		{
			component[property] = Paths( cue.Start );
			if ( cue.Repeat.Length > 0 )
				component[player ? "MountedLocalFireRepeatSounds" : "MountedNpcFireRepeatSounds"] = Paths( cue.Repeat );
			component[player ? "MountedLocalFireStopSounds" : "MountedNpcFireStopSounds"] = Paths( cue.Stop );
			component[player ? "MountedLocalFireInterval" : "MountedNpcFireInterval"] = cue.Interval;
			if ( cue.PitchVariance > 0 )
				component[player ? "MountedLocalFirePitchVariance" : "MountedNpcFirePitchVariance"] = cue.PitchVariance;
			return;
		}
		var layers = Host.FindWeaponFireLayers( audioId, suppressed, player );
		if ( layers.Length == 0 ) return;
		component[property] = Paths( layers );

		static JsonArray Paths( ManagedReader.VehicleAudioCatalog.WeaponAudioLayer[] layers )
		{
			var paths = new JsonArray();
			foreach ( var layer in layers ) paths.Add( WeaponAudioLoader.PathFor( layer ) );
			return paths;
		}
	}

	static void ApplyExplosionTuning( JsonNode component, ManagedReader.WeaponDefinitions.BlastTuning? tuning,
		string radiusProperty, string centreProperty, string edgeProperty )
	{
		if ( tuning is not { } blast ) return;
		component[radiusProperty] = blast.Radius * PacketReader.UnitsPerMetre;
		component[centreProperty] = blast.CentreDamage;
		component[edgeProperty] = blast.EdgeDamage;
	}

	static bool IsNonExplosiveThrow( string id ) => id is "ball" or "snowball" or "acidpackage" or "newspaper" or "flare" or "bird_crap";

	static string SerializeTargetRange( GtaV.ManagedReader.WeaponMeleeActions.TargetRange range ) =>
		FormattableString.Invariant( $"{range.MinDistance * PacketReader.UnitsPerMetre},{range.MaxDistance * PacketReader.UnitsPerMetre},{range.MinAngle},{range.MaxAngle}" );

	static void AddWorldMagazine( JsonObject obj, string magazine )
	{
		if ( obj["Children"] is not JsonArray children )
			obj["Children"] = children = new JsonArray();
		children.Add( new JsonObject
		{
			["__guid"] = Guid.NewGuid(),
			["__version"] = 2,
			["Name"] = "WAPClip",
			["Tags"] = "mounted_magazine",
			["Enabled"] = true,
			["Components"] = new JsonArray( new JsonObject
			{
				["__type"] = "Sandbox.ModelRenderer",
				["__guid"] = Guid.NewGuid(),
				["Model"] = magazine
			} )
		} );
	}

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}
