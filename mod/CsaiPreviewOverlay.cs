using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public sealed class NetworkPreviewSpec
    {
        public NetInfo Info;
        public NetTool.ControlPoint Start;
        public NetTool.ControlPoint Middle;
        public NetTool.ControlPoint End;
        public bool Curved;
        public bool HasErrors;
        public bool Invert;
        public bool SwitchDir;

        public static NetworkPreviewSpec From(NetworkPlan plan, bool hasErrors)
        {
            return new NetworkPreviewSpec
            {
                Info = plan.Info,
                Start = plan.Start,
                Middle = plan.Middle,
                End = plan.End,
                Curved = plan.Curved,
                HasErrors = hasErrors,
            };
        }
    }

    public sealed class CsaiPreviewOverlay : IRenderableManager
    {
        private static CsaiPreviewOverlay s_instance;
        private readonly FastList<NetTool.NodePosition> _nodePositions = new FastList<NetTool.NodePosition>();
        private readonly DrawCallData _drawCallData = default;
        private volatile NetworkPreviewSpec[] _active;

        public static void EnsureRegistered()
        {
            if (s_instance != null)
                return;
            s_instance = new CsaiPreviewOverlay();
            RenderManager.RegisterRenderableManager(s_instance);
        }

        public static void Show(params NetworkPreviewSpec[] specs)
        {
            EnsureRegistered();
            s_instance._active = specs;
        }

        public static void Clear()
        {
            if (s_instance != null)
                s_instance._active = null;
        }

        public string GetName() => "CsaiPreviewOverlay";

        public DrawCallData GetDrawCallData() => _drawCallData;

        public void BeginRendering(RenderManager.CameraInfo cameraInfo) { }

        public void EndRendering(RenderManager.CameraInfo cameraInfo)
        {
            NetworkPreviewSpec[] specs = _active;
            if (specs == null || specs.Length == 0)
                return;
            ToolController controller = Singleton<ToolManager>.instance.m_properties;
            if (controller != null)
                controller.RenderCollidingNotifications(cameraInfo, 0, 0);

            foreach (NetworkPreviewSpec spec in specs)
            {
                if (spec == null || spec.Info == null)
                    continue;
                NetTool.ControlPoint start = spec.Start;
                NetTool.ControlPoint middle = spec.Middle;
                NetTool.ControlPoint end = spec.End;
                if (middle.m_direction == Vector3.zero)
                {
                    start.m_direction = Vector3.forward;
                    middle.m_direction = Vector3.forward;
                    end.m_direction = Vector3.forward;
                }
                NetTool.CreateNode(
                    spec.Info, start, middle, end, _nodePositions, 1000,
                    test: false, visualize: true, autoFix: true, needMoney: false,
                    invert: spec.Invert, switchDir: spec.SwitchDir, 0,
                    out ushort _, out ushort _, out int _, out int _);
            }
        }

        public void BeginOverlay(RenderManager.CameraInfo cameraInfo) { }

        public void EndOverlay(RenderManager.CameraInfo cameraInfo)
        {
            NetworkPreviewSpec[] specs = _active;
            if (specs == null || specs.Length == 0)
                return;
            ToolController controller = Singleton<ToolManager>.instance.m_properties;
            if (controller == null)
                return;

            bool infoActive = Singleton<InfoManager>.instance.CurrentMode != InfoManager.InfoMode.None;
            bool anyError = false;
            foreach (NetworkPreviewSpec spec in specs)
                if (spec != null && spec.HasErrors)
                    anyError = true;

            Color sharedColor = anyError
                ? (infoActive ? controller.m_errorColorInfo : controller.m_errorColor)
                : (infoActive ? controller.m_validColorInfo : controller.m_validColor);
            Color warning = infoActive ? controller.m_warningColorInfo : controller.m_warningColor;
            controller.RenderColliding(cameraInfo, sharedColor, warning, sharedColor, warning, 0, 0);

            OverlayEffect overlay = Singleton<RenderManager>.instance.OverlayEffect;
            foreach (NetworkPreviewSpec spec in specs)
            {
                if (spec == null || spec.Info == null)
                    continue;
                Color color = spec.HasErrors
                    ? (infoActive ? controller.m_errorColorInfo : controller.m_errorColor)
                    : (infoActive ? controller.m_validColorInfo : controller.m_validColor);

                NetTool.ControlPoint start = spec.Start;
                NetTool.ControlPoint middle = spec.Middle;
                NetTool.ControlPoint end = spec.End;
                spec.Info.m_netAI.CheckBuildPosition(false, false, true, true, ref start, ref middle, ref end, out _, out _, out _, out _);

                Bezier3 bezier = default;
                bezier.a = start.m_position;
                bezier.d = end.m_position;
                NetSegment.CalculateMiddlePoints(bezier.a, middle.m_direction, bezier.d, -end.m_direction, true, true, out bezier.b, out bezier.c);

                if (spec.Curved)
                {
                    Segment3 seg1 = new Segment3(start.m_position, middle.m_position);
                    Segment3 seg2 = new Segment3(middle.m_position, end.m_position);
                    overlay.DrawSegment(cameraInfo, color, seg1, seg2, spec.Info.m_halfWidth * 2f, 8f, -1f, 1280f, renderLimits: false, alphaBlend: false);
                }
                overlay.DrawBezier(cameraInfo, color, bezier, spec.Info.m_halfWidth * 2f, -100000f, -100000f, -1f, 1280f, renderLimits: false, alphaBlend: false);
            }
        }

        public void UndergroundOverlay(RenderManager.CameraInfo cameraInfo) { }
        public void CheckReferences() { }
        public void InitRenderData() { }
        public bool CalculateGroupData(int groupX, int groupZ, int layer, ref int vertexCount, ref int triangleCount, ref int objectCount, ref RenderGroup.VertexArrays vertexArrays) => false;
        public void PopulateGroupData(int groupX, int groupZ, int layer, ref int vertexIndex, ref int triangleIndex, Vector3 groupPosition, RenderGroup.MeshData data, ref Vector3 min, ref Vector3 max, ref float maxRenderDistance, ref float maxInstanceDistance, ref bool requireSurfaceMaps) { }
    }
}
