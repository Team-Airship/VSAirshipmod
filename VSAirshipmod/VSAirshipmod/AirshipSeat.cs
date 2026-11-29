using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using VSAirshipmod;

#nullable disable

namespace Vintagestory.GameContent
{
    public class EntityAirshipSeat : EntityRideableSeat
    {
        public override EnumMountAngleMode AngleMode => config.AngleMode;
        protected override bool ApplyEntityRenderAnglesToSeatPosition => false;
        Dictionary<string, string> animations => (Entity as EntityAirship).MountAnimations;
        public string actionAnim;

        public override AnimationMetaData SuggestedAnimation
        {
            get
            {
                if (actionAnim == null) return null;

                if (Passenger?.Properties?.Client.AnimationsByMetaCode?.TryGetValue(actionAnim, out var ameta) == true)
                {
                    return ameta;
                }

                return null;
            }
        }



        public EntityAirshipSeat(IMountable mountablesupplier, string seatId, SeatConfig config) : base(mountablesupplier, seatId, config)
        {
            RideableClassName = "airship";
            controls.OnAction = onControls;
        }

        public override bool CanMount(EntityAgent entityAgent)
        {
            if (config.Attributes?["ropeTieablesOnly"].AsBool(false) == true)
            {
                return entityAgent.HasBehavior<EntityBehaviorRopeTieable>();
            }

            return base.CanMount(entityAgent);
        }

        public override bool CanUnmount(EntityAgent entityAgent)
        {
            if (entityAgent.Alive && Entity?.GetBehavior<EntityBehaviorKinematicCollider>() != null)
            {
                return TryGetExitPosition(entityAgent, out _);
            }
            return base.CanUnmount(entityAgent);
        }

        public bool TryGetExitPosition(EntityAgent entityAgent, out EntityPos exitPos)
        {
            exitPos = SeatPosition.Copy();
            var airship = Entity as EntityAirship;
            if (airship == null) return false;

            ColliderTransform transform = airship.GetKinematicColliderTransform();
            IWorldAccessor world = entityAgent.World;
            Cuboidf originBox = entityAgent.OriginCollisionBox;
            var kc = airship.GetBehavior<EntityBehaviorKinematicCollider>();
            bool hasCollider = world.CollisionScene.TryGetCollider(kc?.ColliderId ?? 0, out Collider collider);
            if (hasCollider)
            {
                collider = collider.WithTransform(airship.Pos.Dimension, transform);
                if (!collider.CanCarryEntities || !new CollisionQueryFilter(CollisionLayer.Entity, CollisionLayer.All, 0L, 0L).Matches(collider))
                {
                    hasCollider = false;
                }
            }

            // Candidate exit XY positions: 1) inward toward centerline, 2) seat position, 3) airship center
            Vec3d seatPos = SeatPosition.XYZ;
            Vec3d centerPos = airship.Pos.XYZ;
            Vec3d toCenter = new Vec3d(centerPos.X - seatPos.X, 0, centerPos.Z - seatPos.Z);
            double len = toCenter.Length();
            Vec3d inwardPos = len > 0.05
                ? new Vec3d(seatPos.X + toCenter.X / len * 0.45, seatPos.Y, seatPos.Z + toCenter.Z / len * 0.45)
                : seatPos.Clone();

            Vec3d[] candidates = new[]
            {
                inwardPos,
                seatPos,
                new Vec3d(centerPos.X, seatPos.Y, centerPos.Z)
            };

            for (int ci = 0; ci < candidates.Length; ci++)
            {
                var cand = candidates[ci];
                EntityPos testPos = SeatPosition.Copy();
                testPos.SetPos(cand);

                if (hasCollider)
                {
                    double startY = testPos.Y + 1.2 - originBox.Y1;
                    Cuboidd box = originBox.ToDouble().Translate(testPos.X, startY, testPos.Z);
                    double sweepDist = originBox.Height + 1.8;
                    bool hit = collider.TrySweepAABB(box, 0.0, -sweepDist, 0.0, out double fraction);
                    if (hit)
                    {
                        testPos.Y = startY - sweepDist * fraction + 0.02;
                    }
                    else
                    {
                        testPos.Y += 1.0;
                    }

                    box.SetAndTranslate(originBox, testPos.X, testPos.Y, testPos.Z);
                    bool colIntersects = collider.Intersects(box);
                    bool blockCol = world.CollisionTester.IsColliding(world.BlockAccessor, originBox, testPos.XYZ, testPos.Dimension, alsoCheckTouch: false);
                    bool sceneCol = world.CollisionScene.IntersectsAny(originBox.ToDouble().Translate(testPos.X, testPos.Y, testPos.Z), testPos.Dimension, alsoCheckTouch: false, new CollisionQueryFilter(CollisionLayer.Entity, CollisionLayer.All, 0L, airship.EntityId));
                    if (colIntersects || blockCol || sceneCol)
                    {
                        continue;
                    }
                }
                else
                {
                    testPos.Y += 1.0;
                    if (world.CollisionTester.IsColliding(world.BlockAccessor, originBox, testPos.XYZ, testPos.Dimension, alsoCheckTouch: false)) continue;
                    if (world.CollisionScene.IntersectsAny(originBox.ToDouble().Translate(testPos.X, testPos.Y, testPos.Z), testPos.Dimension, alsoCheckTouch: false, new CollisionQueryFilter(CollisionLayer.Entity, CollisionLayer.All, 0L, airship.EntityId))) continue;
                }

                exitPos = testPos;
                return true;
            }

            // Fallback: place slightly above seat so player never spawns under the hull
            exitPos = SeatPosition.Copy();
            exitPos.Y += 1.0;
            return true;
        }

        public override void DidMount(EntityAgent entityAgent)
        {
            base.DidMount(entityAgent);
            entityAgent.AnimManager.StartAnimation(config.Animation ?? animations["idle"]);
        }

        public override void DidUnmount(EntityAgent entityAgent)
        {
            EntityPos exitPos = null;
            bool teleported = false;
            if (Entity?.GetBehavior<EntityBehaviorKinematicCollider>() != null)
            {
                teleported = TryGetExitPosition(entityAgent, out exitPos);
                if (teleported)
                {
                    entityAgent.Pos.SetPos(exitPos);
                    entityAgent.Pos.Motion.Set(0.0, 0.0, 0.0);
                }
            }

            if (Passenger != null)
            {
                foreach ((string key, string animation) in animations)
                {
                    Passenger.AnimManager?.StopAnimation(animation);
                }
                Passenger.AnimManager?.StopAnimation(config.Animation);
                Passenger.Pos.Roll = 0;
            }

            base.DidUnmount(entityAgent);

            if (teleported)
            {
                var kc = Entity.GetBehavior<EntityBehaviorKinematicCollider>();
                var airship = Entity as EntityAirship;
                bool standing = airship != null && (entityAgent.GetBehavior<EntityBehaviorControlledPhysics>()?.TryStandOnCollider(kc?.ColliderId ?? 0, airship.GetKinematicColliderTransform(), resetMountedCollisionBox: true) ?? false);
                entityAgent.OnGround = standing;
                entityAgent.Swimming = false;
                entityAgent.FeetInLiquid = false;
                if (!standing)
                {
                    entityAgent.Pos.Motion.Set(Entity.Pos.Motion);
                }
                entityAgent.PhysicsUpdateWatcher?.Invoke(0f, entityAgent.Pos.XYZ);
            }
        }

        protected override void tryTeleportToFreeLocation()
        {
            if (Entity?.GetBehavior<EntityBehaviorKinematicCollider>() != null) return;

            var world = Passenger.World;
            var ba = Passenger.World.BlockAccessor;

            double shortestDistance = 99;
            Vec3d shortestTargetPos = null;

            // var entityBoat = this.Entity;
            /*var ebox = entityBoat.CollisionBox.ToDouble().Translate(entityBoat.ServerPos.XYZ);
            var passengerBox = Passenger.CollisionBox.ToDouble().Translate(Passenger.ServerPos.XYZ);*/
            //&& !ebox.Intersects(passengerBox)

            for (int dx = -4; dx <= 4; dx++)
            {
                for (int dy = 0; dy < 2; dy++)
                {
                    for (int dz = -4; dz <= 4; dz++)
                    {
                        var targetPos = Passenger.Pos.XYZ.AsBlockPos.ToVec3d().Add(dx + 0.5, dy + 0.1, dz + 0.5);
                        var block = ba.GetBlockRaw((int)targetPos.X, (int)(targetPos.Y - 0.15), (int)targetPos.Z, BlockLayersAccess.MostSolid);
                        var upfblock = ba.GetBlockRaw((int)targetPos.X, (int)(targetPos.Y), (int)targetPos.Z, BlockLayersAccess.Fluid);
                        if (upfblock.Id == 0 && block.SideSolid[BlockFacing.UP.Index] && !world.CollisionTester.IsColliding(ba, Passenger.CollisionBox, targetPos, false))
                        {
                            var dist = targetPos.DistanceTo(Passenger.Pos.XYZ);
                            if (dist < shortestDistance)
                            {
                                shortestDistance = dist;
                                shortestTargetPos = targetPos;
                            }
                        }
                    }
                }
            }

            if (shortestTargetPos != null)
            {
                this.Passenger.TeleportTo(shortestTargetPos);
                return;
            }

            bool found = false;
            for (int dx = -1; !found && dx <= 1; dx++)
            {
                for (int dz = -1; !found && dz <= 1; dz++)
                {
                    var targetPos = Passenger.Pos.XYZ.AsBlockPos.ToVec3d().Add(dx + 0.5, 1.1, dz + 0.5);
                    if (!world.CollisionTester.IsColliding(ba, Passenger.CollisionBox, targetPos, false))
                    {
                        this.Passenger.TeleportTo(targetPos);
                        found = true;
                        break;
                    }
                }
            }
        }

        internal void onControls(EnumEntityAction action, bool on, ref EnumHandling handled)
        {
            if (action != EnumEntityAction.Sneak || !on) return;

            var airship = Entity as EntityAirship;
            var agent = Passenger as EntityAgent;
            if (airship == null || agent == null) return;

            if (Entity?.Api is ICoreClientAPI capi && capi.World.Player.Entity == Passenger && airship.IsFlying)
            {
                capi.TriggerIngameError(this, "dismountwarnining", Lang.Get("vsairshipmod:dismount-warning"));
            }

            //If not flying single tap dismounts immediately
            if (!airship.IsFlying)
            {
                agent?.TryUnmount();
                controls.StopAllMovement();
                return;
            }

            //if (agent.Api.Side == EnumAppSide.Server) return;

            long nowMs = agent.World.ElapsedMilliseconds;
            long lastTapMs = agent.Attributes.GetLong("airshipLastSneakTap", 0);

            if (lastTapMs < nowMs)
            {
                long delta = nowMs - lastTapMs;

                if (delta < 300 && delta > 50) //first value is the threshold needed in ms, second is the gap between taps in ms
                {
                    agent.TryUnmount();
                    controls.StopAllMovement();
                    agent.Attributes.SetLong("airshipLastSneakTap", 0);
                    return;
                }
            }

            //Record single tap
            agent.Attributes.SetLong("airshipLastSneakTap", nowMs);

            
        }
    }


}