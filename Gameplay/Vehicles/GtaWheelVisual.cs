using System;
using System.Linq;
using Sandbox;

namespace GtaV;

public sealed class GtaWheelVisual : Component, Component.ExecuteInEditor
{
	const string DirtAttribute = "GtaMountedVehicleDirt";

	[Property] public Model Model { get; set; }

	SceneObject WheelSceneObject { get; set; }
	GameObject _appearanceParent;
	ModelRenderer _appearanceBody;
	string _bodyPaintGroup;
	Vector4 _bodyDirt;
	(SceneObject Scene, Model Model, string Group) _wheelPaintGroup;

	protected override void OnPreRender()
	{
		if ( Application.IsHeadless ) return;
		var model = Model;
		if ( model is not { IsError: false } )
		{
			DeleteWheelVisual();
			return;
		}

		var transform = WorldTransform;
		if ( WheelSceneObject is null )
		{
			if ( GetComponent<ModelRenderer>() is { } legacy ) legacy.Enabled = false;
			WheelSceneObject = new SceneObject( Scene.SceneWorld, model, transform );
		}
		else
		{
			if ( WheelSceneObject.Model != model ) WheelSceneObject.Model = model;
			WheelSceneObject.Transform = transform;
		}
		ApplyVehicleAppearance( model );
	}

	void ApplyVehicleAppearance( Model model )
	{
		var parent = GameObject.Parent;
		if ( parent != _appearanceParent || !_appearanceBody.IsValid() )
		{
			_appearanceParent = parent;
			var body = parent?.Name == "Body" ? parent : parent?.Children.FirstOrDefault( child => child.Name == "Body" );
			_appearanceBody = body?.GetComponent<ModelRenderer>( true );
		}
		if ( _appearanceBody.IsValid() )
		{
			_bodyPaintGroup = _appearanceBody.MaterialGroup;
			_bodyDirt = _appearanceBody.Attributes.GetVector4( DirtAttribute );
		}
		var attributes = WheelSceneObject.Attributes;
		if ( attributes.GetVector4( DirtAttribute ) != _bodyDirt ) attributes.Set( DirtAttribute, _bodyDirt );

		if ( model.MaterialGroupCount == 0 )
		{
			_wheelPaintGroup = default;
			return;
		}
		var state = (WheelSceneObject, model, _bodyPaintGroup);
		if ( state == _wheelPaintGroup ) return;
		_wheelPaintGroup = state;
		var group = _bodyPaintGroup;
		if ( group?.IndexOf( " | Graphics ", StringComparison.Ordinal ) is int separator && separator >= 0 )
			group = group[..separator];
		if ( string.IsNullOrEmpty( group ) || model.GetMaterialGroupIndex( group ) < 0 ) group = "Original";
		if ( model.GetMaterialGroupIndex( group ) >= 0 ) WheelSceneObject.SetMaterialGroup( group );
	}

	protected override void OnDisabled() => DeleteWheelVisual();
	protected override void OnDestroy() => DeleteWheelVisual();

	void DeleteWheelVisual()
	{
		WheelSceneObject?.Delete();
		WheelSceneObject = null;
	}
}
