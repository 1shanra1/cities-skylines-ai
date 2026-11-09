using System;
using System.Threading;
using ColossalFramework;
using ICities;

namespace CitiesSkylinesAI
{
    public class CsaiClock : ThreadingExtensionBase
    {
        private const int FastestSpeed = 3;
        private const uint NoStopFrame = 0;
        private const int ProgressCheckIntervalMs = 500;
        private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

        private static volatile uint s_stopFrame = NoStopFrame;
        private static readonly ManualResetEvent s_stopFrameReached = new ManualResetEvent(false);

        private static SimulationManager Simulation => Singleton<SimulationManager>.instance;

        public static uint CurrentFrame => Simulation.m_currentFrameIndex;

        public static bool IsPaused => Simulation.SimulationPaused;

        public static bool IsHeldByPopUp => Simulation.ForcedSimulationPaused;

        public static DateTime DateAt(uint frame) => Simulation.FrameToTime(frame);

        public static uint FramesIn(double days) =>
            (uint)Math.Ceiling(days * TimeSpan.TicksPerDay / Simulation.m_timePerFrame.Ticks);

        public static void Pause() => Simulation.SimulationPaused = true;

        public static ClockRun Run(uint frames)
        {
            uint startFrame = CurrentFrame;
            s_stopFrameReached.Reset();
            s_stopFrame = startFrame + frames;
            ResumeAtFastestSpeed();

            bool completed = WaitForStopFrameUnlessStalled(out int popUpsClosed);
            if (!completed)
            {
                s_stopFrame = NoStopFrame;
                Pause();
            }
            return new ClockRun(startFrame, CurrentFrame, completed, popUpsClosed);
        }

        public override void OnAfterSimulationFrame()
        {
            uint stopFrame = s_stopFrame;
            if (stopFrame == NoStopFrame || CurrentFrame < stopFrame)
                return;
            Pause();
            s_stopFrame = NoStopFrame;
            s_stopFrameReached.Set();
        }

        private static void ResumeAtFastestSpeed()
        {
            Simulation.SelectedSimulationSpeed = FastestSpeed;
            Simulation.SimulationPaused = false;
        }

        private static void WaitUntilReleasedByPopUp()
        {
            DateTime giveUp = DateTime.UtcNow + StallLimit;
            while (IsHeldByPopUp && DateTime.UtcNow < giveUp)
                Thread.Sleep(ProgressCheckIntervalMs / 10);
        }

        private static bool WaitForStopFrameUnlessStalled(out int popUpsClosed)
        {
            popUpsClosed = 0;
            uint lastSeenFrame = CurrentFrame;
            DateTime lastProgress = DateTime.UtcNow;
            while (!s_stopFrameReached.WaitOne(ProgressCheckIntervalMs))
            {
                if (CurrentFrame != lastSeenFrame)
                {
                    lastSeenFrame = CurrentFrame;
                    lastProgress = DateTime.UtcNow;
                }
                else if (IsHeldByPopUp && CsaiPopUps.CloseMilestonePanelIfOpen())
                {
                    popUpsClosed++;
                    WaitUntilReleasedByPopUp();
                    ResumeAtFastestSpeed();
                    lastProgress = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - lastProgress > StallLimit)
                {
                    return false;
                }
            }
            return true;
        }
    }

    public struct ClockRun
    {
        public readonly uint StartFrame;
        public readonly uint EndFrame;
        public readonly bool Completed;
        public readonly int PopUpsClosed;

        public ClockRun(uint startFrame, uint endFrame, bool completed, int popUpsClosed)
        {
            PopUpsClosed = popUpsClosed;
            StartFrame = startFrame;
            EndFrame = endFrame;
            Completed = completed;
        }

        public uint FramesRun => EndFrame - StartFrame;
    }
}
