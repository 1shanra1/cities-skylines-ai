using System;
using System.Collections;
using System.IO;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.UI;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public struct CameraView
    {
        public float TargetX;
        public float TargetZ;
        public float Width;
        public float Rotation;
        public float Tilt;
        public bool RenderZones;
        public InfoManager.InfoMode InfoMode;
        public InfoManager.SubInfoMode InfoSubMode;
    }

    public struct CameraPose
    {
        private static readonly string[] EffectsThatBlurOrHaze = { "DayNightFogEffect", "FogEffect", "TiltShiftEffect", "DepthOfField", "FilmGrainEffect" };

        private bool _controllerEnabled;
        private Behaviour[] _effectsSwitchedOff;
        private Vector3 _position;
        private Quaternion _rotation;
        private float _nearClip, _farClip;

        public static CameraPose Of(CameraController controller, Camera camera)
        {
            return new CameraPose
            {
                _controllerEnabled = controller.enabled,
                _position = camera.transform.position,
                _rotation = camera.transform.rotation,
                _nearClip = camera.nearClipPlane,
                _farClip = camera.farClipPlane,
                _effectsSwitchedOff = Array.FindAll(camera.GetComponents<Behaviour>(), IsEnabledBlurOrHaze),
            };
        }

        public void SwitchOffBlurAndHaze()
        {
            foreach (Behaviour effect in _effectsSwitchedOff)
                effect.enabled = false;
        }

        private static bool IsEnabledBlurOrHaze(Behaviour component)
        {
            return component.enabled && Array.IndexOf(EffectsThatBlurOrHaze, component.GetType().Name) >= 0;
        }

        public void RestoreTo(CameraController controller, Camera camera)
        {
            camera.transform.position = _position;
            camera.transform.rotation = _rotation;
            camera.nearClipPlane = _nearClip;
            camera.farClipPlane = _farClip;
            foreach (Behaviour effect in _effectsSwitchedOff)
                effect.enabled = true;
            controller.enabled = _controllerEnabled;
        }
    }

    public static class CsaiScreenshot
    {
        private const int FramesForDetailToLoad = 30;
        private const int MaxFramesForInfoMode = 180;
        private const int ExtraFramesAfterInfoMode = 3;
        private const float SquareImage = 1f;
        private const float AutomaticAspect = 0f;
        private const float NearClipPerMetreOfDistance = 0.005f;
        private const float FarClipBeyondTarget = 6000f;
        private const float LowestLodHeightPerMetreOfDistance = 0.16875f;

        public static IEnumerator Capture(CameraView view, int pixels, string path)
        {
            CameraController controller = ToolsModifierControl.cameraController;
            Camera camera = Camera.main;
            CameraPose original = CameraPose.Of(controller, camera);
            TerrainManager terrain = Singleton<TerrainManager>.instance;
            InfoManager info = Singleton<InfoManager>.instance;
            bool zonesWereShown = terrain.RenderZones;
            InfoManager.InfoMode originalMode = info.NextMode;
            InfoManager.SubInfoMode originalSubMode = info.NextSubMode;
            UITabstrip employmentTabs = view.InfoMode == InfoManager.InfoMode.Employment ? EmploymentTabstrip() : null;
            int originalEmploymentTab = employmentTabs != null ? employmentTabs.selectedIndex : -1;
            Singleton<RenderManager>.instance.RequiredAspect = SquareImage;
            try
            {
                controller.enabled = false;
                terrain.RenderZones = view.RenderZones;
                if (employmentTabs != null)
                    employmentTabs.selectedIndex = (int)view.InfoSubMode;
                info.SetCurrentMode(view.InfoMode, view.InfoSubMode);
                original.SwitchOffBlurAndHaze();

                int frame = 0;
                while (frame < FramesForDetailToLoad || (!InfoModeReady(info, view) && frame < MaxFramesForInfoMode))
                {
                    if (employmentTabs != null && employmentTabs.selectedIndex != (int)view.InfoSubMode)
                        employmentTabs.selectedIndex = (int)view.InfoSubMode;
                    Hold(camera, view);
                    yield return new WaitForEndOfFrame();
                    frame++;
                }
                if (Singleton<DistrictManager>.exists
                    && Singleton<DistrictManager>.instance.NamesVisible
                    && Singleton<DistrictManager>.instance.m_districtCount > 0)
                {
                    // Re-bake district name meshes after pass 1 has populated Unity's dynamic font atlas,
                    // avoiding a vanilla bug where atlas repacking leaves earlier districts with stale UVs.
                    Singleton<DistrictManager>.instance.NamesModified();
                }
                for (int extra = 0; extra < ExtraFramesAfterInfoMode; extra++)
                {
                    Hold(camera, view);
                    yield return new WaitForEndOfFrame();
                }

                yield return null;
                Hold(camera, view);
                using (FrameTarget target = new FrameTarget(camera, pixels))
                {
                    yield return new WaitForEndOfFrame();
                    WriteBytesAtomic(path, target.ReadPng());
                }
            }
            finally
            {
                Singleton<RenderManager>.instance.RequiredAspect = AutomaticAspect;
                terrain.RenderZones = zonesWereShown;
                if (employmentTabs != null && originalEmploymentTab >= 0)
                    employmentTabs.selectedIndex = originalEmploymentTab;
                info.SetCurrentMode(originalMode, originalSubMode);
                original.RestoreTo(controller, camera);
            }
        }

        private static bool InfoModeReady(InfoManager info, CameraView view)
        {
            if (info.CurrentMode != view.InfoMode || info.CurrentSubMode != view.InfoSubMode)
                return false;
            if (Singleton<CoverageManager>.exists && Singleton<CoverageManager>.instance.WaitingForIt())
                return false;
            return true;
        }

        private static UITabstrip EmploymentTabstrip()
        {
            EmploymentInfoViewPanel panel = UIView.library?.Get<EmploymentInfoViewPanel>("EmploymentInfoViewPanel");
            return panel?.Find<UITabstrip>("Tabstrip");
        }

        internal static void Hold(Camera camera, CameraView view)
        {
            Vector3 target = new Vector3(view.TargetX, 0f, view.TargetZ);
            target.y = Singleton<TerrainManager>.instance.SampleRawHeightSmoothWithWater(target, false, 0f);
            float distance = view.Width / 2f / Mathf.Tan(camera.fieldOfView / 2f * Mathf.Deg2Rad);
            Quaternion facing = Quaternion.Euler(view.Tilt, view.Rotation, 0f);

            camera.transform.rotation = facing;
            Vector3 camPos = target - facing * Vector3.forward * distance;
            float camGround = Singleton<TerrainManager>.instance.SampleRawHeightSmoothWithWater(camPos, false, 0f);
            if (camPos.y < camGround + 4f)
                camPos.y = camGround + 4f;
            camera.transform.position = camPos;
            camera.nearClipPlane = Mathf.Max(0.3f, distance * NearClipPerMetreOfDistance);
            camera.farClipPlane = distance + FarClipBeyondTarget;
            float heightAboveTarget = Mathf.Max(camPos.y - target.y, distance * Mathf.Sin(view.Tilt * Mathf.Deg2Rad));
            Singleton<RenderManager>.instance.CameraHeight = Mathf.Max(heightAboveTarget, distance * LowestLodHeightPerMetreOfDistance);
        }

        internal static void WriteBytesAtomic(string path, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
                if (File.Exists(path))
                    File.Delete(path);
                File.Move(tmp, path);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch { }
                throw;
            }
        }
    }

    public sealed class FrameTarget : IDisposable
    {
        private static readonly FieldInfo UndergroundTexture = typeof(UndergroundView).GetField("m_undergroundRGBD", BindingFlags.NonPublic | BindingFlags.Instance);

        private readonly Camera _camera;
        private readonly Rect _originalRect;
        private readonly RenderTexture _highRange;
        private readonly RenderTexture _displayRange;
        private readonly Texture2D _image;
        private readonly UndergroundView _underground;
        private readonly int _width;
        private readonly int _height;

        public FrameTarget(Camera camera, int pixels) : this(camera, pixels, pixels)
        {
        }

        public FrameTarget(Camera camera, int width, int height)
        {
            _camera = camera;
            _width = width;
            _height = height;
            _originalRect = camera.rect;
            _highRange = new RenderTexture(width, height, 32, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _displayRange = new RenderTexture(width, height, 0);
            _image = new Texture2D(width, height, TextureFormat.RGB24, false);
            camera.targetTexture = _highRange;
            camera.rect = new Rect(0f, 0f, 1f, 1f);
            _underground = camera.GetComponentInChildren<UndergroundView>();
            Camera.onPreCull += MatchUndergroundFrame;
        }

        private void MatchUndergroundFrame(Camera rendering)
        {
            if (_underground == null || rendering.gameObject != _underground.gameObject || rendering.targetTexture == null)
                return;
            RenderTexture screenSized = (RenderTexture)UndergroundTexture.GetValue(_underground);
            if (screenSized != null && screenSized.width == _width && screenSized.height == _height)
                return;
            RenderTexture matched = RenderTexture.GetTemporary(_width, _height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            if (screenSized != null)
                RenderTexture.ReleaseTemporary(screenSized);
            UndergroundTexture.SetValue(_underground, matched);
            rendering.targetTexture = matched;
        }

        private void ReadIntoImage()
        {
            Graphics.Blit(_highRange, _displayRange);
            RenderTexture.active = _displayRange;
            _image.ReadPixels(new Rect(0f, 0f, _width, _height), 0, 0);
            RenderTexture.active = null;
        }

        public byte[] ReadPng()
        {
            ReadIntoImage();
            return _image.EncodeToPNG();
        }

        public byte[] ReadJpg(int quality = 88)
        {
            ReadIntoImage();
            return _image.EncodeToJPG(quality);
        }

        public void Dispose()
        {
            Camera.onPreCull -= MatchUndergroundFrame;
            _camera.targetTexture = null;
            _camera.rect = _originalRect;
            UnityEngine.Object.Destroy(_image);
            UnityEngine.Object.Destroy(_displayRange);
            UnityEngine.Object.Destroy(_highRange);
        }
    }
}
