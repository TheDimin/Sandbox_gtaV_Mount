using System;
using System.Collections.Generic;
using System.Linq;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal static class TrevorRagdoll
{
	internal static void Add( ModelBuilder builder, FragmentPose.BoneBinding[] bones, Transform[] bind )
	{
		var indices = bones.Select( (bone, index) => (bone.Name, index) ).ToDictionary( bone => bone.Name, bone => bone.index );
		var bodies = new Dictionary<string, int>();

		AddBody( "SKEL_ROOT", "SKEL_Spine1", null, 14, 5.3f, 0, 0 );
		AddBody( "SKEL_Spine1", "SKEL_Neck_1", "SKEL_ROOT", 20, 5.7f, 35, 25 );
		AddBody( "SKEL_Head", null, "SKEL_Spine1", 5, 3.6f, 55, 50 );
		foreach ( string side in new[] { "L", "R" } )
		{
			string prefix = $"SKEL_{side}_";
			AddBody( prefix + "UpperArm", prefix + "Forearm", "SKEL_Spine1", 2.4f, 2.1f, 145, 100 );
			AddBody( prefix + "Forearm", prefix + "Hand", prefix + "UpperArm", 1.6f, 1.7f, 130, 65 );
			AddBody( prefix + "Hand", prefix + "Finger10", prefix + "Forearm", 0.6f, 1.25f, 70, 50 );
			AddBody( prefix + "Thigh", prefix + "Calf", "SKEL_ROOT", 7, 3.15f, 100, 55 );
			AddBody( prefix + "Calf", prefix + "Foot", prefix + "Thigh", 4, 2.45f, 135, 15 );
			AddBody( prefix + "Foot", prefix + "Toe0", prefix + "Calf", 1.1f, 2.1f, 65, 35 );
		}

		void AddBody( string name, string end, string parent, float mass, float radius, float swing, float twist )
		{
			var pose = bind[indices[name]];
			var body = builder.AddBody( mass, boneName: name ).SetDamping( 0.25f, 1.4f );
			body.BindPose = pose;
			int bodyIndex = bodies.Count;
			bodies.Add( name, bodyIndex );
			var direction = Vector3.Up;
			if ( end is null )
			{
				body.AddSphere( new Sphere( pose.PointToLocal( pose.Position + Vector3.Up * 2 ), radius ) );
			}
			else
			{
				var delta = bind[indices[end]].Position - pose.Position;
				direction = delta.Normal;
				float inset = Math.Min( radius, delta.Length * 0.45f );
				body.AddCapsule( new Capsule( pose.PointToLocal( pose.Position + direction * inset ),
					pose.PointToLocal( pose.Position + delta - direction * inset ), radius ) );
			}
			if ( parent is null ) return;
			var frame = new Transform( pose.Position, Rotation.LookAt( direction ) );
			builder.AddBallJoint( bodies[parent], bodyIndex, bind[indices[parent]].ToLocal( frame ), pose.ToLocal( frame ) )
				.WithSwingLimit( swing ).WithTwistLimit( -twist, twist );
		}
	}
}
