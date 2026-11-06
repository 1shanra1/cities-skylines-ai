using System;
using System.Collections;
using System.IO;
using ColossalFramework;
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
        public bool ShowZones;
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
            bool zonesWereShown = terrain.RenderZones;
            Singleton<RenderManager>.instance.RequiredAspect = SquareImage;
            try
            {
                controller.enabled = false;
                terrain.RenderZones = view.ShowZones;
                original.SwitchOffBlurAndHaze();
                for (int frame = 0; frame < FramesForDetailToLoad; frame++)
                {
                    Hold(camera, view);
                    yield return new WaitForEndOfFrame();
                }
                Hold(camera, view);
                File.WriteAllBytes(path, Render(camera, pixels));
            }
            finally
            {
                Singleton<RenderManager>.instance.RequiredAspect = AutomaticAspect;
                terrain.RenderZones = zonesWereShown;
                original.RestoreTo(controller, camera);
            }
        }

        private static void Hold(Camera camera, CameraView view)
        {
            Vector3 target = new Vector3(view.TargetX, 0f, view.TargetZ);
            target.y = Singleton<TerrainManager>.instance.SampleRawHeightSmoothWithWater(target, false, 0f);
            float distance = view.Width / 2f / Mathf.Tan(camera.fieldOfView / 2f * Mathf.Deg2Rad);
            Quaternion facing = Quaternion.Euler(view.Tilt, view.Rotation, 0f);

            camera.transform.rotation = facing;
            camera.transform.position = target - facing * Vector3.forward * distance;
            camera.nearClipPlane = distance * NearClipPerMetreOfDistance;
            camera.farClipPlane = distance + FarClipBeyondTarget;
            float heightAboveTarget = distance * Mathf.Sin(view.Tilt * Mathf.Deg2Rad);
            Singleton<RenderManager>.instance.CameraHeight = Mathf.Max(heightAboveTarget, distance * LowestLodHeightPerMetreOfDistance);
        }

        private static byte[] Render(Camera camera, int pixels)
        {
            RenderTexture highRange = new RenderTexture(pixels, pixels, 32, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            RenderTexture displayRange = new RenderTexture(pixels, pixels, 0);
            Texture2D image = new Texture2D(pixels, pixels, TextureFormat.RGB24, false);
            Rect originalRect = camera.rect;
            try
            {
                camera.targetTexture = highRange;
                camera.rect = new Rect(0f, 0f, 1f, 1f);
                Singleton<RenderManager>.instance.UpdateCameraInfo();
                camera.Render();
                Graphics.Blit(highRange, displayRange);

                RenderTexture.active = displayRange;
                image.ReadPixels(new Rect(0f, 0f, pixels, pixels), 0, 0);
                return image.EncodeToPNG();
            }
            finally
            {
                camera.targetTexture = null;
                camera.rect = originalRect;
                RenderTexture.active = null;
                UnityEngine.Object.Destroy(highRange);
                UnityEngine.Object.Destroy(displayRange);
                UnityEngine.Object.Destroy(image);
            }
        }
    }
}
