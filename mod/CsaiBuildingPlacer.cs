using System;
using System.Collections;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct PlacementOutcome
    {
        public BuildingInfo Info;
        public Vector3 Position;
        public float Angle;
        public int CostCents;
        public string Estimate;
        public string[] Errors;
        public ushort Building;
        public string[] Collisions;

        public bool Succeeded => Errors.Length == 0;
    }

    public static class CsaiBuildingPlacer
    {
        private const float RayStartHeight = 4000f;
        private const float RayLength = 8000f;
        private const float SamePlaceMetres = 1f;
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        public static PlacementOutcome Preview(BuildingInfo info, Vector2 at, float rotationDegrees)
        {
            return WithBuildingTool(info, 0, rotationDegrees, tool => Aim(tool, info, at));
        }

        public static PlacementOutcome Place(BuildingInfo info, Vector2 at, float rotationDegrees)
        {
            return WithBuildingTool(info, 0, rotationDegrees, tool =>
            {
                PlacementOutcome aimed = Aim(tool, info, at);
                if (!aimed.Succeeded)
                    return aimed;
                RunCreateBuilding(tool);
                aimed.Building = BuildingAt(info, aimed.Position);
                if (aimed.Building == 0)
                    aimed.Errors = new[] { "the game did not create the building" };
                return aimed;
            });
        }

        public static PlacementOutcome PreviewRelocate(ushort buildingId, BuildingInfo info, Vector2 to, float rotationDegrees)
        {
            return WithBuildingTool(null, buildingId, rotationDegrees, tool => Aim(tool, info, to));
        }

        public static PlacementOutcome Relocate(ushort buildingId, BuildingInfo info, Vector2 to, float rotationDegrees)
        {
            return WithBuildingTool(null, buildingId, rotationDegrees, tool =>
            {
                PlacementOutcome aimed = Aim(tool, info, to);
                if (!aimed.Succeeded)
                    return aimed;
                RunCreateBuilding(tool);
                aimed.Building = buildingId;
                return aimed;
            });
        }

        private static void RunCreateBuilding(BuildingTool tool)
        {
            IEnumerator create = (IEnumerator)typeof(BuildingTool).GetMethod("CreateBuilding", Private, null, Type.EmptyTypes, null).Invoke(tool, null);
            while (create.MoveNext()) { }
        }

        private static PlacementOutcome WithBuildingTool(BuildingInfo info, int relocateId, float rotationDegrees, Func<BuildingTool, PlacementOutcome> use)
        {
            BuildingTool tool = ToolsModifierControl.GetTool<BuildingTool>();
            if (tool == null)
                throw new InvalidOperationException("the game's building tool is not available");
            BuildingInfo chosenBefore = tool.m_prefab;
            float angleBefore = tool.m_angle;
            int relocateBefore = tool.m_relocate;
            tool.m_prefab = info;
            tool.m_relocate = relocateId;
            tool.m_angle = rotationDegrees;
            try
            {
                return use(tool);
            }
            finally
            {
                Set(tool, "m_mouseRayValid", false);
                tool.m_prefab = chosenBefore;
                tool.m_angle = angleBefore;
                tool.m_relocate = relocateBefore;
            }
        }

        private static PlacementOutcome Aim(BuildingTool tool, BuildingInfo info, Vector2 at)
        {
            Set(tool, "m_mouseRay", new Ray(new Vector3(at.x, RayStartHeight, at.y), Vector3.down));
            Set(tool, "m_mouseRayLength", RayLength);
            Set(tool, "m_mouseRayValid", true);
            Set(tool, "m_mouseAngle", tool.m_angle * Mathf.Deg2Rad);
            tool.SimulationStep();
            int productionRate = (int)Get(tool, "m_productionRate");
            string estimate = (info.m_buildingAI.GetConstructionInfo(productionRate) ?? "").Trim();
            return new PlacementOutcome
            {
                Info = info,
                Position = (Vector3)Get(tool, "m_mousePosition"),
                Angle = (float)Get(tool, "m_mouseAngle"),
                CostCents = (int)Get(tool, "m_constructionCost"),
                Estimate = estimate,
                Errors = CsaiToolErrors.Messages((ToolBase.ToolErrors)Get(tool, "m_placementErrors")),
                Collisions = CsaiCollisions.FromLastCheck(),
            };
        }

        private static ushort BuildingAt(BuildingInfo info, Vector3 position)
        {
            BuildingManager buildings = Singleton<BuildingManager>.instance;
            for (int id = (int)buildings.m_buildings.m_size - 1; id > 0; id--)
            {
                Building building = buildings.m_buildings.m_buffer[id];
                if ((building.m_flags & Building.Flags.Created) != 0 && building.Info == info && Vector3.Distance(building.m_position, position) < SamePlaceMetres)
                    return (ushort)id;
            }
            return 0;
        }

        private static void Set(BuildingTool tool, string field, object value)
        {
            typeof(BuildingTool).GetField(field, Private).SetValue(tool, value);
        }

        private static object Get(BuildingTool tool, string field)
        {
            return typeof(BuildingTool).GetField(field, Private).GetValue(tool);
        }
    }
}
